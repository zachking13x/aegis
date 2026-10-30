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
    private enum ScreenElementKind { Button, Link, Window, Scrollable, Field }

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
                    ScanControls(result, ref n, fgEl, fg, "");
                }
            }

            // The windows on Zach's OTHER screens (and the projector wall). He talks to Marvin while working on one screen,
            // so the window he means is often not the foreground — scanning only the foreground made "press Apps and
            // games on the wall" unfindable.
            // Labelled so a "Back" on both screens is a clear choice, not a silent guess.
            foreach (var (h, where) in ExtraWindows?.Invoke() ?? [])
            {
                if (h == fg || SafeFromHandle(h) is not { } wEl) continue;
                Add(result, ref n, wEl, h, ScreenElementKind.Scrollable, SafeName(wEl, "the window") + $" ({where})");
                ScanControls(result, ref n, wEl, h, $" ({where})");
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

    public bool Perform(ScreenActionKind action, string elementId, bool scrollDown, string? text = null)
    {
        // Scroll and Submit-via-Enter don't need a cached element; everything else does.
        var needsElement = action is not (ScreenActionKind.Scroll or ScreenActionKind.Submit);
        if (!_cache.TryGetValue(elementId, out var e) && needsElement) return false;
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
                case ScreenActionKind.Type:
                    return TypeInto(e!.Element, text ?? "");
                case ScreenActionKind.Submit:
                    // A named submit control → invoke it; otherwise press Enter on whatever has focus.
                    return e is not null ? Invoke(e.Element) : PressEnter();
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

    // Fill a field with text. ValuePattern is the clean path for standard edit controls; but rich text areas
    // (Notepad, editors, many web inputs) don't support it, so fall back to REAL keystrokes via SendInput into
    // the focused control — which works everywhere. Focus the element first either way.
    private static bool TypeInto(AutomationElement el, string text)
    {
        var focused = false;
        try { el.SetFocus(); focused = true; } catch { }
        if (!focused) focused = ClickCenter(el); // clicking places the caret when SetFocus is unsupported

        try
        {
            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vp))
            {
                var value = (ValuePattern)vp;
                if (!value.Current.IsReadOnly) { value.SetValue(text); return true; }
            }
        }
        catch { }

        // Universal fallback: type the characters as real Unicode keystrokes.
        return focused && SendUnicode(text);
    }

    private static bool SendUnicode(string text)
    {
        if (text.Length == 0) return true;
        var inputs = new INPUT[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            inputs[i * 2] = KeyUnicode(text[i], up: false);
            inputs[i * 2 + 1] = KeyUnicode(text[i], up: true);
        }
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent > 0;
    }

    private static INPUT KeyUnicode(char c, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion
        {
            ki = new KEYBDINPUT { wVk = 0, wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0), time = 0, dwExtraInfo = 0 },
        },
    };

    private static bool PressEnter()
    {
        keybd_event(VK_RETURN, 0, 0, 0);
        keybd_event(VK_RETURN, 0, KEYEVENTF_KEYUP, 0);
        return true;
    }

    /// <summary>Extra windows to scan besides the foreground one — the window on top of each other screen and whatever's on
    /// the projector wall — each with a label ("on screen 2", "on the wall") so same-named controls stay distinguishable.</summary>
    public Func<IReadOnlyList<(nint Hwnd, string Where)>>? ExtraWindows { get; set; }

    // Buttons + links + editable fields (Edit AND Document, e.g. a Notepad/editor text area) inside a window (capped —
    // big apps have hundreds). ListItem: Edge's favorites-bar entries are ListItems, not buttons or links — leaving them
    // out made "open my Application overview favorite" impossible to find. Tabs + menu items too.
    private void ScanControls(List<ScreenElement> result, ref int n, AutomationElement root, nint hwnd, string suffix)
    {
        foreach (var (ctype, kind) in new[]
        {
            (ControlType.Button, ScreenElementKind.Button), (ControlType.Hyperlink, ScreenElementKind.Link),
            (ControlType.ListItem, ScreenElementKind.Link), (ControlType.TabItem, ScreenElementKind.Button),
            (ControlType.MenuItem, ScreenElementKind.Button),
            (ControlType.Edit, ScreenElementKind.Field), (ControlType.Document, ScreenElementKind.Field),
        })
        {
            AutomationElementCollection found;
            try { found = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ctype)); }
            catch { continue; }
            var added = 0;
            foreach (AutomationElement el in found)
            {
                if (added >= 40) break;
                if (!IsOnScreen(el)) continue;
                // A list item only counts if it DOES something: web nav menus wrap each link in a non-clickable list
                // item of the same name ("Apps and games" twice), which just made Marvin ask "which one?".
                if (ctype == ControlType.ListItem && !Supports(el, InvokePattern.Pattern)) continue;
                // SAFETY: never expose a PASSWORD field as typeable — Marvin must never enter
                // credentials, so a password box is invisible to the actor entirely.
                if (kind == ScreenElementKind.Field && IsPassword(el)) continue;
                // A text area often has NO accessible name — still targetable ("the text area"),
                // but buttons/links without a label are useless to name, so skip those.
                var fallback = kind == ScreenElementKind.Field ? "text area" : "";
                var name = SafeName(el, fallback);
                if (name.Length == 0) continue;
                Add(result, ref n, el, hwnd, kind, name + suffix);
                added++;
            }
        }
    }

    private static bool Supports(AutomationElement el, AutomationPattern p)
    {
        try { return el.TryGetCurrentPattern(p, out _); } catch { return false; }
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
            ScreenElementKind.Field => "field",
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

    private static bool IsPassword(AutomationElement el)
    {
        try { return el.Current.IsPassword; } catch { return true; } // if unsure, treat as password (safer)
    }

    private const uint WM_CLOSE = 0x0010;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004, MOUSEEVENTF_WHEEL = 0x0800;
    private const byte VK_RETURN = 0x0D;
    private const uint KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;
    private const uint INPUT_KEYBOARD = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public nint dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
}
