using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aegis.Core.Gestures;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ClickMode = Aegis.Core.Gestures.ClickMode; // disambiguate from System.Windows.Controls.ClickMode

namespace Aegis.App;

/// <summary>
/// Wave B hand control (P1 sandbox). A small window that runs the local MediaPipe HandLandmarker page in a
/// WebView2, receives the 21-landmark stream over postMessage, feeds it to the pure <see cref="GestureInterpreter"/>,
/// and — when the user flips "Drive cursor" on — moves the real OS cursor to the fingertip and left-clicks on an
/// air-tap. Camera-only, on his monitor; the projector is just another display later.
///
/// The preview (video + landmark overlay + live FPS/latency HUD from gesture.html) proves tracking works BEFORE
/// anything touches the OS cursor, so the first live test is safe. The page + its wasm/model are served from the
/// exe's Assets/gesture folder via a virtual-host mapping (MediaPipe needs sibling files, so it can't be a single
/// embedded string like the orb). Nothing here touches the cockpit orb — separate WebView2, separate window.
/// </summary>
public sealed class GestureCaptureWindow : Window
{
    private readonly WebView2 _web = new();
    // Dwell (hover-still → click) is the default now: pinch's thumb–index ratio shifts with camera distance/angle
    // so no fixed threshold held for Zach, but dwell needs no finger gesture at all — just hold the cursor still.
    // Pinch (grab + drag) and air-tap are still selectable via the Click button.
    private readonly GestureInterpreter _interp = new() { Mode = ClickMode.Dwell };
    private readonly Button _cursorBtn;
    private readonly Button _modeBtn;
    private readonly Settings _settings;
    private bool _driveCursor;
    private bool _pressed; // left button currently held down (pinch drag) — tracked so we release it exactly once

    public GestureCaptureWindow(Settings settings)
    {
        _settings = settings;
        // Apply any saved per-hand calibration so pinch + reach are already right for this user.
        if (settings.HandCalibrationLeft is { } l) _interp.SetCalibration("Left", l);
        if (settings.HandCalibrationRight is { } r) _interp.SetCalibration("Right", r);
        Title = "AEGIS — Hand control (beta)";
        Width = 560; Height = 480;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _cursorBtn = new Button { Padding = new Thickness(12, 8, 12, 8), FontSize = 14 };
        _cursorBtn.Click += (_, _) => SetDrive(!_driveCursor);
        _modeBtn = new Button { Padding = new Thickness(12, 8, 12, 8), FontSize = 14, Margin = new Thickness(8, 0, 0, 0) };
        _modeBtn.Click += (_, _) => CycleMode();
        SetDrive(false);
        UpdateModeLabel();

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
        bar.Children.Add(_cursorBtn);
        bar.Children.Add(_modeBtn);

        // Own rows, not overlaid: WebView2 is a separate-HWND (airspace) surface that draws ABOVE any WPF
        // element sharing its space, so the controls must sit in their own row beneath the camera view.
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_web, 0);
        Grid.SetRow(bar, 1);
        grid.Children.Add(_web);
        grid.Children.Add(bar);
        Content = grid;

        Loaded += async (_, _) => await InitAsync();
        Closed += (_, _) => { ReleaseHeld(); try { _web.Dispose(); } catch { } };
    }

    private void SetDrive(bool on)
    {
        _driveCursor = on;
        if (!on) ReleaseHeld(); // never leave the button held when you stop driving
        _cursorBtn.Content = on ? "Drive cursor: ON" : "Drive cursor: OFF";
    }

    // Cycle Pinch → Dwell → AirTap live so click feel can be tuned without a rebuild.
    private void CycleMode()
    {
        _interp.Mode = _interp.Mode switch
        {
            ClickMode.Pinch => ClickMode.Dwell,
            ClickMode.Dwell => ClickMode.AirTap,
            _ => ClickMode.Pinch,
        };
        UpdateModeLabel();
    }

    private void UpdateModeLabel()
    {
        var how = _interp.Mode switch
        {
            ClickMode.Pinch => "pinch thumb+index",
            ClickMode.Dwell => "hold still ~0.8s",
            _ => "poke forward",
        };
        _modeBtn.Content = $"Click: {_interp.Mode}  ({how})";
    }

    private async Task InitAsync()
    {
        try
        {
            _web.DefaultBackgroundColor = System.Drawing.Color.Black;
            // Keep the hand-tracking loop running at FULL SPEED when AEGIS is in the background / covered by the
            // app you're actually controlling. Chromium otherwise throttles timers, backgrounds the renderer, and
            // pauses "occluded" windows — which stalled pinch/tracking everywhere except on the AEGIS window itself.
            var opts = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments =
                    "--disable-background-timer-throttling --disable-renderer-backgrounding " +
                    "--disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion",
            };
            // Its OWN user-data folder: WebView2 requires every environment sharing a folder to pass IDENTICAL
            // options, and the cockpit's orb uses "webview2" with no args — sharing it here threw 0x8007139F.
            var env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: Path.Combine(Aegis.Core.AegisPaths.DataDir, "webview2-gesture"),
                options: opts);
            await _web.EnsureCoreWebView2Async(env);

            var core = _web.CoreWebView2;
            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false; s.IsStatusBarEnabled = false; s.IsZoomControlEnabled = false;

            // Serve the local page + its sibling wasm/model from the exe folder (offline, local-first).
            var assetDir = Path.Combine(AppContext.BaseDirectory, "Assets", "gesture");
            core.SetVirtualHostNameToFolderMapping("aegis-gesture", assetDir,
                CoreWebView2HostResourceAccessKind.Allow);

            // Grant the camera to our own local page only (same on-device posture as look_at_screen).
            core.PermissionRequested += (_, e) =>
            {
                if (e.PermissionKind == CoreWebView2PermissionKind.Camera) e.State = CoreWebView2PermissionState.Allow;
            };
            core.WebMessageReceived += OnWebMessage;

            core.Navigate("https://aegis-gesture/gesture.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Hand control couldn't start:\n" + ex.Message, "AEGIS",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // Runs on the UI thread (WebView2 raises this there), so cursor moves are a tight path — no dispatcher hop.
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var json = e.TryGetWebMessageAsString();
            if (string.IsNullOrEmpty(json)) return;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString();
            if (type == "calibration") { ApplyCalibration(root); return; }
            if (type != "hand") { ReleaseHeld(); return; } // nohand / calibrating → drop any drag, don't drive

            var t = root.GetProperty("t").GetDouble();
            var arr = root.GetProperty("lm");
            var lm = new List<HandPoint>(21);
            foreach (var p in arr.EnumerateArray())
                lm.Add(new HandPoint(p.GetProperty("x").GetDouble(), p.GetProperty("y").GetDouble(),
                    p.GetProperty("z").GetDouble()));

            // Select the calibration for whichever hand is in view (falls back to the default fit).
            if (root.TryGetProperty("hand", out var h) && h.ValueKind == JsonValueKind.String) _interp.UseHand(h.GetString());

            var f = _interp.Feed(lm, t);
            if (!_driveCursor || f is not { } g) { ReleaseHeld(); return; }

            GestureInput.MoveCursorNormalized(g.X, g.Y); // move BEFORE press so the button lands at the aim point
            if (g.Pressed && !_pressed) { _pressed = true; GestureInput.LeftDown(); }      // pinch closed → grab
            else if (!g.Pressed && _pressed) { _pressed = false; GestureInput.LeftUp(); }  // hand opened → drop
            if (g.Click) GestureInput.LeftClick(); // one-shot (air-tap / dwell modes)
        }
        catch { /* a malformed frame just gets dropped; the next one arrives in ~16ms */ }
    }

    // Release a held drag exactly once — on hand loss, when driving is turned off, or when the window closes —
    // so a pinch that vanishes can never leave the left button stuck down.
    private void ReleaseHeld()
    {
        if (!_pressed) return;
        _pressed = false;
        GestureInput.LeftUp();
    }

    // The calibration page finished measuring a hand: compute the fit, apply it live, and persist it per hand.
    private void ApplyCalibration(JsonElement root)
    {
        try
        {
            var hand = root.GetProperty("hand").GetString() ?? "Right";
            double D(string k) => root.GetProperty(k).GetDouble();
            var cal = GestureCalibration.FromSamples(
                D("pinchRatio"), D("openRatio"), D("xMin"), D("xMax"), D("yMin"), D("yMax"));
            _interp.SetCalibration(hand, cal);
            if (hand.Equals("Left", StringComparison.OrdinalIgnoreCase)) _settings.HandCalibrationLeft = cal;
            else _settings.HandCalibrationRight = cal;
            _settings.Save();
        }
        catch { /* a bad calibration payload just leaves the previous fit in place */ }
    }
}
