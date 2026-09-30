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

    // ---- summon-able glass panels (nothing shows until summoned; live in this same overlay) ----
    private sealed class Panel { public Border El = null!; public double Cx = 0.5, Cy = 0.45, W = 0.24, H = 0.2, Vx, Vy; }
    private readonly List<Panel> _panels = new();
    private int _heldPanel = -1;
    private double _pgOffX, _pgOffY;
    private const double ThrowSpeed = 0.028; // per-frame drag speed above which a release = a throw (dismiss)

    public int PanelCount => _panels.Count;

    public void SummonPanel(string title, string? body = null)
    {
        var accent = Color.FromRgb(0x43, 0xE0, 0x7A);
        var stack = new System.Windows.Controls.StackPanel { Margin = new Thickness(15, 13, 15, 13) };
        stack.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = title, Foreground = new SolidColorBrush(accent), FontFamily = new FontFamily("Segoe UI"),
            FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(body))
            stack.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = body, Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0xF1, 0xE1)),
                FontFamily = new FontFamily("Segoe UI"), FontSize = 13, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0), LineHeight = 19,
            });
        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x6E, 0x0E, 0x2A, 0x1C)), // frosted placeholder; Claude Design polishes
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(12),
            Effect = new DropShadowEffect { Color = accent, BlurRadius = 28, ShadowDepth = 0, Opacity = 0.4 },
            IsHitTestVisible = false, Child = stack,
        };
        var p = new Panel { El = border, Cx = 0.5, Cy = 0.42, H = string.IsNullOrWhiteSpace(body) ? 0.14 : 0.26 };
        _panels.Add(p); _canvas.Children.Add(border); Layout(p);
    }

    public void ClearPanels()
    {
        foreach (var p in _panels) _canvas.Children.Remove(p.El);
        _panels.Clear(); _heldPanel = -1;
    }

    private void Layout(Panel p)
    {
        var w = _canvas.ActualWidth > 0 ? _canvas.ActualWidth : ActualWidth;
        var h = _canvas.ActualHeight > 0 ? _canvas.ActualHeight : ActualHeight;
        p.El.Width = p.W * w; p.El.Height = p.H * h;
        Canvas.SetLeft(p.El, (p.Cx - p.W / 2) * w);
        Canvas.SetTop(p.El, (p.Cy - p.H / 2) * h);
    }

    /// <summary>Topmost panel under a normalized point, or -1.</summary>
    public int PanelAt(double x01, double y01)
    {
        for (var i = _panels.Count - 1; i >= 0; i--)
        {
            var p = _panels[i];
            if (Math.Abs(x01 - p.Cx) <= p.W / 2 && Math.Abs(y01 - p.Cy) <= p.H / 2) return i;
        }
        return -1;
    }

    public bool IsGrabbingPanel => _heldPanel >= 0;

    /// <summary>Start dragging the panel under the point (if any). Returns true if a panel was grabbed.</summary>
    public bool BeginPanelGrab(double x01, double y01)
    {
        var i = PanelAt(x01, y01);
        if (i < 0) return false;
        _heldPanel = i; _pgOffX = _panels[i].Cx - x01; _pgOffY = _panels[i].Cy - y01;
        _panels[i].El.Opacity = 0.9;
        return true;
    }

    public void DragPanel(double x01, double y01)
    {
        if (_heldPanel < 0) return;
        var p = _panels[_heldPanel];
        double ncx = Math.Clamp(x01 + _pgOffX, 0, 1), ncy = Math.Clamp(y01 + _pgOffY, 0, 1);
        p.Vx = ncx - p.Cx; p.Vy = ncy - p.Cy;   // per-frame velocity, for throw-to-dismiss
        p.Cx = ncx; p.Cy = ncy; Layout(p);
    }

    public void EndPanelGrab()
    {
        if (_heldPanel < 0) return;
        var p = _panels[_heldPanel];
        p.El.Opacity = 1; _heldPanel = -1;
        if (Math.Abs(p.Vx) + Math.Abs(p.Vy) > ThrowSpeed) FlingOff(p); // a fast flick throws it away
    }

    // Two-hand resize of the currently grabbed panel (same gesture as resizing a window).
    private double _pgBaseW, _pgBaseH;
    public bool BeginPanelResize()
    {
        if (_heldPanel < 0) return false;
        _pgBaseW = _panels[_heldPanel].W; _pgBaseH = _panels[_heldPanel].H;
        return true;
    }
    public void ResizeHeldPanel(double scale)
    {
        if (_heldPanel < 0) return;
        var p = _panels[_heldPanel];
        p.W = Math.Clamp(_pgBaseW * scale, 0.1, 0.8);
        p.H = Math.Clamp(_pgBaseH * scale, 0.08, 0.85);
        Layout(p);
    }

    // Throw-to-dismiss: coast in the release direction, fading, then remove when off-screen / faded out.
    private void FlingOff(Panel p)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            p.Cx += p.Vx * 1.6; p.Cy += p.Vy * 1.6; p.El.Opacity *= 0.88; Layout(p);
            if (p.El.Opacity < 0.08 || p.Cx < -0.3 || p.Cx > 1.3 || p.Cy < -0.3 || p.Cy > 1.3)
            { timer.Stop(); _panels.Remove(p); _canvas.Children.Remove(p.El); }
        };
        timer.Start();
    }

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
