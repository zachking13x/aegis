using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Aegis.App;

/// <summary>
/// The barehands "Stage". Two modes:
///  • DEMO (drive=false): a full-screen glass board — grab/throw/stretch/clap the panels (a sandbox).
///  • HAND MODE (drive=true): control your REAL apps. The webcam tracker runs OFF-SCREEN (invisible), a
///    transparent click-through ring floats over the desktop, and a FIST grabs the actual window under the ring
///    and moves it with your hand — via Windows' own SetWindowPos, NOT fake mouse clicks. That's why it can't
///    stray-click your apps and doesn't jump: the grab position follows the wrist, not the curling fingertip.
/// Reuses the local MediaPipe assets and its own WebView2 env + anti-throttle args. Never touches the cockpit orb.
/// </summary>
public sealed class StageWindow : Window
{
    private readonly WebView2 _web = new();
    private readonly bool _drive;
    private HandOverlay? _overlay;

    // Grabbed real window (hand mode). Fist = grab & move; pinch = click (separate gesture).
    private nint _grabHwnd;
    private int _grabWinX, _grabWinY, _grabHandX, _grabHandY;

    public StageWindow(bool drive = false)
    {
        _drive = drive;
        Background = Brushes.Black;
        Content = _web;

        if (drive)
        {
            Title = "AEGIS — Hand mode (tracker)";
            Width = 320; Height = 240; ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual; Left = -4000; Top = -4000; // tracker stays hidden
            SourceInitialized += (_, _) => ApplyNoActivate();
            _overlay = new HandOverlay();
            Loaded += (_, _) => _overlay.Show();
        }
        else
        {
            Title = "AEGIS — Stage (barehands)";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }

        Loaded += async (_, _) => await InitAsync();
        Closed += (_, _) => { _grabHwnd = 0; try { _overlay?.Close(); } catch { } try { _web.Dispose(); } catch { } };
    }

    private async Task InitAsync()
    {
        try
        {
            _web.DefaultBackgroundColor = _drive ? System.Drawing.Color.Transparent : System.Drawing.Color.Black;
            var opts = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments =
                    "--disable-background-timer-throttling --disable-renderer-backgrounding " +
                    "--disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion",
            };
            var env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: Path.Combine(Aegis.Core.AegisPaths.DataDir, "webview2-stage"),
                options: opts);
            await _web.EnsureCoreWebView2Async(env);

            var core = _web.CoreWebView2;
            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false; s.IsStatusBarEnabled = false; s.IsZoomControlEnabled = false;

            var assetsRoot = Path.Combine(AppContext.BaseDirectory, "Assets");
            core.SetVirtualHostNameToFolderMapping("aegis-stage", assetsRoot, CoreWebView2HostResourceAccessKind.Allow);
            core.PermissionRequested += (_, e) =>
            {
                if (e.PermissionKind == CoreWebView2PermissionKind.Camera) e.State = CoreWebView2PermissionState.Allow;
            };
            core.WebMessageReceived += OnWebMessage;

            core.Navigate(_drive ? "https://aegis-stage/stage/stage.html?drive=1" : "https://aegis-stage/stage/stage.html");
        }
        catch (Exception ex) { Log("host error: " + ex.Message); }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var json = e.TryGetWebMessageAsString();
            if (string.IsNullOrEmpty(json)) return;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

            if (type == "cursor" && _drive)
            {
                if (root.TryGetProperty("lost", out var l) && l.ValueKind == JsonValueKind.True)
                { _overlay?.HideRing(); _grabHwnd = 0; return; }

                var x = root.GetProperty("x").GetDouble();
                var y = root.GetProperty("y").GetDouble();
                var down = root.TryGetProperty("down", out var d) && d.ValueKind == JsonValueKind.True;   // fist = grab
                var click = root.TryGetProperty("click", out var c) && c.ValueKind == JsonValueKind.True; // dwell = click
                _overlay?.SetCursor(x, y, down);

                var pt = ScreenPoint(x, y);
                if (click && (_overlay?.PanelAt(x, y) ?? -1) < 0) ClickAt(pt.X, pt.Y); // hover-click a real window (not through a panel)
                if (down)
                {
                    if (!(_overlay?.IsGrabbingPanel ?? false) && _grabHwnd == 0)
                    {
                        if (!(_overlay?.BeginPanelGrab(x, y) ?? false)) TryGrab(pt); // a summoned panel wins; else grab the window
                    }
                    if (_overlay?.IsGrabbingPanel ?? false) _overlay.DragPanel(x, y);
                    else if (_grabHwnd != 0) MoveGrabbed(pt);
                }
                else { _grabHwnd = 0; _overlay?.EndPanelGrab(); }
                return;
            }
            if (type == "resize" && _drive) { HandleResize(root); return; } // two-hand resize of the grabbed window
            if (type == "clap" && _drive) { ShowDesktopToggle(); return; } // clap = minimize all / restore
            if (type == "ready") Log("stage ready" + (_drive ? " [hand mode — window control]" : " [demo]"));
            else if (type == "error") Log("stage error: " + (root.TryGetProperty("message", out var m) ? m.GetString() : "?"));
        }
        catch { }
    }

    // Grab the top-level window under the ring — skipping the desktop, the shell, and our own windows.
    private void TryGrab(POINT pt)
    {
        var hwnd = GetAncestor(WindowFromPoint(pt), GA_ROOT);
        if (hwnd == 0 || hwnd == GetDesktopWindow() || hwnd == GetShellWindow()) return;
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return;
        var self = new WindowInteropHelper(this).Handle;
        var overlay = _overlay is not null ? new WindowInteropHelper(_overlay).Handle : 0;
        if (hwnd == self || hwnd == overlay) return;
        if (!GetWindowRect(hwnd, out var r)) return;
        _grabHwnd = hwnd; _grabWinX = r.Left; _grabWinY = r.Top; _grabHandX = pt.X; _grabHandY = pt.Y;
        Log($"grabbed window 0x{hwnd:X} at {r.Left},{r.Top}");
    }

    private void MoveGrabbed(POINT pt)
    {
        if (!IsWindow(_grabHwnd)) { _grabHwnd = 0; return; }
        var nx = _grabWinX + (pt.X - _grabHandX);
        var ny = _grabWinY + (pt.Y - _grabHandY);
        SetWindowPos(_grabHwnd, 0, nx, ny, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // A quick fist-tap in place = a left click there (buttons, links, icons). Deliberate gesture, so it won't
    // stray-fire like continuous cursor-clicking did.
    private void ClickAt(int x, int y)
    {
        SetCursorPos(x, y);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
        Log($"click at {x},{y}");
    }

    // Two-hand resize: scale the grabbed window by the change in hand distance, keeping its top-left fixed.
    private bool _resizing;
    private int _rzLeft, _rzTop, _rzBaseW, _rzBaseH;
    private double _rzBaseD;
    private void HandleResize(JsonElement root)
    {
        if (!(root.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True)) { _resizing = false; return; }
        var panel = _overlay?.IsGrabbingPanel ?? false;
        if (!panel && (_grabHwnd == 0 || !IsWindow(_grabHwnd))) { _resizing = false; return; } // need a grabbed panel or window
        var d = root.GetProperty("d").GetDouble();
        if (!_resizing)
        {
            _rzBaseD = Math.Max(0.03, d); _resizing = true;
            if (panel) _overlay!.BeginPanelResize();
            else { if (!GetWindowRect(_grabHwnd, out var r)) { _resizing = false; return; } _rzLeft = r.Left; _rzTop = r.Top; _rzBaseW = r.Right - r.Left; _rzBaseH = r.Bottom - r.Top; }
            return;
        }
        var scale = Math.Clamp(d / _rzBaseD, 0.3, 4);
        if (panel) _overlay?.ResizeHeldPanel(scale);
        else SetWindowPos(_grabHwnd, 0, _rzLeft, _rzTop, (int)(_rzBaseW * scale), (int)(_rzBaseH * scale), SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // Clap → Win+D (show desktop; clap again restores). Minimizes your apps, not the transparent overlay.
    private void ShowDesktopToggle()
    {
        keybd_event(VK_LWIN, 0, 0, 0); keybd_event(VK_D, 0, 0, 0);
        keybd_event(VK_D, 0, KEYEVENTF_KEYUP, 0); keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, 0);
        Log("clap → show desktop");
    }

    /// <summary>Summon a glass panel into the overlay (hand mode only). Nothing shows until this is called.</summary>
    public void SummonPanel(string title, string? body = null) => _overlay?.SummonPanel(title, body);
    public void ClearPanels() => _overlay?.ClearPanels();

    private static POINT ScreenPoint(double nx, double ny)
    {
        var b = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        return new POINT { X = b.Left + (int)(Math.Clamp(nx, 0, 1) * b.Width), Y = b.Top + (int)(Math.Clamp(ny, 0, 1) * b.Height) };
    }

    private void ApplyNoActivate()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    private static void Log(string line)
    {
        try { File.AppendAllText(Path.Combine(Aegis.Core.AegisPaths.DataDir, "stage-init.log"), $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}"); }
        catch { }
    }

    // ---- Win32 ----
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    private const uint GA_ROOT = 2;
    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80; private const int WS_EX_NOACTIVATE = 0x8000000;
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hWnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
    private const uint MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4, KEYEVENTF_KEYUP = 0x2;
    private const byte VK_LWIN = 0x5B, VK_D = 0x44;
}
