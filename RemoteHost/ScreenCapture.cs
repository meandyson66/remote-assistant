using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RemoteHost;

internal sealed class ScreenCapture : IDisposable
{
    private readonly object _sync = new();
    private readonly ImageCodecInfo _jpegCodec;
    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private byte[]? _latestJpeg;
    private int _refCount;

    public ScreenCapture()
    {
        _jpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
    }

    public Rectangle VirtualScreen { get; private set; } = SystemInformation.VirtualScreen;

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

    public void AddRef()
    {
        if (Interlocked.Increment(ref _refCount) == 1)
        {
            Start();
        }
    }

    public void Release()
    {
        if (Interlocked.Decrement(ref _refCount) <= 0)
        {
            Interlocked.Exchange(ref _refCount, 0);
            Stop();
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _thread?.Join(1000);
        _cts?.Dispose();
        _cts = null;
        _thread = null;
        lock (_sync)
        {
            _latestJpeg = null;
        }
    }

    private void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _thread = new Thread(() => CaptureLoop(token))
        {
            IsBackground = true,
            Name = "ScreenCapture"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void CaptureLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                CaptureOnce();
            }
            catch
            {
                // Screen may be temporarily unavailable, for example on the lock screen.
            }

            token.WaitHandle.WaitOne(90);
        }
    }

    private void CaptureOnce()
    {
        var bounds = SystemInformation.VirtualScreen;
        VirtualScreen = bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        using var source = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(source))
        {
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        DrawCursor(source, bounds);

        const int maxWidth = 1600;
        Bitmap frame = source;
        Bitmap? scaled = null;
        if (source.Width > maxWidth)
        {
            var height = Math.Max(1, source.Height * maxWidth / source.Width);
            scaled = new Bitmap(source, maxWidth, height);
            frame = scaled;
        }

        try
        {
            using var stream = new MemoryStream();
            using var encoderParams = new EncoderParameters(1);
            encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, 55L);
            frame.Save(stream, _jpegCodec, encoderParams);
            var jpeg = stream.ToArray();
            lock (_sync)
            {
                _latestJpeg = jpeg;
            }
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    private static void DrawCursor(Bitmap bitmap, Rectangle bounds)
    {
        var cursorInfo = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref cursorInfo) ||
            (cursorInfo.flags & CURSOR_SHOWING) == 0 ||
            cursorInfo.hCursor == IntPtr.Zero)
        {
            return;
        }

        var hotX = 0;
        var hotY = 0;
        if (GetIconInfo(cursorInfo.hCursor, out var iconInfo))
        {
            hotX = iconInfo.xHotspot;
            hotY = iconInfo.yHotspot;
            if (iconInfo.hbmMask != IntPtr.Zero)
            {
                DeleteObject(iconInfo.hbmMask);
            }

            if (iconInfo.hbmColor != IntPtr.Zero)
            {
                DeleteObject(iconInfo.hbmColor);
            }
        }

        var x = cursorInfo.ptScreenPos.X - bounds.Left - hotX;
        var y = cursorInfo.ptScreenPos.Y - bounds.Top - hotY;

        using var graphics = Graphics.FromImage(bitmap);
        var hdc = graphics.GetHdc();
        try
        {
            DrawIconEx(hdc, x, y, cursorInfo.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
        }
        finally
        {
            graphics.ReleaseHdc(hdc);
        }
    }

    public void Dispose() => Stop();

    private const int CURSOR_SHOWING = 0x00000001;
    private const int DI_NORMAL = 0x0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(
        IntPtr hdc,
        int xLeft,
        int yTop,
        IntPtr hIcon,
        int cxWidth,
        int cyWidth,
        int istepIfAniCur,
        IntPtr hbrFlickerFreeDraw,
        int diFlags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
