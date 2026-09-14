using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Aegis.App.Theming;

/// <summary>
/// TASK-THEME0 animated background — pure code-drawn (no images/video) but ALWAYS in motion: every
/// theme carries drifting mist, volumetric light shafts, and live particles, plus its own signature
/// layer (pine depth, overhead canopy + dappled light + falling leaves, shelves with flickering lit
/// niches + candle flames, floating books). All scenery is LOW-opacity backdrop — gauges/numbers live
/// above it and stay bright (legibility is the hard rule). Animations are ~30fps; <paramref name="reduced"/>
/// thins everything for the overlay's R7 budget.
/// </summary>
internal sealed class ThemeBackground
{
    private readonly Canvas _canvas;
    private readonly Random _rng = new();
    private readonly List<(DependencyObject Target, DependencyProperty Prop)> _animated = new();

    public ThemeBackground(Canvas canvas) => _canvas = canvas;

    public void Build(Theme t, double w, double h, bool reduced)
    {
        Clear();
        if (w < 60 || h < 60) return;
        var f = reduced ? 0.4 : 1.0; // density factor

        switch (t.Scene)
        {
            case SceneKind.Cyberpunk:
                Mist(t, w, h, N(2, f)); LightShafts(t, w, h, N(3, f)); RisingMotes(t, w, h, N(24, f));
                break;

            case SceneKind.DeepWild:
                Mist(t, w, h, N(4, f)); LightShafts(t, w, h, N(2, f)); Fireflies(t, w, h, N(30, f));
                break;

            case SceneKind.Treeline: // the misty-forest, god-rays-through-pines look
                Mist(t, w, h, N(4, f)); Pines(t, w, h, reduced);
                LightShafts(t, w, h, N(4, f)); FallingLeaves(t, w, h, N(16, f));
                Fireflies(t, w, h, N(16, f));
                break;

            case SceneKind.Canopy: // looking up: foliage + branches + dappled sun + drifting leaves
                Mist(t, w, h, N(1, f)); Foliage(t, w, h, reduced); LightShafts(t, w, h, N(3, f));
                Dapples(t, w, h, N(22, f)); FallingLeaves(t, w, h, N(18, f)); RisingMotes(t, w, h, N(10, f));
                break;

            case SceneKind.Library: // shelves, lamplit niches, candle flames, dust in the light
                ShelfWall(t, w, h, LibrarySpines); GlowWindows(t, w, h, N(5, f));
                Candles(t, w, h, reduced ? 1 : 2); LightShafts(t, w, h, N(2, f)); RisingMotes(t, w, h, N(24, f));
                break;

            case SceneKind.ArcaneStudy: // purple shelves, glowing niches, floating books, motes
                ShelfWall(t, w, h, ArcaneSpines); GlowWindows(t, w, h, N(5, f));
                FloatingBooks(t, w, h, reduced ? 2 : 3); LightShafts(t, w, h, N(2, f)); Fireflies(t, w, h, N(22, f));
                break;
        }

        // Every theme gets a layer of little specks drifting across — universal "alive" texture.
        DriftSpecks(t, w, h, N(18, f));
    }

    private int N(int full, double f) => Math.Max(1, (int)Math.Round(full * f));

    public void Clear()
    {
        foreach (var (target, prop) in _animated)
            (target as IAnimatable)?.BeginAnimation(prop, null);
        _animated.Clear();
        _canvas.Children.Clear();
    }

    // ---- atmosphere (every theme) ----

    private void Mist(Theme t, double w, double h, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var blob = MixToward(t.BgSurface, t.AccentPrimary, 0.22);
            var r = h * (0.45 + _rng.NextDouble() * 0.45);
            var e = new Ellipse
            {
                Width = r * 2, Height = r * 2, Opacity = 0,
                Fill = new RadialGradientBrush(new GradientStopCollection
                { new(Argb(0x2E, blob), 0), new(Argb(0x14, blob), 0.5), new(Argb(0x00, blob), 1) }),
            };
            Canvas.SetLeft(e, _rng.NextDouble() * w - r);
            Canvas.SetTop(e, _rng.NextDouble() * h - r);
            var drift = new TranslateTransform();
            e.RenderTransform = drift;
            _canvas.Children.Add(e);
            Anim(drift, TranslateTransform.XProperty, (_rng.NextDouble() - 0.5) * w * 0.1, (_rng.NextDouble() - 0.5) * w * 0.2, 24 + _rng.Next(22), true);
            Anim(drift, TranslateTransform.YProperty, 0, (_rng.NextDouble() - 0.5) * h * 0.12, 30 + _rng.Next(20), true);
            Anim(e, UIElement.OpacityProperty, 0.10, 0.26, 7 + _rng.Next(7), true);
        }
    }

    // Volumetric god-rays: soft angled gradient beams that always drift + breathe.
    private void LightShafts(Theme t, double w, double h, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var col = t.AccentSecondary;
            var sw = w * (0.06 + _rng.NextDouble() * 0.08);
            var beam = new Rectangle
            {
                Width = sw, Height = h * 1.9, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0),
                Fill = new LinearGradientBrush(new GradientStopCollection
                { new(Argb(0x00, col), 0), new(Argb(0x1C, col), 0.45), new(Argb(0x0A, col), 0.75), new(Argb(0x00, col), 1) },
                    new Point(0, 0), new Point(1, 0)),
            };
            var group = new TransformGroup();
            group.Children.Add(new RotateTransform(12 + _rng.Next(16)));
            var slide = new TranslateTransform();
            group.Children.Add(slide);
            beam.RenderTransform = group;
            Canvas.SetLeft(beam, w * (0.12 + 0.78 * i / Math.Max(1, count - 1)) - sw / 2);
            Canvas.SetTop(beam, -h * 0.35);
            _canvas.Children.Add(beam);
            Anim(slide, TranslateTransform.XProperty, -w * 0.07, w * 0.07, 22 + _rng.Next(18), true);
            Anim(beam, UIElement.OpacityProperty, 0.12, 0.42, 8 + _rng.Next(6), true);
        }
    }

    // Particles that rise + fade (cyberpunk motes / library dust).
    private void RisingMotes(Theme t, double w, double h, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var size = 1.6 + _rng.NextDouble() * 2.4;
            var e = Dot(Spark(t), size, 6);
            Canvas.SetLeft(e, _rng.NextDouble() * w);
            Canvas.SetTop(e, h);
            var up = new TranslateTransform();
            e.RenderTransform = up;
            _canvas.Children.Add(e);
            var dur = TimeSpan.FromSeconds(12 + _rng.Next(12));
            var begin = TimeSpan.FromSeconds(_rng.NextDouble() * 10);
            Forever(up, TranslateTransform.YProperty, new DoubleAnimation(0, -(h * (0.55 + _rng.NextDouble() * 0.4)), dur) { BeginTime = begin });
            Anim(up, TranslateTransform.XProperty, 0, (_rng.NextDouble() - 0.5) * 50, 4 + _rng.Next(4), true);
            FadeLoop(e, dur, begin, 0.7);
        }
    }

    // Little specks drifting ACROSS the screen (sideways) + gentle vertical sway + twinkle. Added to
    // every theme so there's always fine floating texture moving across the view.
    private void DriftSpecks(Theme t, double w, double h, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var e = Dot(Spark(t), 1.2 + _rng.NextDouble() * 2.0, 5);
            Canvas.SetLeft(e, _rng.NextDouble() * w);
            Canvas.SetTop(e, _rng.NextDouble() * h);
            var move = new TranslateTransform();
            e.RenderTransform = move;
            _canvas.Children.Add(e);
            var dir = _rng.Next(2) == 0 ? 1 : -1;
            Anim(move, TranslateTransform.XProperty, 0, dir * w * (0.25 + _rng.NextDouble() * 0.3), 18 + _rng.Next(18), true);
            Anim(move, TranslateTransform.YProperty, 0, (_rng.NextDouble() - 0.5) * h * 0.15, 9 + _rng.Next(8), true);
            Anim(e, UIElement.OpacityProperty, 0.06, 0.4 + _rng.NextDouble() * 0.3, 2 + _rng.NextDouble() * 3, true);
        }
    }

    // Fireflies: twinkle in place + gentle wander (forest/arcane).
    private void Fireflies(Theme t, double w, double h, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var size = 2.2 + _rng.NextDouble() * 3.2;
            var e = Dot(Spark(t), size, 11);
            var x = _rng.NextDouble() * w;
            var y = _rng.NextDouble() * h;
            Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
            var wander = new TranslateTransform();
            e.RenderTransform = wander;
            _canvas.Children.Add(e);
            Anim(wander, TranslateTransform.XProperty, -25, 25, 5 + _rng.Next(6), true);
            Anim(wander, TranslateTransform.YProperty, -20, 20, 6 + _rng.Next(6), true);
            Anim(e, UIElement.OpacityProperty, 0.05, 0.85, 1.6 + _rng.NextDouble() * 2.5, true); // twinkle
        }
    }

    // Leaves drifting down: fall + rotate + sway, looping forever. Coloured from the theme so an
    // autumn/ember theme drops glowing orange/red leaves and a green theme drops green ones.
    private void FallingLeaves(Theme t, double w, double h, int count)
    {
        var palette = new[] { t.AccentPrimary, t.AccentSecondary, t.Warning, t.Glow };
        for (var i = 0; i < count; i++)
        {
            var c = palette[_rng.Next(palette.Length)];
            var leaf = new Ellipse { Width = 7 + _rng.NextDouble() * 5, Height = 4 + _rng.NextDouble() * 3, Fill = new SolidColorBrush(Argb(0xCC, c)), Opacity = 0 };
            var startX = _rng.NextDouble() * w;
            Canvas.SetLeft(leaf, startX);
            Canvas.SetTop(leaf, -20);
            var move = new TransformGroup();
            var fall = new TranslateTransform();
            var spin = new RotateTransform();
            move.Children.Add(fall); move.Children.Add(spin);
            leaf.RenderTransform = move;
            leaf.RenderTransformOrigin = new Point(0.5, 0.5);
            _canvas.Children.Add(leaf);
            var dur = TimeSpan.FromSeconds(10 + _rng.Next(11));
            var begin = TimeSpan.FromSeconds(_rng.NextDouble() * 12);
            Forever(fall, TranslateTransform.YProperty, new DoubleAnimation(0, h + 40, dur) { BeginTime = begin });
            Anim(fall, TranslateTransform.XProperty, -w * 0.04, w * 0.06, 3 + _rng.Next(4), true);
            Forever(spin, RotateTransform.AngleProperty, new DoubleAnimation(0, _rng.Next(2) == 0 ? 360 : -360, TimeSpan.FromSeconds(4 + _rng.Next(5))) { BeginTime = begin });
            FadeLoop(leaf, dur, begin, 0.85);
        }
    }

    // ---- THEME-3 Treeline: pine silhouettes in depth bands ----
    private void Pines(Theme t, double w, double h, bool reduced)
    {
        var bands = reduced ? 2 : 3;
        for (var band = 0; band < bands; band++)
        {
            var depth = bands == 1 ? 1.0 : band / (double)(bands - 1);
            var col = MixToward(t.BgBase, Colors.Black, 0.15 + depth * 0.55);
            var alpha = (byte)(0x2E + depth * 0x5A);
            var count = (reduced ? 5 : 8) - band;
            var baseH = h * (0.30 + depth * 0.42);
            for (var i = 0; i < count + 2; i++)
            {
                var treeW = w * (0.03 + depth * 0.035) * (0.8 + _rng.NextDouble() * 0.5);
                var treeH = baseH * (0.8 + _rng.NextDouble() * 0.45);
                var cx = _rng.NextDouble() * (w + treeW) - treeW / 2;
                _canvas.Children.Add(Pine(cx, h, treeW, treeH, Argb(alpha, col)));
            }
        }
    }

    private static Polygon Pine(double cx, double baseY, double tw, double th, Color fill) => new()
    {
        Fill = new SolidColorBrush(fill),
        Points = new PointCollection { new(cx, baseY - th), new(cx - tw / 2, baseY), new(cx + tw / 2, baseY) },
    };

    // ---- THEME-4 Canopy: overhead foliage framing + branches ----
    private void Foliage(Theme t, double w, double h, bool reduced)
    {
        var foliage = MixToward(t.BgBase, Colors.Black, 0.45);
        void Blob(double cx, double cy, double rw, double rh, byte a)
        {
            var e = new Ellipse
            {
                Width = rw, Height = rh, Fill = new RadialGradientBrush(new GradientStopCollection
                { new(Argb(a, foliage), 0), new(Argb((byte)(a * 0.7), foliage), 0.6), new(Argb(0x00, foliage), 1) }),
            };
            _canvas.Children.Add(Place(e, cx - rw / 2, cy - rh / 2));
        }
        Blob(w * 0.08, h * -0.02, w * 0.6, h * 0.7, 0x88);
        Blob(w * 0.94, h * 0.02, w * 0.6, h * 0.7, 0x88);
        Blob(w * 0.5, h * -0.12, w * 0.7, h * 0.5, 0x66);
        var branch = new SolidColorBrush(Argb(0x55, MixToward(t.BgBase, Colors.Black, 0.6)));
        AddBranch(branch, new Point(0, h * 0.05), new Point(w * 0.28, h * 0.02), new Point(w * 0.42, h * 0.22), 3.5);
        AddBranch(branch, new Point(w, h * 0.08), new Point(w * 0.72, h * 0.03), new Point(w * 0.58, h * 0.24), 3.5);
        if (!reduced) AddBranch(branch, new Point(w * 0.5, 0), new Point(w * 0.55, h * 0.12), new Point(w * 0.66, h * 0.18), 2.5);
    }

    private void AddBranch(Brush stroke, Point a, Point b, Point c, double th)
    {
        var fig = new PathFigure { StartPoint = a };
        fig.Segments.Add(new BezierSegment(a, b, c, true));
        var geo = new PathGeometry(); geo.Figures.Add(fig);
        _canvas.Children.Add(new Path { Data = geo, Stroke = stroke, StrokeThickness = th, StrokeEndLineCap = PenLineCap.Round });
    }

    private void Dapples(Theme t, double w, double h, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var e = Dot(Spark(t), 3 + _rng.NextDouble() * 5, 9);
            Canvas.SetLeft(e, _rng.NextDouble() * w);
            Canvas.SetTop(e, _rng.NextDouble() * h * 0.7);
            _canvas.Children.Add(e);
            Anim(e, UIElement.OpacityProperty, 0.08, 0.45 + _rng.NextDouble() * 0.25, 2.5 + _rng.Next(4), true);
        }
    }

    // ---- THEME-5/6 bookshelves ----
    private static readonly Color[] LibrarySpines =
    { C(0x5A, 0x2A, 0x22), C(0x4A, 0x35, 0x1C), C(0x6A, 0x52, 0x1E), C(0x2C, 0x3A, 0x24), C(0x3A, 0x28, 0x40), C(0x55, 0x40, 0x2A), C(0x46, 0x2A, 0x1A) };
    private static readonly Color[] ArcaneSpines =
    { C(0x3A, 0x2A, 0x58), C(0x2A, 0x2E, 0x5E), C(0x52, 0x42, 0x1E), C(0x32, 0x22, 0x4A), C(0x24, 0x34, 0x4E), C(0x46, 0x30, 0x52) };

    private const double ShelfFrac = 0.16;

    private void ShelfWall(Theme t, double w, double h, Color[] spines)
    {
        var shelfW = w * ShelfFrac;
        var back = MixToward(t.BgSurface, Colors.Black, 0.35);
        foreach (var leftX in new[] { 0.0, w - shelfW })
        {
            _canvas.Children.Add(Place(new Rectangle { Width = shelfW, Height = h, Fill = new SolidColorBrush(Argb(0x66, back)) }, leftX, 0));
            var rows = 6;
            var rowH = h / rows;
            for (var r = 0; r < rows; r++)
            {
                var y = r * rowH;
                _canvas.Children.Add(Place(new Rectangle { Width = shelfW, Height = 2, Fill = new SolidColorBrush(Argb(0x55, MixToward(back, Colors.Black, 0.4))) }, leftX, y + rowH - 2));
                var x = leftX + 3;
                while (x < leftX + shelfW - 6)
                {
                    var bw = 6 + _rng.NextDouble() * 12;
                    var bh = rowH * (0.62 + _rng.NextDouble() * 0.3);
                    _canvas.Children.Add(Place(new Rectangle { Width = bw, Height = bh, RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(Argb(0xAA, spines[_rng.Next(spines.Length)])) }, x, y + (rowH - bh) - 2));
                    x += bw + 1.5;
                }
            }
        }
    }

    // Warm/glowing lit niches tucked into the shelves, gently flickering (lamps among the books).
    private void GlowWindows(Theme t, double w, double h, int count)
    {
        var shelfW = w * ShelfFrac;
        for (var i = 0; i < count; i++)
        {
            var leftSide = i % 2 == 0;
            var nicheW = shelfW * (0.4 + _rng.NextDouble() * 0.35);
            var nicheH = h * (0.04 + _rng.NextDouble() * 0.04);
            var x = (leftSide ? 0 : w - shelfW) + (shelfW - nicheW) * _rng.NextDouble();
            var y = h * (0.1 + _rng.NextDouble() * 0.78);
            var glow = new Rectangle
            {
                Width = nicheW, Height = nicheH, RadiusX = 3, RadiusY = 3, Opacity = 0,
                Fill = new RadialGradientBrush(new GradientStopCollection
                { new(Argb(0xAA, t.AccentSecondary), 0), new(Argb(0x30, t.AccentSecondary), 0.7), new(Argb(0x00, t.AccentSecondary), 1) }),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = t.AccentSecondary, BlurRadius = 22, ShadowDepth = 0, Opacity = 0.85 },
            };
            _canvas.Children.Add(Place(glow, x, y));
            Anim(glow, UIElement.OpacityProperty, 0.45, 0.85, 0.7 + _rng.NextDouble() * 1.8, true); // flicker
        }
    }

    // ---- THEME-5 candles ----
    private void Candles(Theme t, double w, double h, int count)
    {
        var spots = new[] { (w * 0.135, h * 0.66), (w * 0.865, h * 0.42) };
        for (var i = 0; i < count && i < spots.Length; i++)
        {
            var (cx, cy) = spots[i];
            var halo = new Ellipse
            {
                Width = 130, Height = 130, Opacity = 0.5,
                Fill = new RadialGradientBrush(new GradientStopCollection { new(Argb(0x55, t.AccentSecondary), 0), new(Argb(0x00, t.AccentSecondary), 1) }),
            };
            _canvas.Children.Add(Place(halo, cx - 65, cy - 65));
            Anim(halo, UIElement.OpacityProperty, 0.35, 0.62, 0.5 + _rng.NextDouble(), true);
            var flame = new Ellipse
            {
                Width = 10, Height = 18, RenderTransformOrigin = new Point(0.5, 1.0),
                Fill = new RadialGradientBrush(new GradientStopCollection { new(Argb(0xEE, C(0xFF, 0xE6, 0xA0)), 0), new(Argb(0xCC, t.AccentSecondary), 0.5), new(Argb(0x40, t.Warning), 1) }),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = t.AccentSecondary, BlurRadius = 16, ShadowDepth = 0, Opacity = 0.9 },
            };
            var flick = new ScaleTransform(1, 1);
            flame.RenderTransform = flick;
            _canvas.Children.Add(Place(flame, cx - 5, cy - 18));
            Anim(flick, ScaleTransform.ScaleYProperty, 0.82, 1.18, 0.16 + _rng.NextDouble() * 0.16, true);
            Anim(flame, UIElement.OpacityProperty, 0.78, 1.0, 0.1 + _rng.NextDouble() * 0.12, true);
        }
    }

    // ---- THEME-6 floating open books ----
    private void FloatingBooks(Theme t, double w, double h, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var bx = w * (0.32 + _rng.NextDouble() * 0.36);
            var by = h * (0.25 + _rng.NextDouble() * 0.45);
            var book = OpenBook(t);
            var move = new TransformGroup();
            var bob = new TranslateTransform();
            var tilt = new RotateTransform(_rng.Next(-8, 8)) { CenterX = 26, CenterY = 9 };
            move.Children.Add(bob); move.Children.Add(tilt);
            book.RenderTransform = move;
            _canvas.Children.Add(Place(book, bx, by));
            Anim(bob, TranslateTransform.YProperty, -8, 8, 5 + _rng.Next(4), true);
            Anim(bob, TranslateTransform.XProperty, -10, 10, 9 + _rng.Next(6), true);
            Anim(tilt, RotateTransform.AngleProperty, -6, 6, 7 + _rng.Next(4), true);
            Anim(book, UIElement.OpacityProperty, 0.45, 0.8, 4 + _rng.Next(3), true);
        }
    }

    private Canvas OpenBook(Theme t)
    {
        var c = new Canvas { Width = 52, Height = 22, Opacity = 0 };
        var page = Argb(0xCC, MixToward(t.TextBright, Colors.Black, 0.25));
        var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = t.AccentPrimary, BlurRadius = 16, ShadowDepth = 0, Opacity = 0.7 };
        c.Children.Add(new Polygon { Fill = new SolidColorBrush(page), Effect = glow, Points = new PointCollection { new(0, 6), new(26, 0), new(26, 14), new(0, 18) } });
        c.Children.Add(new Polygon { Fill = new SolidColorBrush(page), Points = new PointCollection { new(26, 0), new(52, 6), new(52, 18), new(26, 14) } });
        return c;
    }

    // ---- helpers ----

    // Per-particle colour: mostly the theme glow, with some secondary + warning mixed in, so an ember
    // theme shows orange AND red specks among the glow (and other themes get tasteful variation).
    private Color Spark(Theme t) => _rng.Next(5) switch
    {
        0 => t.AccentSecondary,
        1 => t.Warning,
        _ => t.Glow,
    };

    private Ellipse Dot(Color c, double size, double blur) => new()
    {
        Width = size, Height = size, Fill = new SolidColorBrush(c), Opacity = 0,
        Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = c, BlurRadius = blur, ShadowDepth = 0, Opacity = 0.9 },
    };

    private void FadeLoop(UIElement e, TimeSpan dur, TimeSpan begin, double peak)
    {
        var fade = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin, Duration = dur };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(peak, KeyTime.FromPercent(0.2)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(peak * 0.85, KeyTime.FromPercent(0.75)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1)));
        Timeline.SetDesiredFrameRate(fade, 30);
        e.BeginAnimation(UIElement.OpacityProperty, fade);
        _animated.Add((e, UIElement.OpacityProperty));
    }

    private void Forever(IAnimatable target, DependencyProperty prop, DoubleAnimation a)
    {
        a.RepeatBehavior = RepeatBehavior.Forever;
        Timeline.SetDesiredFrameRate(a, 30);
        target.BeginAnimation(prop, a);
        _animated.Add(((DependencyObject)target, prop));
    }

    private void Anim(IAnimatable target, DependencyProperty prop, double from, double to, double seconds, bool autoReverse)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        { AutoReverse = autoReverse, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        Timeline.SetDesiredFrameRate(a, 30);
        target.BeginAnimation(prop, a);
        _animated.Add(((DependencyObject)target, prop));
    }

    private static T Place<T>(T e, double x, double y) where T : UIElement { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); return e; }
    private static Color Argb(byte a, Color c) => Color.FromArgb(a, c.R, c.G, c.B);
    private static Color C(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    private static Color MixToward(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
