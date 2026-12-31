using System;
using System.Runtime.InteropServices;
using System.Threading;
using RgbSync.Core.Inputs;
using RgbSync.Core.Model;

namespace RgbSync.App;

/// <summary>
/// Captures a tiny (48×27) downscaled copy of the primary screen a few times a second with GDI.
/// The image stays in memory and is overwritten every frame; nothing is saved or sent anywhere.
/// </summary>
public sealed class ScreenCapture : IScreenSource, IDisposable
{
    private const int W = 48, H = 27;
    private Thread? _thread;
    private volatile bool _running;
    private volatile ScreenFrame? _latest;

    public ScreenFrame? Latest => _latest;
    public int Fps { get; set; } = 20;

    public bool Running => _running;

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Control Center screen capture", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread?.Join(1000);
        _thread = null;
        _latest = null;
    }

    public void Dispose() => Stop();

    private void Loop()
    {
        IntPtr screenDc = IntPtr.Zero, memDc = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            screenDc = GetDC(IntPtr.Zero);
            memDc = CreateCompatibleDC(screenDc);
            bmp = CreateCompatibleBitmap(screenDc, W, H);
            old = SelectObject(memDc, bmp);
            SetStretchBltMode(memDc, HALFTONE);
            SetBrushOrgEx(memDc, 0, 0, IntPtr.Zero);

            var info = new BITMAPINFO
            {
                biSize = Marshal.SizeOf<BITMAPINFO>(),
                biWidth = W,
                biHeight = -H, // top-down
                biPlanes = 1,
                biBitCount = 32,
            };
            var raw = new byte[W * H * 4];

            while (_running)
            {
                int sw = GetSystemMetrics(SM_CXSCREEN), sh = GetSystemMetrics(SM_CYSCREEN);
                if (StretchBlt(memDc, 0, 0, W, H, screenDc, 0, 0, sw, sh, SRCCOPY)
                    && GetDIBits(memDc, bmp, 0, H, raw, ref info, DIB_RGB_COLORS) == H)
                {
                    var px = new Rgb[W * H];
                    for (int i = 0; i < px.Length; i++)
                        px[i] = new Rgb(raw[i * 4 + 2], raw[i * 4 + 1], raw[i * 4]);
                    _latest = new ScreenFrame(W, H, px);
                }
                Thread.Sleep(1000 / Math.Clamp(Fps, 1, 30));
            }
        }
        catch
        {
            // Capture can fail on the secure desktop (UAC, lock screen); the effect then just holds its colours.
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(memDc, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            _running = false;
        }
    }

    private const int SRCCOPY = 0x00CC0020, HALFTONE = 4, DIB_RGB_COLORS = 0, SM_CXSCREEN = 0, SM_CYSCREEN = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public int bmiColors;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr pt);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int dx, int dy, int dw, int dh, IntPtr src, int sx, int sy, int sw, int sh, int rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr bmp, int start, int lines, byte[] bits, ref BITMAPINFO info, int usage);
}
