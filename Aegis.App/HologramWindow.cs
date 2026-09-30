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

    public HologramWindow(string? modelPath = null, string? label = null)
    {
        _modelPath = modelPath; _label = label;
        Title = "AEGIS — Hologram";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 560; Height = 560;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = _web;

        // Center on the PRIMARY (main) screen — CenterScreen was landing on a secondary monitor.
        Loaded += (_, _) =>
        {
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = (SystemParameters.PrimaryScreenHeight - Height) / 2;
        };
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
            var env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: Path.Combine(Aegis.Core.AegisPaths.DataDir, "webview2-holo"));
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false; s.IsStatusBarEnabled = false; s.IsZoomControlEnabled = false;
            core.SetVirtualHostNameToFolderMapping("aegis-stage",
                Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Allow);
            var url = "https://aegis-stage/stage/hologram.html";
            if (!string.IsNullOrWhiteSpace(_modelPath))
                url += "?model=" + Uri.EscapeDataString(_modelPath) + "&label=" + Uri.EscapeDataString(_label ?? "");
            core.Navigate(url);
        }
        catch { }
    }

    private void ApplyClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOOLWINDOW = 0x80;
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hWnd, int index, int value);
}
