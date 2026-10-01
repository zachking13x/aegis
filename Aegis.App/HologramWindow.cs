using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Aegis.App;

/// <summary>
/// Airglass P0 — a floating 3D HOLOGRAM over the desktop: a transparent, click-through WebView2 running three.js
/// (hologram.html), so a glowing model hovers on screen. Non-interactive for now; a later phase drives its
/// rotation/scale from the hand tracker. Its own WebView2 user-data folder so transparency doesn't clash with
/// the Stage/gesture environments. Never touches the cockpit orb.
/// </summary>
public sealed class HologramWindow : Window
{
    private readonly WebView2 _web = new();
    private readonly string? _modelPath, _label;
    private readonly Monitors.Info _screen;
    private double _scale = 1;   // mirrors the page's user scale, so the grab target tracks the model's size

    internal HologramWindow(string? modelPath = null, string? label = null, Monitors.Info? screen = null)
    {
        _modelPath = modelPath; _label = label;
        _screen = screen ?? Monitors.All().FirstOrDefault(m => m.IsPrimary) ?? Monitors.All()[0];
        Title = "AEGIS — Hologram";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = _web;

        // Fill the whole target display (the main screen, or the projector in wall mode) instead of sitting in a
        // fixed 560px box: the projection should be as big as the surface it's thrown on. SetWindowPos with raw
        // monitor bounds is DPI-proof, so it lands right on a mixed-DPI setup.
        Loaded += (_, _) => Monitors.FillWindow(this, _screen);
        SourceInitialized += (_, _) => ApplyClickThrough();
        Loaded += async (_, _) => await InitAsync();
        Closed += (_, _) => { try { _web.Dispose(); } catch { } };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    private async Task InitAsync()
    {
        try
        {
            _web.DefaultBackgroundColor = System.Drawing.Color.Transparent;
            // A transparent WebView2 drops HARDWARE-composited layers (WebGL, video) — only 2D DOM paints through.
            // The three.js canvas came out invisible (the caption text showed, the model didn't). Disabling GPU
            // *compositing* (not the GPU itself) makes it composite the final frame in software, so the WebGL
            // pixels + alpha reach the layered window. WebGL still runs on the GPU.
            var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disable-gpu-compositing" };
            var env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: Path.Combine(Aegis.Core.AegisPaths.DataDir, "webview2-holo"),
                options: options);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false; s.IsStatusBarEnabled = false; s.IsZoomControlEnabled = false;
            // DIAGNOSTIC: the page reports boot/imports/errors here so we can see why nothing renders.
            core.WebMessageReceived += (_, e) =>
            {
                try { HoloLog(e.TryGetWebMessageAsString()); } catch { }
            };
            core.SetVirtualHostNameToFolderMapping("aegis-stage",
                Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Allow);
            var url = "https://aegis-stage/stage/hologram.html";
            if (!string.IsNullOrWhiteSpace(_modelPath))
                url += "?model=" + Uri.EscapeDataString(_modelPath) + "&label=" + Uri.EscapeDataString(_label ?? "");
            core.Navigate(url);
        }
        catch { }
    }

    private static void HoloLog(string msg)
    {
        try { File.AppendAllText(Path.Combine(Aegis.Core.AegisPaths.DataDir, "hologram.log"), $"{DateTime.Now:HH:mm:ss.fff} {msg}\n"); }
        catch { }
    }

    // ---- hand control (called from StageWindow's gesture pipeline, on the UI thread) ----
    /// <summary>Is this screen point (physical px) on the PROJECTION? The window now fills the display, so the
    /// window rect would claim the whole screen and swallow every fist-grab and dwell-click; hit-test the
    /// subject's own footprint instead — centred, ~0.72 of the short side, tracking the user's scale.</summary>
    public bool ContainsScreenPoint(int px, int py)
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0 || !GetWindowRect(h, out var r)) return false;
        double w = r.Right - r.Left, ht = r.Bottom - r.Top;
        var half = Math.Min(w, ht) * 0.36 * _scale;
        double cx = r.Left + w / 2, cy = r.Top + ht / 2 - ht * 0.04;   // the subject rides a little above centre
        return Math.Abs(px - cx) <= half && Math.Abs(py - cy) <= half;
    }

    public void SetGrab(bool on) => Exec($"window.holoGrab&&window.holoGrab({(on ? "true" : "false")})");
    public void Rotate(double dyaw, double dpitch) => Exec($"window.holoRotate&&window.holoRotate({F(dyaw)},{F(dpitch)})");
    public void ScaleTo(double mult) { _scale = Math.Clamp(mult, 0.25, 4); Exec($"window.holoScaleTo&&window.holoScaleTo({F(mult)})"); }

    private void Exec(string js) { try { _web.CoreWebView2?.ExecuteScriptAsync(js); } catch { } }
    private static string F(double d) => d.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    private void ApplyClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOOLWINDOW = 0x80;
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hWnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT r);
}
