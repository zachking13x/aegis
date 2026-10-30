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

    // Grabbed real window (hand mode). Fist = grab & move; dwell = click; flick-on-release = snap.
    private nint _grabHwnd;
    private int _grabWinX, _grabWinY, _grabHandX, _grabHandY;
    private POINT _prevPt; private int _flickVX, _flickVY; private bool _hasPrev;
    private POINT _lastPt; // where the ring is now — for "close/maximize/minimize THIS" (the window under it)
    private const int SnapSpeed = 12; // loose release-gate (px); the real decision is aspect-normalized in SnapWindow

    // Hologram hand control (wired by App): a fist over the floating hologram orbits it; two fists scale it.
    // The hologram is a separate click-through window, so grabbing it here takes priority over the window behind.
    public Func<int, int, bool>? IsOverHologram;
    public Action<bool>? HoloGrab;
    public Action<double, double>? HoloRotate;
    public Action<double>? HoloScaleTo;
    public Func<nint, bool>? FlingToWall;   // hand-throw a grabbed window onto the projector (false = no wall up)
    public Func<int>? WallSide;             // -1/+1 = which side of the main screen the projector is on, 0 = none
    private bool _holoGrab;
    private double _holoScale = 1, _holoScaleBase = 1;

    public StageWindow(bool drive = false)
    {
        _drive = drive;
        Background = Brushes.Black;
        Content = _web;

        if (drive)
        {
            Title = "Marvin — Hand mode (tracker)";
            Width = 320; Height = 240; ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual; Left = -4000; Top = -4000; // tracker stays hidden
            SourceInitialized += (_, _) => ApplyNoActivate();
            _overlay = new HandOverlay();
            Loaded += (_, _) => _overlay.Show();
        }
        else
        {
            Title = "Marvin — Stage (barehands)";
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
                _lastPt = pt; // remember where the ring is for "close/maximize/minimize this"
                // hover-click a real window — but not through a panel, and not when over the hologram (you're orbiting it)
                if (click && (_overlay?.PanelAt(x, y) ?? -1) < 0 && !(IsOverHologram?.Invoke(pt.X, pt.Y) ?? false)) ClickAt(pt.X, pt.Y);
                if (down)
                {
                    if (!(_overlay?.IsGrabbingPanel ?? false) && !_holoGrab && _grabHwnd == 0)
                    {
                        if (_overlay?.BeginPanelGrab(x, y) ?? false) { }   // a summoned panel wins
                        else if (BeginHoloGrab(pt)) { }                    // then the floating hologram (orbit it)
                        else TryGrab(pt);                                  // else grab the real window
                    }
                    if (_overlay?.IsGrabbingPanel ?? false) _overlay.DragPanel(x, y);
                    else if (_holoGrab) DragHolo(pt);
                    else if (_grabHwnd != 0) MoveGrabbed(pt);
                }
                else // open hand: on the release edge, a fast flick snaps the window
                {
                    if (_grabHwnd != 0 && IsWindow(_grabHwnd) && TryFlingToWall(_grabHwnd, _flickVX, _flickVY)) { }
                    else if (_grabHwnd != 0 && IsWindow(_grabHwnd) && Math.Abs(_flickVX) + Math.Abs(_flickVY) > SnapSpeed)
                        SnapWindow(_grabHwnd, _flickVX, _flickVY);
                    if (_holoGrab) { _holoGrab = false; HoloGrab?.Invoke(false); } // resume the idle spin
                    _grabHwnd = 0; _hasPrev = false; _resizing = false; _overlay?.EndPanelGrab();
                }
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
        _prevPt = pt; _flickVX = _flickVY = 0; _hasPrev = true;
        Log($"grabbed window 0x{hwnd:X} at {r.Left},{r.Top}");
    }

    // A fist over the floating hologram grabs IT (not the click-through window behind it) → orbit it with the hand.
    private bool BeginHoloGrab(POINT pt)
    {
        if (!(IsOverHologram?.Invoke(pt.X, pt.Y) ?? false)) return false;
        _holoGrab = true; _prevPt = pt; _hasPrev = true;
        HoloGrab?.Invoke(true); // pause the idle spin while held
        return true;
    }

    // Hand movement while holding the hologram → orbit: horizontal = yaw, vertical = pitch (~0.008 rad/px).
    private void DragHolo(POINT pt)
    {
        if (_hasPrev) HoloRotate?.Invoke((pt.X - _prevPt.X) * 0.008, (pt.Y - _prevPt.Y) * 0.008);
        _prevPt = pt; _hasPrev = true;
    }

    private void MoveGrabbed(POINT pt)
    {
        if (!IsWindow(_grabHwnd)) { _grabHwnd = 0; return; }
        if (_hasPrev) { _flickVX = pt.X - _prevPt.X; _flickVY = pt.Y - _prevPt.Y; } // for flick-to-snap on release
        _prevPt = pt; _hasPrev = true;
        var nx = _grabWinX + (pt.X - _grabHandX);
        var ny = _grabWinY + (pt.Y - _grabHandY);
        SetWindowPos(_grabHwnd, 0, nx, ny, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    // Throw it at the projector: a HARD sideways fling toward the wall's side (~2.5× a snap flick), or a window
    // already dragged past the main screen's edge on that side. A normal flick still snaps to a half.
    private bool TryFlingToWall(nint hwnd, int vx, int vy)
    {
        var side = WallSide?.Invoke() ?? 0;
        if (FlingToWall is null || side == 0) return false;
        var wa = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        double nvx = (double)vx / Math.Max(1, wa.Width), nvy = (double)vy / Math.Max(1, wa.Height);
        var hard = nvx * side >= 0.035 && Math.Abs(nvx) > Math.Abs(nvy) * 1.5;
        var pastEdge = GetWindowRect(hwnd, out var r) && (side > 0 ? (r.Left + r.Right) / 2 > wa.Right : (r.Left + r.Right) / 2 < wa.Left);
        if (!hard && !pastEdge) return false;
        Log($"fling to wall 0x{hwnd:X} nvx={nvx:0.000} pastEdge={pastEdge}");
        return FlingToWall(hwnd);
    }

    // Flick a grabbed window: left/right → snap that half, up → maximize, down → minimize.
    private void SnapWindow(nint hwnd, int vx, int vy)
    {
        var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1040);
        // Compare the flick in SCREEN-PROPORTIONAL terms — a wide screen otherwise makes any sideways drift beat
        // the vertical motion, so down-flicks were snapping left.
        double nvx = (double)vx / Math.Max(1, wa.Width), nvy = (double)vy / Math.Max(1, wa.Height);
        const double Min = 0.014; // fraction of the screen per frame to count as a flick
        if (Math.Abs(nvx) >= Math.Abs(nvy))
        {
            if (Math.Abs(nvx) < Min) return;
            if (vx < 0) SetWindowPos(hwnd, 0, wa.Left, wa.Top, wa.Width / 2, wa.Height, SWP_NOZORDER | SWP_NOACTIVATE);
            else SetWindowPos(hwnd, 0, wa.Left + wa.Width / 2, wa.Top, wa.Width / 2, wa.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        }
        else
        {
            if (Math.Abs(nvy) < Min) return;
            ShowWindow(hwnd, vy < 0 ? SW_MAXIMIZE : SW_MINIMIZE);
        }
        Log($"snap window 0x{hwnd:X} nv={nvx:0.000},{nvy:0.000}");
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
        if (!panel && !_holoGrab && (_grabHwnd == 0 || !IsWindow(_grabHwnd))) { _resizing = false; return; } // need a grabbed panel, hologram, or window
        var d = root.GetProperty("d").GetDouble();
        if (!_resizing)
        {
            _rzBaseD = Math.Max(0.03, d); _resizing = true;
            if (panel) _overlay!.BeginPanelResize();
            else if (_holoGrab) _holoScaleBase = _holoScale;   // scale the hologram from its current size
            else { if (!GetWindowRect(_grabHwnd, out var r)) { _resizing = false; return; } _rzLeft = r.Left; _rzTop = r.Top; _rzBaseW = r.Right - r.Left; _rzBaseH = r.Bottom - r.Top; }
            return;
        }
        var scale = Math.Clamp(d / _rzBaseD, 0.3, 4);
        if (panel) _overlay?.ResizeHeldPanel(scale);
        else if (_holoGrab) { _holoScale = Math.Clamp(_holoScaleBase * scale, 0.25, 4); HoloScaleTo?.Invoke(_holoScale); }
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
    /// <summary>The hand-mode overlay (ring + the main screen's panels), for Airglass to restack.</summary>
    internal HandOverlay? PanelOverlay => _overlay;

    public void SummonPanel(string title, string? body = null, string? kind = null) => _overlay?.SummonPanel(title, body, kind);
    public void ClearPanels() => _overlay?.ClearPanels();

    /// <summary>Act on the window the ring is currently over — "close/maximize/minimize this".</summary>
    public void ActOnWindowUnderRing(string action)
    {
        var hwnd = GetAncestor(WindowFromPoint(_lastPt), GA_ROOT);
        if (hwnd == 0 || hwnd == GetDesktopWindow() || hwnd == GetShellWindow() || !IsWindowVisible(hwnd)) return;
        var self = new WindowInteropHelper(this).Handle;
        var overlay = _overlay is not null ? new WindowInteropHelper(_overlay).Handle : 0;
        if (hwnd == self || hwnd == overlay) return;
        switch (action)
        {
            case "close": PostMessage(hwnd, WM_CLOSE, 0, 0); break;   // sends the normal close (apps can still prompt to save)
            case "max": ShowWindow(hwnd, SW_MAXIMIZE); break;
            case "min": ShowWindow(hwnd, SW_MINIMIZE); break;
        }
        Log($"window action '{action}' on 0x{hwnd:X}");
    }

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
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern nint PostMessage(nint hwnd, uint msg, nint w, nint l);
    private const int SW_MAXIMIZE = 3, SW_MINIMIZE = 6;
    private const uint WM_CLOSE = 0x0010;
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hWnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
    private const uint MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4, KEYEVENTF_KEYUP = 0x2;
    private const byte VK_LWIN = 0x5B, VK_D = 0x44;
}
