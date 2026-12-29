using System.Collections.Concurrent;

namespace RemoteHost;

internal sealed class AppState
{
    private readonly ConcurrentDictionary<string, DateTime> _sessions = new();
    private int _screenViewers;
    private int _cameraViewers;
    private int _audioListeners;
    private int _controlClients;

    public event Action? Changed;

    public bool ServerRunning { get; private set; }
    public bool AllowControl { get; set; } = true;
    public bool CameraActive { get; private set; }
    public string CameraError { get; private set; } = "";
    public bool MicActive { get; private set; }
    public string MicError { get; private set; } = "";
    public int Port { get; set; } = 17890;
    public string PasswordHash { get; set; } = "";
    public string PasswordSalt { get; set; } = "";
    public CancellationTokenSource SessionCts { get; private set; } = new();

    public int ScreenViewers => _screenViewers;
    public int CameraViewers => _cameraViewers;
    public int AudioListeners => _audioListeners;
    public int ControlClients => _controlClients;
    public int TotalRemoteClients => Math.Max(_screenViewers, Math.Max(_cameraViewers, _controlClients));

    public bool HasPassword => !string.IsNullOrEmpty(PasswordHash) && !string.IsNullOrEmpty(PasswordSalt);

    public void SetServerRunning(bool running)
    {
        ServerRunning = running;
        Notify();
    }

    public void SetCameraActive(bool active, string error = "")
    {
        CameraActive = active;
        CameraError = error;
        Notify();
    }

    public void SetMicActive(bool active, string error = "")
    {
        MicActive = active;
        MicError = error;
        Notify();
    }

    public string CreateSession()
    {
        CleanupSessions();
        var token = Convert.ToHexString(Guid.NewGuid().ToByteArray()) + Convert.ToHexString(Guid.NewGuid().ToByteArray());
        _sessions[token] = DateTime.UtcNow.AddHours(12);
        Notify();
        return token;
    }

    public bool ValidateSession(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        if (_sessions.TryGetValue(token, out var expiry) && expiry > DateTime.UtcNow)
        {
            return true;
        }

        _sessions.TryRemove(token, out _);
        return false;
    }

    public void RemoveSession(string? token)
    {
        if (!string.IsNullOrWhiteSpace(token))
        {
            _sessions.TryRemove(token, out _);
            Notify();
        }
    }

    public void DisconnectAll()
    {
        _sessions.Clear();
        var old = SessionCts;
        SessionCts = new CancellationTokenSource();
        try { old.Cancel(); } catch { /* ignored */ }
        old.Dispose();
        Notify();
    }

    public void AddScreenViewer() { Interlocked.Increment(ref _screenViewers); Notify(); }
    public void RemoveScreenViewer() { Interlocked.Decrement(ref _screenViewers); Notify(); }
    public void AddCameraViewer() { Interlocked.Increment(ref _cameraViewers); Notify(); }
    public void RemoveCameraViewer() { Interlocked.Decrement(ref _cameraViewers); Notify(); }
    public void AddAudioListener() { Interlocked.Increment(ref _audioListeners); Notify(); }
    public void RemoveAudioListener() { Interlocked.Decrement(ref _audioListeners); Notify(); }
    public void AddControlClient() { Interlocked.Increment(ref _controlClients); Notify(); }
    public void RemoveControlClient() { Interlocked.Decrement(ref _controlClients); Notify(); }

    public void Notify() => Changed?.Invoke();

    private void CleanupSessions()
    {
        var now = DateTime.UtcNow;
        foreach (var pair in _sessions)
        {
            if (pair.Value <= now)
            {
                _sessions.TryRemove(pair.Key, out _);
            }
        }
    }
}
