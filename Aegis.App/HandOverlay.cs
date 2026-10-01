using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

    /// <param name="screen">Display to cover. Null = the main screen (maximized, as hand mode has always done);
    /// a monitor fills that display exactly, which is how panels get thrown on the wall/projector.</param>
    internal HandOverlay(Monitors.Info? screen = null)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        if (screen is null) WindowState = WindowState.Maximized;
        else { WindowStartupLocation = WindowStartupLocation.Manual; Loaded += (_, _) => Monitors.FillWindow(this, screen); }
        IsHitTestVisible = false;
        Content = _canvas;

        var accent = Accent;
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

    public void SummonPanel(string title, string? body = null, string? kind = null)
    {
        // Header: a lit dot + spaced-caps Bahnschrift, the same label voice as the Command Deck.
        var head = new System.Windows.Controls.StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
        head.Children.Add(new Ellipse
        {
            Width = 7, Height = 7, Fill = new SolidColorBrush(Accent), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 9, 0),
            Effect = new DropShadowEffect { Color = Accent, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.9 },
        });
        head.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = Views.DeckUi.Track(title.ToUpperInvariant()), Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xF0, 0xB4)),
            FontFamily = Views.DeckUi.LabelFont, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var stack = new System.Windows.Controls.StackPanel { Margin = new Thickness(19, 16, 19, 16) };
        stack.Children.Add(head);
        stack.Children.Add(new Rectangle    // hairline rule that fades out, like light running off the edge
        {
            Height = 1, Margin = new Thickness(0, 0, 0, 11),
            Fill = Grad(0, 0, 1, 0, (Color.FromArgb(0x99, Accent.R, Accent.G, Accent.B), 0),
                                    (Color.FromArgb(0x22, Accent.R, Accent.G, Accent.B), 0.55),
                                    (Color.FromArgb(0x00, Accent.R, Accent.G, Accent.B), 1)),
        });
        foreach (var el in Body(Core.Panels.PanelContent.Kind(kind), body)) stack.Children.Add(el);

        // Glass is faked: WPF can't blur the desktop behind a layered window, so the depth comes from a tinted
        // gradient body, a lit top edge, a sheen down the first third and corner brackets catching the light.
        var grid = new Grid();
        grid.Children.Add(new Rectangle
        {
            RadiusX = 13, RadiusY = 13, Margin = new Thickness(1), IsHitTestVisible = false,
            Fill = Grad(0, 0, 0.55, 1, (Color.FromArgb(0x1E, 0xB8, 0xFF, 0xD2), 0),
                                       (Color.FromArgb(0x08, 0xB8, 0xFF, 0xD2), 0.34),
                                       (Color.FromArgb(0x00, 0xB8, 0xFF, 0xD2), 0.62)),
        });
        foreach (var b in Brackets()) grid.Children.Add(b);
        grid.Children.Add(stack);

        var border = new Border
        {
            Background = Grad(0, 0, 0.6, 1, (Color.FromArgb(0xB3, 0x10, 0x2C, 0x1E), 0),
                                            (Color.FromArgb(0x9E, 0x07, 0x16, 0x0F), 0.55),
                                            (Color.FromArgb(0xAA, 0x03, 0x0A, 0x07), 1)),
            BorderBrush = Grad(0, 0, 0.35, 1, (Color.FromArgb(0xCC, 0x8F, 0xF0, 0xB4), 0),
                                              (Color.FromArgb(0x8C, Accent.R, Accent.G, Accent.B), 0.5),
                                              (Color.FromArgb(0x3D, 0x1F, 0x6B, 0x45), 1)),
            BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(14),
            Effect = new DropShadowEffect { Color = Accent, BlurRadius = 30, ShadowDepth = 0, Opacity = 0.32 },
            IsHitTestVisible = false, Child = grid, RenderTransformOrigin = new Point(0.5, 0.5),
        };
        // Cascade, so a second summon doesn't land dead-on the first and read as one smeared panel.
        // Now that a card hugs its content it's short, so the step has to clear the one before it — at the old
        // spacing three panels sat on top of each other and you couldn't read any of them.
        var n = _panels.Count % 4;
        var p = new Panel { El = border, Cx = 0.5 + 0.045 * n, Cy = 0.28 + 0.13 * n };
        p.H = MeasuredHeight(border, p.W);
        _panels.Add(p); _canvas.Children.Add(border); Layout(p); Materialize(border);
    }

    private static readonly Color Accent = Color.FromRgb(0x43, 0xE0, 0x7A);
    private static readonly Brush BodyText = new SolidColorBrush(Color.FromRgb(0xDC, 0xF1, 0xE1));
    private static readonly Brush DimText = new SolidColorBrush(Color.FromRgb(0x93, 0xA8, 0x9A));

    /// <summary>Draws the content in the shape the brain asked for — a paragraph reads badly for a schedule or a
    /// list, and these are meant to be glanced at from across the room.</summary>
    private static IEnumerable<UIElement> Body(Core.Panels.PanelKind kind, string? content)
    {
        var rows = Core.Panels.PanelContent.Rows(kind, content);
        if (rows.Count == 0) yield break;

        if (kind == Core.Panels.PanelKind.Metric)
        {
            yield return new System.Windows.Controls.TextBlock
            {
                Text = rows[0].Left, Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xFF, 0xF0)),
                FontFamily = Views.DeckUi.LabelFont, FontSize = 40, TextWrapping = TextWrapping.NoWrap,
                Effect = new DropShadowEffect { Color = Accent, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.55 },
            };
            if (rows[0].Right is { Length: > 0 } caption)
                yield return new System.Windows.Controls.TextBlock
                {
                    Text = Views.DeckUi.Track(caption.ToUpperInvariant()), Foreground = DimText,
                    FontFamily = Views.DeckUi.LabelFont, FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 0),
                };
            yield break;
        }

        if (kind == Core.Panels.PanelKind.Text)
        {
            yield return new System.Windows.Controls.TextBlock
            {
                Text = rows[0].Left, Foreground = BodyText, FontFamily = Views.DeckUi.SerifFont,
                FontSize = 14, TextWrapping = TextWrapping.Wrap, LineHeight = 21,
            };
            yield break;
        }

        foreach (var (row, i) in rows.Select((r, i) => (r, i)))
        {
            var line = new Grid { Margin = new Thickness(0, i == 0 ? 0 : 7, 0, 0) };
            if (kind == Core.Panels.PanelKind.List)
            {
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition());
                var dot = new Ellipse
                {
                    Width = 5, Height = 5, Fill = new SolidColorBrush(Accent), Margin = new Thickness(1, 7, 10, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                    Effect = new DropShadowEffect { Color = Accent, BlurRadius = 8, ShadowDepth = 0, Opacity = 0.8 },
                };
                line.Children.Add(dot);
                var text = new System.Windows.Controls.TextBlock
                {
                    Text = row.Left, Foreground = BodyText, FontFamily = Views.DeckUi.SerifFont,
                    FontSize = 14, TextWrapping = TextWrapping.Wrap, LineHeight = 20,
                };
                Grid.SetColumn(text, 1); line.Children.Add(text);
            }
            else   // Pairs: spaced-caps label on the left, the reading on the right
            {
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
                var label = new System.Windows.Controls.TextBlock
                {
                    Text = Views.DeckUi.Track(row.Left.ToUpperInvariant()), Foreground = DimText,
                    FontFamily = Views.DeckUi.LabelFont, FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 12, 0),
                };
                line.Children.Add(label);
                var value = new System.Windows.Controls.TextBlock
                {
                    Text = row.Right ?? "", Foreground = BodyText, FontFamily = Views.DeckUi.SerifFont,
                    FontSize = 14, TextWrapping = TextWrapping.Wrap, LineHeight = 20,
                };
                Grid.SetColumn(value, 1); line.Children.Add(value);
            }
            yield return line;
        }
    }

    /// <summary>Normalized height that just fits the panel's content, so a one-line note isn't a big empty box.</summary>
    private double MeasuredHeight(Border el, double w01)
    {
        var w = _canvas.ActualWidth > 0 ? _canvas.ActualWidth : ActualWidth;
        var h = _canvas.ActualHeight > 0 ? _canvas.ActualHeight : ActualHeight;
        if (w <= 0 || h <= 0) return 0.16;                       // overlay not laid out yet — a sane default
        el.Measure(new Size(w01 * w, double.PositiveInfinity));
        return Math.Clamp(el.DesiredSize.Height / h, 0.07, 0.55);
    }

    private static LinearGradientBrush Grad(double x1, double y1, double x2, double y2, params (Color c, double at)[] stops)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2) };
        foreach (var (c, at) in stops) b.GradientStops.Add(new GradientStop(c, at));
        b.Freeze();
        return b;
    }

    /// <summary>Four corner brackets, so the panel reads as a framed pane of glass rather than a rounded box.</summary>
    private static IEnumerable<Path> Brackets()
    {
        var geo = Geometry.Parse("M0,17 L0,6 Q0,0 6,0 L17,0");   // one rounded corner, traced
        geo.Freeze();
        var corners = new (HorizontalAlignment h, VerticalAlignment v, double sx, double sy)[]
        {
            (HorizontalAlignment.Left, VerticalAlignment.Top, 1, 1),
            (HorizontalAlignment.Right, VerticalAlignment.Top, -1, 1),
            (HorizontalAlignment.Left, VerticalAlignment.Bottom, 1, -1),
            (HorizontalAlignment.Right, VerticalAlignment.Bottom, -1, -1),
        };
        foreach (var (h, v, sx, sy) in corners)
            yield return new Path
            {
                Data = geo, Stroke = new SolidColorBrush(Color.FromArgb(0xD9, 0x8F, 0xF0, 0xB4)), StrokeThickness = 1.4,
                HorizontalAlignment = h, VerticalAlignment = v, Margin = new Thickness(7), IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(sx, sy),
            };
    }

    /// <summary>Summoned panels fade and scale in — they arrive like a projection, not a popped-in rectangle.
    /// The animations are released on completion so the drag/throw code can still set Opacity directly.</summary>
    private static void Materialize(Border el)
    {
        var scale = new ScaleTransform(0.93, 0.93);
        el.RenderTransform = scale;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(190);
        var fade = new DoubleAnimation(0, 1, dur) { EasingFunction = ease };
        fade.Completed += (_, _) => { el.BeginAnimation(OpacityProperty, null); el.Opacity = 1; };
        el.BeginAnimation(OpacityProperty, fade);
        var grow = new DoubleAnimation(0.93, 1, dur) { EasingFunction = ease };
        grow.Completed += (_, _) => { scale.BeginAnimation(ScaleTransform.ScaleXProperty, null); scale.BeginAnimation(ScaleTransform.ScaleYProperty, null); scale.ScaleX = scale.ScaleY = 1; };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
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
