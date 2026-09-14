using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Aegis.Core.Screen;

namespace Aegis.App;

/// <summary>
/// TASK-ACT1: the local screen-acting backend, via Windows UI Automation + a little Win32. It reads the
/// live UI tree (foreground buttons/links + top-level windows) and invokes elements directly — NO
/// screenshot is captured and nothing is sent anywhere. Enumerate() caches the elements so the action the
/// user APPROVED is the exact one we perform. Everything is best-effort and wrapped: a UI that won't
/// cooperate returns false, never throws into the tool.
/// </summary>
public sealed class ScreenActor : IScreenActor
{
    private readonly Dictionary<string, Entry> _cache = new();
    private sealed record Entry(AutomationElement Element, nint Hwnd, ScreenElementKind Kind);
    private enum ScreenElementKind { Button, Link, Window, Scrollable }

    public IReadOnlyList<ScreenElement> Enumerate()
    {
        _cache.Clear();
        var result = new List<ScreenElement>();
        var n = 0;

        try
        {
            var fg = GetForegroundWindow();
            if (fg != 0)
            {
                var fgEl = SafeFromHandle(fg);
                if (fgEl is not null)
                {
                    // The foreground window itself is the scroll target.
                    Add(result, ref n, fgEl, fg, ScreenElementKind.Scrollable, SafeName(fgEl, "the foreground window"));

                    // Buttons + links inside the foreground window (capped — big apps have hundreds).
                    foreach (var (ctype, kind) in new[] { (ControlType.Button, ScreenElementKind.Button), (ControlType.Hyperlink, ScreenElementKind.Link) })
                    {
                        AutomationElementCollection found;
                        try { found = fgEl.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ctype)); }
                        catch { continue; }
                        var added = 0;
                        foreach (AutomationElement el in found)
                        {
                            if (added >= 40) break;
                            var name = SafeName(el, "");
                            if (name.Length == 0 || !IsOnScreen(el)) continue;
                            Add(result, ref n, el, fg, kind, name);
                            added++;
                        }
                    }
                }
            }

            // Top-level windows (for close/focus) — visible, titled, capped.
            try
            {
                var windows = AutomationElement.RootElement.FindAll(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));
                var added = 0;
                foreach (AutomationElement w in windows)
                {
                    if (added >= 25) break;
                    var name = SafeName(w, "");
                    if (name.Length == 0) continue;
                    nint hwnd = 0;
                    try { hwnd = w.Current.NativeWindowHandle; } catch { }
                    if (hwnd == 0 || !IsWindowVisible(hwnd)) continue;
                    Add(result, ref n, w, hwnd, ScreenElementKind.Window, name);
                    added++;
                }
            }
            catch { /* enumeration is best-effort */ }
        }
        catch { /* never throw out of a read */ }

        return result;
    }

    public bool Perform(ScreenActionKind action, string elementId, bool scrollDown)
    {
        if (!_cache.TryGetValue(elementId, out var e) && action != ScreenActionKind.Scroll) return false;
        try
        {
            switch (action)
            {
                case ScreenActionKind.Click:
                    return Invoke(e!.Element);
                case ScreenActionKind.CloseWindow:
                    return CloseWindow(e!);
                case ScreenActionKind.Focus:
                    if (e!.Hwnd != 0) SetForegroundWindow(e.Hwnd);
                    try { e.Element.SetFocus(); } catch { }
                    return true;
                case ScreenActionKind.Scroll:
                    return Scroll(scrollDown);
                default:
                    return false;
            }
        }
        catch { return false; }
    }

    // ---- actions ----

    private static bool Invoke(AutomationElement el)
    {
        // Prefer the accessible Invoke (no mouse movement). Fall back to toggle/select, then a real click.
        try { if (el.TryGetCurrentPattern(InvokePattern.Pattern, out var ip)) { ((InvokePattern)ip).Invoke(); return true; } } catch { }
        try { if (el.TryGetCurrentPattern(TogglePattern.Pattern, out var tp)) { ((TogglePattern)tp).Toggle(); return true; } } catch { }
        try { if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp)) { ((SelectionItemPattern)sp).Select(); return true; } } catch { }
        return ClickCenter(el);
    }

    private static bool ClickCenter(AutomationElement el)
    {
        try
        {
            Rect r = el.Current.BoundingRectangle;
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return false;
            var x = (int)(r.Left + r.Width / 2);
            var y = (int)(r.Top + r.Height / 2);
            SetCursorPos(x, y);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
            return true;
        }
        catch { return false; }
    }

    private static bool CloseWindow(Entry e)
    {
        try { if (e.Element.TryGetCurrentPattern(WindowPattern.Pattern, out var wp)) { ((WindowPattern)wp).Close(); return true; } } catch { }
        if (e.Hwnd != 0) { PostMessage(e.Hwnd, WM_CLOSE, 0, 0); return true; }
        return false;
    }

    private static bool Scroll(bool down)
    {
        var fg = GetForegroundWindow();
        if (fg == 0) return false;
        // Wheel notches: negative = down. Two notches for a visible scroll.
        mouse_event(MOUSEEVENTF_WHEEL, 0, 0, down ? -240 : 240, 0);
        return true;
    }

    // ---- helpers ----

    private void Add(List<ScreenElement> outList, ref int n, AutomationElement el, nint hwnd, ScreenElementKind kind, string name)
    {
        var id = "e" + n++;
        _cache[id] = new Entry(el, hwnd, kind);
        outList.Add(new ScreenElement(id, name, kind switch
        {
            ScreenElementKind.Button => "button",
            ScreenElementKind.Link => "link",
            ScreenElementKind.Window => "window",
            _ => "scrollable",
        }));
    }

    private static AutomationElement? SafeFromHandle(nint hwnd)
    {
        try { return AutomationElement.FromHandle(hwnd); } catch { return null; }
    }

    private static string SafeName(AutomationElement el, string fallback)
    {
        try { var n = el.Current.Name?.Trim(); return string.IsNullOrEmpty(n) ? fallback : n; }
        catch { return fallback; }
    }

    private static bool IsOnScreen(AutomationElement el)
    {
        try { var r = el.Current.BoundingRectangle; return !r.IsEmpty && r.Width > 0 && r.Height > 0 && !el.Current.IsOffscreen; }
        catch { return false; }
    }

    private const uint WM_CLOSE = 0x0010;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004, MOUSEEVENTF_WHEEL = 0x0800;

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
}
