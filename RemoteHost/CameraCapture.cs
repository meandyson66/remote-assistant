using OpenCvSharp;

namespace RemoteHost;

internal sealed class CameraCapture : IDisposable
{
    private readonly object _sync = new();
    private VideoCapture? _capture;
    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private byte[]? _latestJpeg;

    public bool IsActive { get; private set; }
    public string LastError { get; private set; } = "";

    public byte[]? LatestJpeg
    {
        get
        {
            lock (_sync)
            {
                return _latestJpeg;
            }
        }
    }

    public bool Start()
    {
        lock (_sync)
        {
            if (IsActive)
            {
                return true;
            }

            LastError = "";
            _capture = OpenCamera();
            if (_capture is null || !_capture.IsOpened())
            {
                LastError = "无法打开摄像头。请确认摄像头未被占用，并在 Windows 设置 → 隐私和安全性 → 摄像头 中打开“摄像头访问”、“允许应用访问你的摄像头”和“让桌面应用访问摄像头”。";
                _capture?.Dispose();
                _capture = null;
                IsActive = false;
                return false;
            }

            _capture.Set(VideoCaptureProperties.FrameWidth, 1280);
            _capture.Set(VideoCaptureProperties.FrameHeight, 720);
            IsActive = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _thread = new Thread(() => CaptureLoop(token))
            {
                IsBackground = true,
                Name = "CameraCapture"
            };
            _thread.Start();
            return true;
        }
    }

    public void Stop()
    {
        Thread? thread;
        CancellationTokenSource? cts;
        VideoCapture? capture;

        lock (_sync)
        {
            IsActive = false;
            thread = _thread;
            cts = _cts;
            capture = _capture;
            _thread = null;
            _cts = null;
            _capture = null;
            _latestJpeg = null;
        }

        try { cts?.Cancel(); } catch { /* ignored */ }
        thread?.Join(1500);
        cts?.Dispose();
        capture?.Release();
        capture?.Dispose();
    }

    private static VideoCapture? OpenCamera()
    {
        foreach (var api in new[] { VideoCaptureAPIs.DSHOW, VideoCaptureAPIs.MSMF, VideoCaptureAPIs.ANY })
        {
            try
            {
                var capture = new VideoCapture(0, api);
                if (capture.IsOpened())
                {
                    using var probe = new Mat();
                    if (capture.Read(probe) && !probe.Empty())
                    {
                        return capture;
                    }
                }

                capture.Dispose();
            }
            catch
            {
                // Try the next backend.
            }
        }

        return null;
    }

    private void CaptureLoop(CancellationToken token)
    {
        using var frame = new Mat();
        while (!token.IsCancellationRequested)
        {
            VideoCapture? capture;
            lock (_sync)
            {
                capture = _capture;
            }

            if (capture is null)
            {
                break;
            }

            try
            {
                if (capture.Read(frame) && !frame.Empty())
                {
                    Cv2.ImEncode(".jpg", frame, out var buffer, new[] { (int)ImwriteFlags.JpegQuality, 70 });
                    lock (_sync)
                    {
                        _latestJpeg = buffer;
                    }
                }
            }
            catch
            {
                LastError = "读取摄像头画面失败。";
            }

            token.WaitHandle.WaitOne(60);
        }
    }

    public void Dispose() => Stop();
}
