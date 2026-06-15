using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Aegis.Core;

/// <summary>
/// TASK-18: per-turn dynamic context â€” appended to the user turn, NEVER the cached
/// system prefix. Capped (~300 tokens) because context creep is silent cost creep;
/// the rendered size is logged to usage.csv per turn.
/// </summary>
public sealed class LiveContext
{
    private const int MaxWindows = 15;
    private const int MaxChars = 1200; // ~300 tokens

    public Func<bool> IsDnd { get; set; } = () => false;

    public string Build(string? lastCommand, bool overBudget)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<context>");
        sb.AppendLine($"local_time: {DateTime.Now:ddd yyyy-MM-dd HH:mm}");
        sb.AppendLine($"machine: {Environment.MachineName}");
        sb.AppendLine($"foreground_window: {GetForegroundDescription()}");
        sb.AppendLine($"open_windows: {string.Join(" | ", GetOpenWindows())}");
        sb.AppendLine($"minutes_idle: {GetIdleMinutes()}");
        sb.AppendLine($"dnd: {(IsDnd() ? "on" : "off")}");
        sb.AppendLine($"last_command: {lastCommand ?? "none"}");
        if (overBudget)
            sb.AppendLine("budget: daily token budget exceeded â€” keep replies minimal and mention it once");
        sb.Append("</context>");

        var block = sb.ToString();
        return block.Length <= MaxChars ? block : block[..(MaxChars - 11)] + "\n</context>";
    }

    private static string GetForegroundDescription()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == 0) return "none";
            var title = GetTitle(hwnd);
            GetWindowThreadProcessId(hwnd, out var pid);
            using var process = Process.GetProcessById((int)pid);
            return $"{title} [{process.ProcessName}]";
        }
        catch
        {
            return "unknown";
        }
    }

    private static List<string> GetOpenWindows()
    {
        var windows = new List<string>();
        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (windows.Count >= MaxWindows) return false;
                if (!IsWindowVisible(hwnd)) return true;
                var title = GetTitle(hwnd);
                if (title.Length == 0) return true;
                GetWindowThreadProcessId(hwnd, out var pid);
                try
                {
                    using var process = Process.GetProcessById((int)pid);
                    windows.Add($"{Truncate(title, 50)} [{process.ProcessName}]");
                }
                catch { /* process exited mid-enumeration */ }
                return true;
            }, 0);
        }
        catch { /* partial list beats none */ }
        return windows;
    }

    private static int GetIdleMinutes()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 0;
        return (int)TimeSpan.FromMilliseconds(Environment.TickCount - info.dwTime).TotalMinutes;
    }

    private static string GetTitle(nint hwnd)
    {
        var sb = new StringBuilder(128);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hWnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }
}

