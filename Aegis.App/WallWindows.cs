using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Aegis.Core.Tools;
using Aegis.Core.Wall;

namespace Aegis.App;

/// <summary>
/// Throwing things at the projector: the window in front ("put this on the wall"), any app by name ("put Spotify on
/// the wall" — launched first if it isn't running), a streaming service for movie mode, or a window flung there by
/// hand. Each throw remembers exactly where the window came from so "bring it back" is a true undo (position, size,
/// maximized) — a stack, so two throws unwind in order. Non-destructive throughout.
/// </summary>
internal sealed class WallWindows(Func<Monitors.Info> wall, Func<nint> ownWall, AppResolver resolver, Action<string> say)
{
    private sealed record Thrown(nint Hwnd, Monitors.RECT From, bool WasMaximized, string Name, bool Fullscreen = false);
    private readonly Stack<Thrown> _thrown = new();

    public string Throw() => Throw(GetForegroundWindow());

    public string Throw(nint hwnd, bool fullscreen = false)
    {
        if (hwnd == 0 || hwnd == ownWall() || !IsWindowVisible(hwnd)) return "There's no window in front to put on the wall.";
        var mon = wall();
        if (mon.IsPrimary) return "The wall display is your main screen — pick the projector under Settings → Wall display first.";
        var name = Name(hwnd);

        var wasMax = IsZoomed(hwnd);   // read BEFORE restoring, or the undo forgets it was maximized
        if (IsIconic(hwnd) || wasMax) ShowWindow(hwnd, SW_RESTORE);
        if (!GetWindowRect(hwnd, out var from)) return "Couldn't read that window's position.";
        // Already up there (e.g. thrown twice): don't stack a "from" that points at the wall itself.
        if (!OnWall(from)) _thrown.Push(new Thrown(hwnd, from, wasMax, name));

        // Restore → move onto the wall monitor → maximize: Windows maximizes onto whichever monitor holds the window.
        var b = mon.Bounds;
        SetWindowPos(hwnd, 0, b.Left + 40, b.Top + 40, Math.Max(400, b.Width - 80), Math.Max(300, b.Height - 80), SWP_NOZORDER);
        ShowWindow(hwnd, SW_MAXIMIZE);
        // Windows won't let a background app bring another app's window to the front, so a thrown Calculator
        // landed BEHIND the wall. Sink our own wall window instead — always allowed — so whatever's thrown is on top.
        SetWindowPos(ownWall(), HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        SetForegroundWindow(hwnd);
        // Browser app windows: true fullscreen, no title bar on the wall. Only if it really took focus — otherwise the
        // keypress would land in whatever Zach is actually typing in.
        if (fullscreen && GetForegroundWindow() == hwnd)
        {
            Key(VK_F11);
            if (_thrown.TryPeek(out var top) && top.Hwnd == hwnd) _thrown.Push(_thrown.Pop() with { Fullscreen = true });
        }
        return $"{name} is on the wall. Say \"bring it back\" to return it.";
    }

    /// <summary>Bring the most recently thrown (still-open) window back. Null when nothing's out there.</summary>
    public string? Return()
    {
        while (_thrown.TryPop(out var t))
        {
            if (!IsWindow(t.Hwnd)) continue;            // closed while it was up there
            // Leave browser fullscreen first — again only if it really has focus.
            if (t.Fullscreen && SetForegroundWindow(t.Hwnd) && GetForegroundWindow() == t.Hwnd) Key(VK_F11);
            ShowWindow(t.Hwnd, SW_RESTORE);
            var r = t.From;
            SetWindowPos(t.Hwnd, 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER);
            if (t.WasMaximized) ShowWindow(t.Hwnd, SW_MAXIMIZE);
            // Last one home → the wall comes back over its display (a window whose home WAS that display goes back
            // behind it, where it was). Others still up there stay on top of it.
            if (OnWall(r) || !_thrown.Any(x => IsWindow(x.Hwnd)))
                SetWindowPos(ownWall(), HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            if (!OnWall(r)) SetForegroundWindow(t.Hwnd);
            return $"{t.Name} is back.";
        }
        return null;
    }

    /// <summary>"Put Spotify on the wall": throw its window if it's open, else launch it and throw it when it
    /// appears. Null when the name isn't an app at all (so the brain can treat it as content to show).</summary>
    /// <param name="fresh">"open X on the wall" — launch a NEW window and throw that one, so "open Edge" doesn't drag
    /// his main browser (every tab) onto the projector. "put X on the wall" throws the window that's already open.</param>
    public string? ThrowApp(string name, bool fresh = false)
    {
        var q = name.Trim();
        var installed = resolver.AppNames.FirstOrDefault(n => n.Equals(q, StringComparison.OrdinalIgnoreCase))
            ?? resolver.AppNames.FirstOrDefault(n => n.StartsWith(q + " ", StringComparison.OrdinalIgnoreCase))
            ?? resolver.AppNames.FirstOrDefault(n => n.EndsWith(" " + q, StringComparison.OrdinalIgnoreCase)); // "edge" → "Microsoft Edge"
        if (!fresh || installed is null)
        {
            if ((FindWindow(installed ?? q, except: null) ?? FindWindow(q, except: null)) is { } open and not 0) return Throw(open);
            if (installed is null) return null;
        }
        var before = Windows();
        var (launched, message, _) = resolver.Launch(installed);
        if (!launched) return message;
        ThrowWhenItAppears(installed, before, fullscreen: false);
        return $"Opening {installed} on the wall…";
    }

    /// <summary>Movie mode: the installed Store app if he has it, else the site in its OWN Edge app window — never
    /// a tab in his main browser, which would drag every other tab onto the projector with it.</summary>
    public string OpenService(StreamingService svc)
    {
        var before = Windows();
        var app = resolver.AppNames.FirstOrDefault(n => n.Equals(svc.Name, StringComparison.OrdinalIgnoreCase)
                                                        || n.Equals(svc.TitleHint, StringComparison.OrdinalIgnoreCase));
        if (app is not null && resolver.Launch(app).Launched)
        {
            ThrowWhenItAppears(svc.TitleHint, before, fullscreen: false);
            return $"Opening {svc.Name} on the wall.";
        }
        if (Edge() is not { } edge) return $"I couldn't find Edge to open {svc.Name} — install the {svc.Name} app from the Store?";
        Process.Start(new ProcessStartInfo(edge, $"--new-window --app={svc.Url}") { UseShellExecute = false });
        ThrowWhenItAppears(svc.TitleHint, before, fullscreen: true);
        return $"Opening {svc.Name} on the wall.";
    }

    // New windows take a moment (Edge spins up, Store apps splash): poll for the first NEW window that matches.
    private async void ThrowWhenItAppears(string hint, HashSet<nint> before, bool fullscreen)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow < start + TimeSpan.FromSeconds(20))
        {
            await Task.Delay(400);
            // A single-window app (Spotify, Calculator) just refocuses its existing window instead of opening a new
            // one — after a few seconds, take the existing match rather than waiting the whole timeout for nothing.
            var settled = DateTime.UtcNow - start > TimeSpan.FromSeconds(4);
            if ((FindWindow(hint, except: before) ?? (settled ? FindWindow(hint, except: null) : null)) is { } h and not 0)
            {
                await Task.Delay(700);   // let it finish its first layout before we move it
                Throw(h, fullscreen);
                return;
            }
        }
        say($"{hint} opened, but I couldn't find its window to put on the wall — say \"put this on the wall\" once it's in front.");
    }

    private nint? FindWindow(string hint, HashSet<nint>? except)
    {
        var want = Clean(hint);
        var own = ownWall();
        nint best = 0;
        EnumWindows((h, _) =>
        {
            if (h == own || !IsWindowVisible(h) || GetWindowTextLength(h) == 0 || except?.Contains(h) == true) return true;
            var title = Clean(Title(h));
            if (title.StartsWith("marvin")) return true;
            GetWindowThreadProcessId(h, out var pid);
            string proc = "";
            try { using var p = Process.GetProcessById((int)pid); proc = p.ProcessName.ToLowerInvariant(); } catch { }
            if (title.Contains(want) || proc == want.Replace(" ", "")) { best = h; return false; }
            return true;
        }, 0);
        return best == 0 ? null : best;
    }

    /// <summary>Windows Zach put on the projector outrank the wall page: when the wall (re)appears — app restart, the
    /// projector waking — it slides behind them instead of hiding them (a restart buried a thrown Edge window).</summary>
    public void YieldToThrown()
    {
        if (OnWallNow().Count > 0) SetWindowPos(ownWall(), HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>The real windows on the projector right now (not the wall page itself) — ground truth for the screen
    /// actor and for Marvin's context, which otherwise trusted chat history ("you had me close it") over reality.
    /// Thread-safe: plain Win32, no WPF objects (tools call this from a worker thread).</summary>
    public IReadOnlyList<(nint Hwnd, string Title)> OnWallNow()
    {
        var b = wall().Bounds;
        if (wall().IsPrimary) return [];
        var list = new List<(nint, string)>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h) || GetWindowTextLength(h) == 0) return true;
            var title = Title(h);
            if (title.StartsWith("Marvin", StringComparison.Ordinal)) return true;   // the wall page / overlays
            if (!GetWindowRect(h, out var r)) return true;
            int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
            if (cx >= b.Left && cx < b.Right && cy >= b.Top && cy < b.Bottom) list.Add((h, title));
            return true;
        }, 0);
        return list;
    }

    /// <summary>Lowercase, minus invisible format characters: Edge titles read "Microsoft​ Edge" (a zero-width
    /// space), so a plain "microsoft edge" search never found a single Edge window.</summary>
    internal static string Clean(string s) =>
        new string(s.Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray())
            .Replace(' ', ' ').ToLowerInvariant();

    private static HashSet<nint> Windows()
    {
        var set = new HashSet<nint>();
        EnumWindows((h, _) => { if (IsWindowVisible(h)) set.Add(h); return true; }, 0);
        return set;
    }

    private static string? Edge()
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            var p = Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private bool OnWall(Monitors.RECT r)
    {
        var b = wall().Bounds;
        int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
        return cx >= b.Left && cx < b.Right && cy >= b.Top && cy < b.Bottom;
    }

    private static string Title(nint h)
    {
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string Name(nint h)
    {
        // "Video title - YouTube - Google Chrome" → the first segment is the most useful bit.
        var first = Title(h).Split(" - ")[0].Trim();
        return first.Length is > 0 and <= 40 ? first : first.Length > 40 ? first[..40] + "…" : "That window";
    }

    private static void Key(byte vk) { keybd_event(vk, 0, 0, 0); keybd_event(vk, 0, KEYEVENTF_KEYUP, 0); }

    private const uint SWP_NOZORDER = 0x0004, SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, KEYEVENTF_KEYUP = 0x0002;
    private const int SW_RESTORE = 9, SW_MAXIMIZE = 3;
    private const byte VK_F11 = 0x7A;
    private static readonly nint HWND_TOP = 0, HWND_BOTTOM = 1;

    private delegate bool EnumProc(nint h, nint l);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out Monitors.RECT r);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, nint p);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(nint h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
}
