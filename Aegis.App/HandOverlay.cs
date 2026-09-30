using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Aegis.App;

/// <summary>
/// A full-screen, transparent, CLICK-THROUGH overlay that draws a glowing ring at the hand cursor — so hand mode
/// feels like "part of the screen", not a window. Pure WPF (no child HWND), so WS_EX_TRANSPARENT genuinely lets
/// clicks fall through to the desktop underneath; the webcam tracking runs invisibly elsewhere and just feeds
/// this the cursor position. The ring fills in while a fist is held (click/drag).
/// </summary>
public sealed class HandOverlay : Window
{
    private readonly Canvas _canvas = new();
    private readonly Ellipse _ring;
    private const double R = 30; // ring radius (px)

    public HandOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowState = WindowState.Maximized;
        IsHitTestVisible = false;
        Content = _canvas;

        var accent = Color.FromRgb(0x43, 0xE0, 0x7A);
        _ring = new Ellipse
        {
            Width = R * 2, Height = R * 2,
            Stroke = new SolidColorBrush(accent), StrokeThickness = 3,
            Fill = Brushes.Transparent,
            Effect = new DropShadowEffect { Color = accent, BlurRadius = 22, ShadowDepth = 0, Opacity = 0.7 },
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(_ring);

        // Apply click-through at HWND creation AND after the (maximized, layered) window is fully shown — WPF can
        // re-assert ex-styles during maximize, which would otherwise let the overlay swallow the injected clicks.
        SourceInitialized += (_, _) => MakeClickThrough();
        Loaded += (_, _) => MakeClickThrough();
    }

    /// <summary>Place the ring at a normalized screen position; fill it while a fist is held.</summary>
    public void SetCursor(double x01, double y01, bool down)
    {
        var w = _canvas.ActualWidth > 0 ? _canvas.ActualWidth : ActualWidth;
        var h = _canvas.ActualHeight > 0 ? _canvas.ActualHeight : ActualHeight;
        Canvas.SetLeft(_ring, x01 * w - R);
        Canvas.SetTop(_ring, y01 * h - R);
        _ring.Fill = down ? new SolidColorBrush(Color.FromArgb(0x55, 0x43, 0xE0, 0x7A)) : Brushes.Transparent;
        _ring.StrokeThickness = down ? 5 : 3;
        _ring.Visibility = Visibility.Visible;
    }

    public void HideRing() => _ring.Visibility = Visibility.Collapsed;

    private void MakeClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_NOACTIVATE = 0x8000000;
    private const int WS_EX_TOOLWINDOW = 0x80;
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hWnd, int index, int value);
}
