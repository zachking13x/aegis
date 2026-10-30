using System.Runtime.InteropServices;
using System.Text;

namespace Aegis.App;

/// <summary>
/// What's on each of Zach's screens right now — screen number (the same 1-based numbers look_at_screen uses), its
/// name, which is the main one and which is the projector, and the windows on top of it. Fed into every turn so
/// "the thing on my right screen" or "on the projector" resolves without guessing, and into the screen actor so it
/// can press things on a screen he isn't focused on. Plain Win32 (safe from any thread); window titles are
/// untrusted text and labelled as such where they're used.
/// </summary>
internal static class ScreenMap
{
    public sealed record Screen(int Number, Monitors.Info Monitor, bool IsWall, IReadOnlyList<(nint Hwnd, string Title)> Windows);

    public static IReadOnlyList<Screen> Build(Monitors.Info? wall, int perScreen = 4)
    {
        var mons = Monitors.All();
        var lists = mons.Select(_ => new List<(nint, string)>()).ToList();
        EnumWindows((h, _) =>   // z-order, top first — so each list starts with what's actually in view
        {
            if (!IsWindowVisible(h) || IsIconic(h) || GetWindowTextLength(h) == 0 || IsCloaked(h)) return true;
            if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
            var title = Title(h);
            if (title.StartsWith("Marvin", StringComparison.Ordinal) || title is "Program Manager") return true;
            if (!GetWindowRect(h, out var r)) return true;
            int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
            for (var i = 0; i < mons.Count; i++)
            {
                var b = mons[i].Bounds;
                if (cx >= b.Left && cx < b.Right && cy >= b.Top && cy < b.Bottom)
                {
                    if (lists[i].Count < perScreen) lists[i].Add((h, title));
                    break;
                }
            }
            return true;
        }, 0);
        return mons.Select((m, i) => new Screen(i + 1, m, wall is not null && !wall.IsPrimary && m.DeviceName == wall.DeviceName, lists[i])).ToList();
    }

    /// <summary>One line per screen for the brain's context.</summary>
    public static string Describe(IReadOnlyList<Screen> screens) =>
        string.Join("; ", screens.Select(s =>
        {
            var role = s.Monitor.IsPrimary ? " (main)" : s.IsWall ? " (projector/wall)" : "";
            var wins = s.Windows.Count == 0 ? "desktop" : string.Join(", ", s.Windows.Select(w => $"\"{Short(w.Title)}\""));
            return $"{s.Number}={Short(s.Monitor.Name ?? s.Monitor.Label, 18)}{role}: {wins}";
        }));

    private static string Short(string s, int max = 38)
    {
        s = s.Replace("​", "").Replace(" - Personal - Microsoft Edge", " (Edge)").Trim();
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    private static string Title(nint h)
    {
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    // UWP/background shells report "visible" while hidden by DWM — without this the map lists phantom windows.
    private static bool IsCloaked(nint h) =>
        DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, DWMWA_CLOAKED = 14;
    private delegate bool EnumProc(nint h, nint l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, nint p);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(nint h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out Monitors.RECT r);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint h, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint h, int attr, out int value, int size);
}
