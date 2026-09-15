using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Aegis.App;

/// <summary>
/// Win32 monitor enumeration + window placement in PHYSICAL pixels. Used for the cockpit's
/// fullscreen-per-monitor mode: SetWindowPos with raw monitor bounds is DPI-proof, so on a
/// PerMonitorV2 app the window lands exactly on the chosen display regardless of mixed DPI —
/// and because the window is sized to the monitor (not the radial art), the rings stay
/// centered + circular instead of stretching to fill an ultrawide.
/// </summary>
internal static class Monitors
{
    public sealed record Info(string DeviceName, string Label, RECT Bounds, bool IsPrimary);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; public readonly int Width => Right - Left; public readonly int Height => Bottom - Top; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;
    private const uint MONITORINFOF_PRIMARY = 1;

    public static List<Info> All()
    {
        var list = new List<Info>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr hdc, ref RECT r, IntPtr d) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(h, ref mi))
            {
                var primary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                var label = $"Display {list.Count + 1} ({mi.rcMonitor.Width}×{mi.rcMonitor.Height}){(primary ? " — primary" : "")}";
                list.Add(new Info(mi.szDevice, label, mi.rcMonitor, primary));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>The saved monitor if it's still present, else the primary, else the first.</summary>
    public static Info Resolve(string? deviceName)
    {
        var all = All();
        if (deviceName is not null && all.FirstOrDefault(m => m.DeviceName == deviceName) is { } match)
            return match;
        return all.FirstOrDefault(m => m.IsPrimary) ?? all.First();
    }

    /// <summary>The monitor the window's centre currently sits on (after a drag), else primary.</summary>
    public static Info ContainingWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r))
        {
            int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
            foreach (var m in All())
                if (cx >= m.Bounds.Left && cx < m.Bounds.Right && cy >= m.Bounds.Top && cy < m.Bounds.Bottom)
                    return m;
        }
        return Resolve(null);
    }

    /// <summary>Cover the given monitor with the window, in physical pixels (DPI-proof).</summary>
    public static void FillWindow(Window window, Info monitor)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var b = monitor.Bounds;
        SetWindowPos(hwnd, IntPtr.Zero, b.Left, b.Top, b.Width, b.Height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>Center a window on a monitor at a fraction of its width and height — a shorter, framed
    /// placement instead of filling the whole screen. Fractions are of the monitor's physical size, so it's
    /// DPI-independent.</summary>
    public static void PlaceWindow(Window window, Info monitor, double widthFrac, double heightFrac)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var b = monitor.Bounds;
        var wPx = Math.Min(b.Width, (int)(b.Width * widthFrac));
        var hPx = Math.Min(b.Height, (int)(b.Height * heightFrac));
        var x = b.Left + (b.Width - wPx) / 2;
        var y = b.Top + (b.Height - hPx) / 2;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, wPx, hPx, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }
}
