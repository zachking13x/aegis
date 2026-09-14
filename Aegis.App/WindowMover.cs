using System.Runtime.InteropServices;
using System.Text;
using Aegis.Core.Tools;

namespace Aegis.App;

/// <summary>TASK-WIN1: move the foreground window — or a named app's window — to another monitor,
/// centered on it. Built on the Monitors helper (cockpit fullscreen work) + SetWindowPos. Reads
/// physical-pixel rects so it's DPI-correct across mixed-DPI displays. Non-destructive.</summary>
internal static class WindowMover
{
    /// <summary>screen is 1-based. target "this"/empty = foreground; else match a window by app name.</summary>
    public static string Move(string? target, int screen)
    {
        var monitors = Monitors.All();
        if (screen < 1 || screen > monitors.Count)
            return $"You have {monitors.Count} screen(s); pick 1–{monitors.Count}.";
        var mon = monitors[screen - 1];

        var hwnd = string.IsNullOrWhiteSpace(target) || target.Trim().Equals("this", StringComparison.OrdinalIgnoreCase)
            ? GetForegroundWindow()
            : FindWindowByApp(target!.Trim());
        if (hwnd == 0) return target is null or "this"
            ? "No foreground window to move."
            : $"Couldn't find a window for '{target}'.";

        if (IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE); // un-maximize so it can move
        if (!GetWindowRect(hwnd, out var r)) return "Couldn't read the window position.";

        int w = Math.Min(r.Right - r.Left, mon.Bounds.Width - 40);
        int h = Math.Min(r.Bottom - r.Top, mon.Bounds.Height - 40);
        int x = mon.Bounds.Left + (mon.Bounds.Width - w) / 2;
        int y = mon.Bounds.Top + (mon.Bounds.Height - h) / 2;
        SetWindowPos(hwnd, 0, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
        return $"Moved {WindowName(hwnd)} to screen {screen}.";
    }

    private static nint FindWindowByApp(string app)
    {
        nint best = 0;
        var want = app.ToLowerInvariant();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0) return true;
            GetWindowThreadProcessId(h, out var pid);
            try
            {
                var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                if (proc.ProcessName.ToLowerInvariant().Contains(want) || WindowName(h).ToLowerInvariant().Contains(want))
                    best = h;
            }
            catch { }
            return true;
        }, 0);
        return best;
    }

    private static string WindowName(nint h)
    {
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        var t = sb.ToString();
        return t.Length > 40 ? t[..40] : t.Length > 0 ? t : "the window";
    }

    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    private const int SW_RESTORE = 9;

    private delegate bool EnumProc(nint h, nint l);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out Monitors.RECT r);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, nint p);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(nint h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint h, int cmd);
}
