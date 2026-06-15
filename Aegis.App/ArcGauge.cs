using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Aegis.App;

/// <summary>
/// TASK-42 radial gauge: a 270° arc that sweeps to its value, label + value + a sub-line
/// (e.g. temperature) in the centre, accent outer-glow. Sweep animates at 30fps (R7 budget).
/// Geometry is a Path/ArcSegment rebuilt as the animated fraction changes. Scalable so the
/// fullscreen cockpit can push large gauges out toward the monitor corners.
/// </summary>
public sealed class ArcGauge : Grid
{
    private readonly double _r;
    private readonly double _thick;
    private const double StartAngle = 225; // open at the bottom, 90° gap
    private const double MaxSweep = 270;

    private static readonly Color Cyan = Color.FromRgb(0x00, 0xD4, 0xFF);

    private readonly Path _value;
    private readonly DropShadowEffect _glow;
    private readonly TextBlock _valueText;
    private readonly TextBlock _subText;

    public static readonly DependencyProperty FracProperty = DependencyProperty.Register(
        nameof(Frac), typeof(double), typeof(ArcGauge),
        new PropertyMetadata(0.0, (d, e) => ((ArcGauge)d).Rebuild((double)e.NewValue)));

    public double Frac { get => (double)GetValue(FracProperty); set => SetValue(FracProperty, value); }

    public ArcGauge(string label, double scale = 1.0)
    {
        _r = 62 * scale;
        _thick = 9 * scale;
        var trackBrush = new SolidColorBrush(Color.FromRgb(0x14, 0x22, 0x2E));
        trackBrush.Freeze();

        var size = 2 * (_r + _thick);
        Width = Height = size;
        var c = size / 2;

        var track = new Path
        {
            Stroke = trackBrush,
            StrokeThickness = _thick,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = BuildArc(c, c, _r, StartAngle, MaxSweep),
        };

        _glow = new DropShadowEffect { Color = Cyan, ShadowDepth = 0, BlurRadius = 13, Opacity = 0.85 };
        _value = new Path
        {
            Stroke = new SolidColorBrush(Cyan),
            StrokeThickness = _thick,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Effect = _glow,
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = label, HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E)),
            FontSize = 11 * scale, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Consolas"),
        });
        _valueText = new TextBlock
        {
            Text = "—", HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Brushes.White, FontSize = 21 * scale, FontWeight = FontWeights.Bold,
        };
        stack.Children.Add(_valueText);
        _subText = new TextBlock
        {
            Text = "", HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0x5B, 0x8C, 0xA0)),
            FontSize = 11.5 * scale, FontFamily = new FontFamily("Consolas"),
        };
        stack.Children.Add(_subText);

        Children.Add(track);
        Children.Add(_value);
        Children.Add(stack);
    }

    /// <summary>Set the gauge: fraction 0..1, centre value, accent (threshold) colour, sub-line.</summary>
    public void Set(double fraction, string valueText, Color accent, string sub = "")
    {
        _valueText.Text = valueText;
        _subText.Text = sub;
        ((SolidColorBrush)_value.Stroke).Color = accent;
        _glow.Color = accent;

        var anim = new DoubleAnimation(Math.Clamp(fraction, 0, 1), TimeSpan.FromMilliseconds(420))
        { EasingFunction = new QuadraticEase() };
        Timeline.SetDesiredFrameRate(anim, 30); // throttle (TASK-42 / R7)
        BeginAnimation(FracProperty, anim);
    }

    private void Rebuild(double frac)
    {
        var size = 2 * (_r + _thick);
        var c = size / 2;
        _value.Data = frac <= 0.003 ? null : BuildArc(c, c, _r, StartAngle, frac * MaxSweep);
    }

    private static Geometry BuildArc(double cx, double cy, double r, double startDeg, double sweepDeg)
    {
        Point P(double deg)
        {
            var a = deg * Math.PI / 180;
            return new Point(cx + r * Math.Sin(a), cy - r * Math.Cos(a)); // 0°=top, clockwise
        }

        var fig = new PathFigure { StartPoint = P(startDeg), IsClosed = false };
        fig.Segments.Add(new ArcSegment(
            P(startDeg + sweepDeg), new Size(r, r), 0,
            isLargeArc: sweepDeg > 180, SweepDirection.Clockwise, isStroked: true));
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        geo.Freeze();
        return geo;
    }
}
