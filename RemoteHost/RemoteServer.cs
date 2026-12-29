using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace RemoteHost;

internal sealed class RemoteServer : IDisposable
{
    private readonly AppState _state;
    private readonly ScreenCapture _screen;
    private readonly CameraCapture _camera;
    private readonly MicrophoneCapture _microphone;
    private readonly ConcurrentDictionary<Guid, AudioClient> _audioClients = new();
    private readonly object _loginSync = new();
    private readonly Queue<DateTime> _failedLogins = new();
    private WebApplication? _app;

    public RemoteServer(AppState state, ScreenCapture screen, CameraCapture camera, MicrophoneCapture microphone)
    {
        _state = state;
        _screen = screen;
        _camera = camera;
        _microphone = microphone;
        _microphone.DataAvailable += BroadcastAudio;
    }

    public async Task StartAsync(int port)
    {
        if (_app is not null)
        {
            return;
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            Args = []
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

        var app = builder.Build();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseWebSockets();

        app.MapGet("/api/health", () => Results.Json(new { ok = true, name = "远程助手" }));

        app.MapPost("/api/login", async (HttpContext ctx) =>
        {
            if (IsLoginBlocked())
            {
                return Results.Json(new { ok = false, message = "尝试次数过多，请稍后再试。" }, statusCode: 429);
            }

            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var password = doc.RootElement.TryGetProperty("password", out var p) ? p.GetString() ?? "" : "";
            if (!PasswordHasher.Verify(password, _state.PasswordHash, _state.PasswordSalt))
            {
                RecordFailedLogin();
                return Results.Json(new { ok = false, message = "密码不正确。" }, statusCode: 401);
            }

            var token = _state.CreateSession();
            ctx.Response.Cookies.Append("rm_session", token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                IsEssential = true,
                MaxAge = TimeSpan.FromHours(12)
            });
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/logout", (HttpContext ctx) =>
        {
            _state.RemoveSession(ReadToken(ctx));
            ctx.Response.Cookies.Delete("rm_session");
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/status", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            return Results.Json(new
            {
                ok = true,
                allowControl = _state.AllowControl,
                cameraActive = _camera.IsActive,
                cameraError = _camera.LastError,
                micActive = _microphone.IsActive,
                micError = _microphone.LastError,
                micSampleRate = _microphone.SampleRate,
                screenViewers = _state.ScreenViewers
            });
        });

        app.MapPost("/api/camera/start", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var started = _camera.Start();
            _state.SetCameraActive(_camera.IsActive, _camera.LastError);
            if (!started)
            {
                return Results.Json(new { ok = false, message = _camera.LastError }, statusCode: 503);
            }

            var micStarted = _microphone.Start();
            _state.SetMicActive(_microphone.IsActive, _microphone.LastError);
            return Results.Json(new
            {
                ok = true,
                micOk = micStarted,
                micMessage = micStarted ? "" : _microphone.LastError,
                sampleRate = _microphone.SampleRate
            });
        });

        app.MapPost("/api/camera/stop", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            StopMonitorDevices();
            return Results.Json(new { ok = true });
        });

        app.MapGet("/stream/screen", StreamScreenAsync);
        app.MapGet("/stream/camera", StreamCameraAsync);

        app.Map("/ws/input", HandleInputAsync);
        app.Map("/ws/audio", HandleAudioAsync);

        _app = app;
        await app.StartAsync();
        _state.Port = port;
        _state.SetServerRunning(true);
    }

    public async Task StopAsync()
    {
        StopMonitorDevices();
        _screen.Stop();
        _state.DisconnectAll();

        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }

        _state.SetServerRunning(false);
    }

    public static IReadOnlyList<string> GetListenAddresses(int port)
    {
        var list = new List<string> { $"http://127.0.0.1:{port}" };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(addr.Address))
                    {
                        list.Add($"http://{addr.Address}:{port}");
                    }
                }
            }
        }
        catch
        {
            // Keep localhost if adapter enumeration fails.
        }

        return list.Distinct().ToList();
    }

    private async Task StreamScreenAsync(HttpContext ctx)
    {
        if (!IsAuthorized(ctx))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var token = _state.SessionCts.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, token);
        _screen.AddRef();
        _state.AddScreenViewer();
        try
        {
            await WriteMjpegAsync(ctx, () => _screen.LatestJpeg, linked.Token);
        }
        finally
        {
            _state.RemoveScreenViewer();
            _screen.Release();
        }
    }

    private async Task StreamCameraAsync(HttpContext ctx)
    {
        if (!IsAuthorized(ctx))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!_camera.IsActive)
        {
            ctx.Response.StatusCode = StatusCodes.Status409Conflict;
            return;
        }

        var token = _state.SessionCts.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, token);
        _state.AddCameraViewer();
        try
        {
            await WriteMjpegAsync(ctx, () => _camera.LatestJpeg, linked.Token);
        }
        finally
        {
            _state.RemoveCameraViewer();
        }
    }

    private async Task HandleInputAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!IsAuthorized(ctx))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
        _state.AddControlClient();
        var buffer = new byte[8 * 1024];
        var sessionToken = _state.SessionCts.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, sessionToken);

        try
        {
            while (socket.State == System.Net.WebSockets.WebSocketState.Open && !linked.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, linked.Token);
                if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                {
                    break;
                }

                if (!_state.AllowControl || result.Count <= 0)
                {
                    continue;
                }

                var json = Encoding.UTF8.GetString(buffer, 0, result.Count);
                try
                {
                    InputInjector.Handle(json, _screen.VirtualScreen);
                }
                catch
                {
                    // Ignore malformed input events.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Session ended or browser disconnected.
        }
        finally
        {
            _state.RemoveControlClient();
            if (socket.State == System.Net.WebSockets.WebSocketState.Open)
            {
                try
                {
                    await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                }
                catch
                {
                    // ignored
                }
            }
        }
    }

    private static async Task WriteMjpegAsync(HttpContext ctx, Func<byte[]?> getFrame, CancellationToken token)
    {
        ctx.Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
        ctx.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        ctx.Response.Headers.Pragma = "no-cache";
        await ctx.Response.StartAsync(token);

        while (!token.IsCancellationRequested)
        {
            var jpeg = getFrame();
            if (jpeg is { Length: > 0 })
            {
                var header = $"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length}\r\n\r\n";
                var headerBytes = Encoding.ASCII.GetBytes(header);
                await ctx.Response.Body.WriteAsync(headerBytes, token);
                await ctx.Response.Body.WriteAsync(jpeg, token);
                await ctx.Response.Body.WriteAsync("\r\n"u8.ToArray(), token);
                await ctx.Response.Body.FlushAsync(token);
            }

            try
            {
                await Task.Delay(80, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void StopMonitorDevices()
    {
        _microphone.Stop();
        _camera.Stop();
        _state.SetMicActive(false);
        _state.SetCameraActive(false);
        foreach (var client in _audioClients.Values)
        {
            try { client.Socket.Abort(); } catch { /* ignored */ }
        }
    }

    private async Task HandleAudioAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!IsAuthorized(ctx))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!_microphone.IsActive)
        {
            ctx.Response.StatusCode = StatusCodes.Status409Conflict;
            return;
        }

        using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
        var id = Guid.NewGuid();
        var client = new AudioClient(socket);
        _audioClients[id] = client;
        _state.AddAudioListener();

        var hello = JsonSerializer.Serialize(new
        {
            sampleRate = _microphone.SampleRate,
            channels = 1,
            bits = 16
        });
        var helloBytes = Encoding.UTF8.GetBytes(hello);
        await socket.SendAsync(helloBytes, WebSocketMessageType.Text, true, ctx.RequestAborted);

        var buffer = new byte[1024];
        var sessionToken = _state.SessionCts.Token;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, sessionToken);
        try
        {
            while (socket.State == WebSocketState.Open && !linked.IsCancellationRequested && _microphone.IsActive)
            {
                var result = await socket.ReceiveAsync(buffer, linked.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Session ended or browser disconnected.
        }
        finally
        {
            _audioClients.TryRemove(id, out _);
            _state.RemoveAudioListener();
            if (socket.State == WebSocketState.Open)
            {
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                }
                catch
                {
                    // ignored
                }
            }
        }
    }

    private void BroadcastAudio(byte[] chunk)
    {
        foreach (var client in _audioClients.Values)
        {
            _ = SendAudioAsync(client, chunk);
        }
    }

    private static async Task SendAudioAsync(AudioClient client, byte[] chunk)
    {
        if (client.Socket.State != WebSocketState.Open)
        {
            return;
        }

        if (!await client.SendLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            if (client.Socket.State == WebSocketState.Open)
            {
                await client.Socket.SendAsync(chunk, WebSocketMessageType.Binary, true, CancellationToken.None);
            }
        }
        catch
        {
            // Drop audio for slow or closed listeners.
        }
        finally
        {
            client.SendLock.Release();
        }
    }

    private bool IsAuthorized(HttpContext ctx) => _state.ValidateSession(ReadToken(ctx));

    private static string? ReadToken(HttpContext ctx) =>
        ctx.Request.Cookies.TryGetValue("rm_session", out var token) ? token : null;

    private bool IsLoginBlocked()
    {
        lock (_loginSync)
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-5);
            while (_failedLogins.Count > 0 && _failedLogins.Peek() < cutoff)
            {
                _failedLogins.Dequeue();
            }

            return _failedLogins.Count >= 8;
        }
    }

    private void RecordFailedLogin()
    {
        lock (_loginSync)
        {
            _failedLogins.Enqueue(DateTime.UtcNow);
        }
    }

    public void Dispose()
    {
        _microphone.DataAvailable -= BroadcastAudio;
        StopAsync().GetAwaiter().GetResult();
    }

    private sealed class AudioClient
    {
        public AudioClient(WebSocket socket)
        {
            Socket = socket;
        }

        public WebSocket Socket { get; }
        public SemaphoreSlim SendLock { get; } = new(1, 1);
    }
}
