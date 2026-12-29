using System.Diagnostics;
using System.Text.RegularExpressions;

namespace RemoteHost;

internal sealed class CloudflareTunnel : IDisposable
{
    private static readonly Regex UrlRegex = new(
        @"https://[a-zA-Z0-9-]+\.trycloudflare\.com",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly object _sync = new();
    private Process? _process;
    private TaskCompletionSource<string>? _urlReady;

    public string? PublicUrl { get; private set; }
    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _process is { HasExited: false };
            }
        }
    }

    public async Task<string> StartAsync(int port, CancellationToken cancellationToken = default)
    {
        Stop();

        var exe = FindCloudflared();
        if (exe is null)
        {
            throw new InvalidOperationException("未找到 cloudflared.exe。请把 cloudflared.exe 放到程序同一目录，或放到 tools 文件夹后再开启手机流量访问。");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = $"tunnel --url http://127.0.0.1:{port} --no-autoupdate --protocol http2",
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var urlReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) => TryCaptureUrl(e.Data, urlReady);
        process.ErrorDataReceived += (_, e) => TryCaptureUrl(e.Data, urlReady);
        process.Exited += (_, _) =>
        {
            urlReady.TrySetException(new InvalidOperationException("外网通道进程已退出。"));
        };

        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("无法启动外网通道。");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        lock (_sync)
        {
            _process = process;
            _urlReady = urlReady;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var url = await urlReady.Task.WaitAsync(timeout.Token);
            PublicUrl = url;
            return url;
        }
        catch
        {
            Stop();
            throw new InvalidOperationException("开启外网访问超时。请检查网络后重试。");
        }
    }

    public void Stop()
    {
        Process? process;
        lock (_sync)
        {
            process = _process;
            _process = null;
            _urlReady = null;
            PublicUrl = null;
        }

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch
        {
            // ignored
        }
        finally
        {
            process.Dispose();
        }
    }

    public void Dispose() => Stop();

    private static void TryCaptureUrl(string? line, TaskCompletionSource<string> urlReady)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        var match = UrlRegex.Match(line);
        if (match.Success)
        {
            urlReady.TrySetResult(match.Value);
        }
    }

    private static string? FindCloudflared()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "cloudflared.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "cloudflared.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "tools", "cloudflared.exe")),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteHost", "cloudflared.exe")
        };

        return candidates.FirstOrDefault(File.Exists);
    }
}
