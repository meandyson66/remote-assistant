using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RemoteHost;

internal sealed class MicrophoneCapture : IDisposable
{
    private readonly object _sync = new();
    private IWaveIn? _capture;
    private BufferedWaveProvider? _buffered;
    private IWaveProvider? _pcm16;
    private Thread? _thread;
    private CancellationTokenSource? _cts;

    public bool IsActive { get; private set; }
    public string LastError { get; private set; } = "";
    public int SampleRate { get; private set; } = 16000;
    public int PeakLevel { get; private set; }

    public event Action<byte[]>? DataAvailable;

    public bool Start()
    {
        lock (_sync)
        {
            if (IsActive)
            {
                return true;
            }

            LastError = "";
            PeakLevel = 0;
            try
            {
                _capture = CreateCapture();
                _buffered = new BufferedWaveProvider(_capture.WaveFormat)
                {
                    DiscardOnBufferOverflow = true,
                    ReadFully = false,
                    BufferDuration = TimeSpan.FromSeconds(2)
                };
                _capture.DataAvailable += OnCaptureData;
                _capture.RecordingStopped += OnRecordingStopped;

                ISampleProvider samples = _buffered.ToSampleProvider();
                if (samples.WaveFormat.Channels == 2)
                {
                    samples = new StereoToMonoSampleProvider(samples)
                    {
                        LeftVolume = 0.5f,
                        RightVolume = 0.5f
                    };
                }
                else if (samples.WaveFormat.Channels > 2)
                {
                    samples = new MultiplexingSampleProvider(new[] { samples }, 1);
                }

                _pcm16 = new SampleToWaveProvider16(samples);
                SampleRate = _pcm16.WaveFormat.SampleRate;
                _capture.StartRecording();
                IsActive = true;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _thread = new Thread(() => PumpLoop(token))
                {
                    IsBackground = true,
                    Name = "MicrophoneCapture"
                };
                _thread.Start();
                return true;
            }
            catch (Exception ex)
            {
                LastError = "无法打开麦克风。请确认麦克风未被占用，并在 Windows 设置 → 隐私和安全性 → 麦克风 中允许桌面应用访问麦克风。详情：" + ex.Message;
                CleanupCapture();
                IsActive = false;
                return false;
            }
        }
    }

    public void Stop()
    {
        Thread? thread;
        CancellationTokenSource? cts;
        lock (_sync)
        {
            IsActive = false;
            thread = _thread;
            cts = _cts;
            _thread = null;
            _cts = null;
        }

        try { cts?.Cancel(); } catch { /* ignored */ }
        try { _capture?.StopRecording(); } catch { /* ignored */ }
        thread?.Join(1500);
        cts?.Dispose();
        CleanupCapture();
        PeakLevel = 0;
    }

    private static IWaveIn CreateCapture()
    {
        try
        {
            return new WasapiCapture
            {
                ShareMode = NAudio.CoreAudioApi.AudioClientShareMode.Shared
            };
        }
        catch
        {
            return new WaveInEvent
            {
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 50
            };
        }
    }

    private void OnCaptureData(object? sender, WaveInEventArgs e)
    {
        try
        {
            _buffered?.AddSamples(e.Buffer, 0, e.BytesRecorded);
        }
        catch
        {
            // Drop frames if the buffer cannot accept more audio.
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            LastError = "麦克风采集已停止：" + e.Exception.Message;
        }
    }

    private void PumpLoop(CancellationToken token)
    {
        var buffer = new byte[4096];
        while (!token.IsCancellationRequested)
        {
            IWaveProvider? pcm;
            lock (_sync)
            {
                pcm = _pcm16;
            }

            if (pcm is null)
            {
                break;
            }

            var read = 0;
            try
            {
                read = pcm.Read(buffer, 0, buffer.Length);
            }
            catch
            {
                LastError = "读取麦克风数据失败。";
            }

            if (read > 0)
            {
                var chunk = new byte[read];
                Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                PeakLevel = ComputePeak(chunk);
                try
                {
                    DataAvailable?.Invoke(chunk);
                }
                catch
                {
                    // Listener failures should not stop capture.
                }
            }
            else
            {
                token.WaitHandle.WaitOne(15);
            }
        }
    }

    private static int ComputePeak(byte[] pcm16)
    {
        var peak = 0;
        for (var i = 0; i + 1 < pcm16.Length; i += 2)
        {
            var sample = Math.Abs(BitConverter.ToInt16(pcm16, i));
            if (sample > peak)
            {
                peak = sample;
            }
        }

        return Math.Clamp(peak * 100 / 32767, 0, 100);
    }

    private void CleanupCapture()
    {
        if (_capture is not null)
        {
            _capture.DataAvailable -= OnCaptureData;
            _capture.RecordingStopped -= OnRecordingStopped;
            _capture.Dispose();
            _capture = null;
        }

        _buffered = null;
        _pcm16 = null;
    }

    public void Dispose() => Stop();
}
