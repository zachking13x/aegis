using System.Runtime.InteropServices;
using System.Text;

namespace Aegis.Core;

/// <summary>
/// TASK-33 suppression input: is the foreground window a fullscreen app (game)?
/// Window rect covering its whole monitor, excluding the desktop/shell windows.
/// </summary>
public static class FullscreenDetector
{
    public static bool IsFullscreenAppForeground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) return false;

        // TASK-F1 (wake-word regression): the cockpit home base is itself a borderless
        // monitor-filling window. Without this, Marvin's own fullscreen cockpit reads as a
        // "fullscreen game" and suppresses the wake word whenever you're at the desk. Our
        // own windows are never a reason to suppress.
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == Environment.ProcessId) return false;

        var className = new StringBuilder(64);
        GetClassName(hwnd, className, className.Capacity);
        var cls = className.ToString();
        if (cls is "Progman" or "WorkerW") return false; // the desktop itself

        if (!GetWindowRect(hwnd, out var rect)) return false;

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;

        return rect.Left <= info.rcMonitor.Left && rect.Top <= info.rcMonitor.Top
            && rect.Right >= info.rcMonitor.Right && rect.Bottom >= info.rcMonitor.Bottom;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hWnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hWnd, StringBuilder name, int maxCount);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}
