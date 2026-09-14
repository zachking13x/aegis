using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aegis.Core.Tools;

/// <summary>
/// Confirms a launch actually DID something instead of trusting that Process.Start didn't throw
/// (it returns "success" for shell/UWP launches that silently no-op — e.g. an Xbox/Game Pass game
/// that never comes up). Watches for a NEW visible, titled top-level window after the launch.
/// Works for exe, .lnk, and UWP (UWP windows are hosted by ApplicationFrameHost, which gets a new
/// window). If nothing new appears, the caller reports honestly rather than claiming success.
/// </summary>
internal static class LaunchVerifier
{
    /// <summary>Run <paramref name="launch"/>, then watch up to <paramref name="timeoutMs"/> for a
    /// new top-level window. True = a window appeared (confirmed). False = nothing did.</summary>
    public static bool Confirm(Action launch, int timeoutMs = 4000)
    {
        var before = VisibleWindows();
        launch();
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(250);
            foreach (var h in VisibleWindows())
                if (!before.Contains(h)) return true;
        }
        return false;
    }

    private static HashSet<nint> VisibleWindows()
    {
        var set = new HashSet<nint>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetWindowTextLength(h) > 0) set.Add(h);
            return true;
        }, 0);
        return set;
    }

    private delegate bool EnumProc(nint hWnd, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(nint hWnd);
}
