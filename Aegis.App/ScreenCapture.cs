using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Aegis.App;

/// <summary>
/// TASK-VIS1 capture side (the only place that touches the framebuffer). Grabs the active monitor —
/// or a 1-based screen number — via Win32 GDI, downscaled and JPEG-encoded for cost control. Pure
/// Win32 + WPF imaging (no System.Drawing/WinForms dependency). Returns bytes only; nothing is ever
/// written to disk, logged, or put in /status (privacy boundary).
/// </summary>
internal static class ScreenCapture
{
    private const int MaxWidth = 1280;     // smaller image = cheaper vision call; plenty to read text
    private const int JpegQuality = 80;

    public static int MonitorCount => Monitors.All().Count;

    /// <summary>Capture monitor (1-based) or, when null, the monitor holding the foreground window.</summary>
    public static byte[]? Capture(int? monitorOneBased)
    {
        try
        {
            var bounds = ResolveBounds(monitorOneBased);
            var grabbed = Grab(bounds);
            return EncodeJpeg(Downscale(grabbed));
        }
        catch { return null; }
    }

    /// <summary>Full-resolution PNG of a monitor (1-based) or the active one — for a screenshot the user KEEPS
    /// (take_screenshot writes it to disk). No downscale; still just returns bytes (the tool does the saving).</summary>
    public static byte[]? CaptureFullPng(int? monitorOneBased)
    {
        try
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(Grab(ResolveBounds(monitorOneBased))));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    private static Monitors.RECT ResolveBounds(int? oneBased)
    {
        var all = Monitors.All();
        if (oneBased is int n && n >= 1 && n <= all.Count) return all[n - 1].Bounds;

        // Active monitor = the one containing the foreground window's centre.
        if (GetForegroundWindow() is var fg && fg != 0 && GetWindowRect(fg, out var r))
        {
            int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
            foreach (var m in all)
                if (cx >= m.Bounds.Left && cx < m.Bounds.Right && cy >= m.Bounds.Top && cy < m.Bounds.Bottom)
                    return m.Bounds;
        }
        return (all.FirstOrDefault(m => m.IsPrimary) ?? all[0]).Bounds;
    }

    private static BitmapSource Grab(Monitors.RECT b)
    {
        int w = b.Width, h = b.Height;
        var screenDc = GetDC(0);
        var memDc = CreateCompatibleDC(screenDc);
        var hBmp = CreateCompatibleBitmap(screenDc, w, h);
        var old = SelectObject(memDc, hBmp);
        BitBlt(memDc, 0, 0, w, h, screenDc, b.Left, b.Top, SRCCOPY);
        SelectObject(memDc, old);
        try
        {
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(0, screenDc);
        }
    }

    private static BitmapSource Downscale(BitmapSource src)
    {
        if (src.PixelWidth <= MaxWidth) return src;
        var scale = (double)MaxWidth / src.PixelWidth;
        var t = new TransformedBitmap(src, new ScaleTransform(scale, scale));
        t.Freeze();
        return t;
    }

    private static byte[] EncodeJpeg(BitmapSource src)
    {
        var enc = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private const int SRCCOPY = 0x00CC0020;
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out Monitors.RECT r);
    [DllImport("user32.dll")] private static extern nint GetDC(nint h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, int rop);
}
