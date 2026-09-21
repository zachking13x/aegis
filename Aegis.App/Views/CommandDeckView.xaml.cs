using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Aegis.App;
using Aegis.Core;
using Aegis.Core.Memory;

namespace Aegis.App.Views;

/// <summary>
/// The Command Deck — AEGIS's home surface, styled after the orbital command-deck concept: a top command
/// bar, a left rail, five live system gauges, a central animated orb + recent chat + mic ring, a right
/// column (agenda / task focus / environment), and a bottom day-rhythm rail. It owns a fixed green palette
/// (independent of the theme system) so it always reads like the concept. All panels are wired to REAL data
/// — hardware from CockpitMetrics, agenda/rhythm from the schedule, chat from the conversation archive, the
/// mic ring from the voice state machine. Calendar-sourced meetings are future account work; the agenda is
/// the local schedule for now.
/// </summary>
public partial class CommandDeckView : UserControl
{
    // ---- fixed Command Deck palette ----
    private static readonly Brush Green = Frozen("#43E07A");
    private static readonly Brush GreenDim = Frozen("#2C7A4C");
    private static readonly Brush Amber = Frozen("#E8A54B");
    private static readonly Brush Text = Frozen("#DCF1E1");
    private static readonly Brush Dim = Frozen("#6E8B77");
    private static readonly Brush CardBg = Frozen("#0A100D");
    private static readonly Brush CardBorder = Frozen("#15281C");
    private static readonly Color GlowC = (Color)ColorConverter.ConvertFromString("#43E07A");

    private static SolidColorBrush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

    // ---- bound services + callbacks ----
    private CockpitMetrics? _metrics;
    private ConversationController? _controller;
    private MemoryStore? _memory;
    private ConversationStore? _conversation;
    private Settings? _settings;
    private Func<string, Task>? _submit;
    private Action? _min, _max, _close, _drag, _home;

    // ---- live gauge refs (0=CPU 1=GPU 2=MEM 3=DISK 4=NET) ----
    private readonly TextBlock[] _pct = new TextBlock[5];
    private readonly TextBlock[] _sub = new TextBlock[5];
    private readonly Path[] _arc = new Path[5];
    private readonly Polyline[] _spark = new Polyline[5];
    private readonly double[][] _hist = { new double[40], new double[40], new double[40], new double[40], new double[40] };
    private readonly int[] _histN = new int[5];

    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    public CommandDeckView()
    {
        InitializeComponent();
        BuildNav();
        BuildGauges();
        BuildMicRing();
        BuildPhaseLabels();
        Loaded += (_, _) => { InitOrbAsync(); RefreshAll(); };
        // Free the WebView2 renderer's RAM when the deck isn't on screen (Zach's PC is memory-tight);
        // resume it when the deck comes back.
        IsVisibleChanged += async (_, _) =>
        {
            if (_orbWebReady && OrbWeb.CoreWebView2 is { } core)
                try { if (IsVisible) core.Resume(); else await core.TrySuspendAsync(); } catch { }
        };
    }

    private bool _orbWebReady;

    // The orb is a real glowing WebGL/canvas render (additive bloom — WPF can't do that). If WebView2 or its
    // runtime isn't available, fall back to the WPF-drawn orb so the deck still works.
    private async void InitOrbAsync()
    {
        try
        {
            OrbWeb.DefaultBackgroundColor = System.Drawing.Color.Transparent;
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                userDataFolder: System.IO.Path.Combine(Aegis.Core.AegisPaths.DataDir, "webview2"));
            await OrbWeb.EnsureCoreWebView2Async(env);
            var s = OrbWeb.CoreWebView2.Settings;
            s.AreDefaultContextMenusEnabled = false; s.IsStatusBarEnabled = false;
            s.AreDevToolsEnabled = false; s.IsZoomControlEnabled = false;
            OrbWeb.NavigateToString(OrbHtml);
            OrbWeb.Visibility = Visibility.Visible;
            _orbWebReady = true;
        }
        catch
        {
            // fallback: the original WPF vector orb
            OrbWeb.Visibility = Visibility.Collapsed;
            OrbCanvas.Visibility = Visibility.Visible;
            BuildOrb();
            StartOrb();
        }
    }

    /// <summary>Hide the orb when a sub-view is up. The WebView2 orb is an airspace (separate-HWND) surface
    /// that renders ABOVE the WPF dimming scrim, so it must be collapsed explicitly, not just covered.
    /// Collapsing it also suspends the renderer (via IsVisibleChanged), saving RAM while off the home view.</summary>
    public void SetOrbVisible(bool on)
    {
        OrbWeb.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        OrbCanvas.Visibility = on && !_orbWebReady ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Bind(CockpitMetrics metrics, ConversationController controller, MemoryStore memory,
        ConversationStore conversation, Settings settings, Func<string, Task> submitCommand,
        Action onHome, Action onChat, Action onCalendar, Action onFiles, Action onKnowledge, Action onVoice, Action onSettings,
        Action minimize, Action maximizeToggle, Action close, Action drag)
    {
        _metrics = metrics; _controller = controller; _memory = memory;
        _conversation = conversation; _settings = settings; _submit = submitCommand;
        _min = minimize; _max = maximizeToggle; _close = close; _drag = drag; _home = onHome;
        _navActions["home"] = onHome; _navActions["chat"] = onChat; _navActions["calendar"] = onCalendar;
        _navActions["files"] = onFiles; _navActions["knowledge"] = onKnowledge;
        _navActions["voice"] = onVoice; _navActions["settings"] = onSettings;

        metrics.Updated += s => Dispatcher.Invoke(() => OnUpdated(s));
        if (metrics.Last is { } last) OnUpdated(last);

        controller.StateChanged += st => Dispatcher.Invoke(() => OnVoice(st));
        controller.MicLevel += a => Dispatcher.Invoke(() => OnLevel(a));
        controller.TtsAmplitude += a => Dispatcher.Invoke(() => OnLevel(a));

        // The agenda / task-focus / environment / rhythm panels aren't event-driven (weather arrives a few
        // seconds after launch, the clock advances) — refresh them on a gentle timer. Gauges stay 1 Hz via
        // the metrics event above.
        _refreshTimer.Tick += (_, _) => RefreshAll();
        _refreshTimer.Start();
        RefreshAll();
    }

    /// <summary>Re-render the data-driven panels (agenda, rhythm, chat) — cheap; called on show + on a timer.</summary>
    public void RefreshAll() { RefreshChat(); RefreshRight(); RefreshRhythm(); }

    // ================= nav rail =================
    private readonly Dictionary<string, Action> _navActions = new();

    private static readonly Brush NavActiveBg = Frozen("#1743E07A");
    private static readonly FontFamily Mdl2 = new("Segoe MDL2 Assets");

    private void BuildNav()
    {
        (string key, string glyph, string label)[] items =
        {
            ("home", "", "Home"), ("chat", "", "Chat"), ("calendar", "", "Calendar"),
            ("files", "", "Files"), ("knowledge", "", "Knowledge"), ("voice", "", "Voice"), ("settings", "", "Settings"),
        };
        foreach (var (key, glyph, label) in items)
        {
            var active = key == "home";
            var g = new TextBlock { Text = glyph, FontFamily = Mdl2, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, Foreground = active ? Green : Dim };
            var l = new TextBlock { Text = label, FontSize = 9.5, Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Foreground = active ? Green : Dim };
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(g); stack.Children.Add(l);
            var cell = new Border { Background = active ? NavActiveBg : Brushes.Transparent, CornerRadius = new CornerRadius(12), Padding = new Thickness(0, 10, 0, 9), Width = 66, Child = stack, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
            var btn = new Button { Content = cell, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Template = FlatButton(), Margin = new Thickness(0, 0, 0, 10) };
            var thisKey = key;
            btn.Click += (_, _) => { SetActiveNav(thisKey); if (_navActions.TryGetValue(thisKey, out var a)) a?.Invoke(); };
            _navGlyphs[key] = (g, l, cell);
            NavRail.Children.Add(btn);
        }
    }

    private readonly Dictionary<string, (TextBlock glyph, TextBlock label, Border cell)> _navGlyphs = new();
    public void SetActiveNav(string key)
    {
        foreach (var (k, tb) in _navGlyphs)
        {
            var on = k == key;
            tb.glyph.Foreground = on ? Green : Dim;
            tb.label.Foreground = on ? Green : Dim;
            tb.cell.Background = on ? NavActiveBg : Brushes.Transparent;
            if (on && tb.cell.RenderTransform is ScaleTransform st)
            {
                var pop = new DoubleAnimation(0.88, 1.0, TimeSpan.FromMilliseconds(240))
                { EasingFunction = new BackEase { Amplitude = 0.7, EasingMode = EasingMode.EaseOut } };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
        }
    }

    private static ControlTemplate FlatButton()
    {
        var t = new ControlTemplate(typeof(Button));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        t.VisualTree = cp;
        return t;
    }

    // ================= system gauges =================
    private void BuildGauges()
    {
        (string label, string icon)[] cards =
        {
            ("CPU", "▤"), ("GPU", "◪"), ("MEMORY", "▥"), ("DISK", "▧"), ("NETWORK", "⇅"),
        };
        for (var i = 0; i < cards.Length; i++)
            StatColumn.Children.Add(BuildGauge(i, cards[i].label, cards[i].icon));
    }

    private Border BuildGauge(int i, string label, string icon)
    {
        const double D = 54; // ring diameter
        var ringBg = new Ellipse { Width = D, Height = D, Stroke = new SolidColorBrush(Color.FromArgb(0x30, GlowC.R, GlowC.G, GlowC.B)), StrokeThickness = 4 };
        var arc = new Path { Stroke = Green, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        _arc[i] = arc;
        var ringPct = new TextBlock { Text = "", Foreground = Text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _ringSmall[i] = ringPct;
        var ring = new Grid { Width = D, Height = D, VerticalAlignment = VerticalAlignment.Center };
        ring.Children.Add(ringBg); ring.Children.Add(arc); ring.Children.Add(ringPct);

        var big = new TextBlock { Text = "—", Foreground = Text, FontSize = 24, FontWeight = FontWeights.Bold };
        _pct[i] = big;
        _sub[i] = new TextBlock { Text = "", Foreground = Dim, FontSize = 11, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        mid.Children.Add(new TextBlock { Text = label, Foreground = Dim, FontSize = 10.5, FontWeight = FontWeights.SemiBold });
        mid.Children.Add(big);
        mid.Children.Add(_sub[i]);

        var fill = new Polygon { Fill = new SolidColorBrush(Color.FromArgb(0x22, GlowC.R, GlowC.G, GlowC.B)) };
        _sparkFill[i] = fill;
        var spark = new Polyline { Stroke = Green, StrokeThickness = 1.5, Opacity = 0.9, StrokeLineJoin = PenLineJoin.Round };
        _spark[i] = spark;
        var sparkGrid = new Grid { Width = 90, Height = 40, VerticalAlignment = VerticalAlignment.Center };
        sparkGrid.Children.Add(fill); sparkGrid.Children.Add(spark);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(ring, 0); Grid.SetColumn(mid, 1); Grid.SetColumn(sparkGrid, 2);
        row.Children.Add(ring); row.Children.Add(mid); row.Children.Add(sparkGrid);

        return new Border
        {
            Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(15, 10, 15, 10), Margin = new Thickness(0, 0, 0, 10), Child = row,
        };
    }

    private readonly TextBlock[] _ringSmall = new TextBlock[5];
    private readonly Polygon[] _sparkFill = new Polygon[5];

    private void OnUpdated(CockpitSnapshot s)
    {
        // CPU
        SetGauge(0, s.CpuLoad, Pct(s.CpuLoad), s.CpuTempC is { } ct ? $"{ct:0}°C" : "temp n/a");
        // GPU
        var gsub = new List<string>();
        if (s.GpuTempC is { } gt) gsub.Add($"{gt:0}°C");
        if (s.VramUsedGb is { } vu) gsub.Add($"{vu:0.0} GB");
        SetGauge(1, s.GpuLoad, Pct(s.GpuLoad), string.Join(" • ", gsub));
        // MEMORY (derive total from used/load)
        double? memTotal = s.RamUsedGb is { } u && s.RamLoad is { } l && l > 1 ? u / (l / 100.0) : null;
        SetGauge(2, s.RamLoad, Pct(s.RamLoad), s.RamUsedGb is { } ru ? $"{ru:0.0} / {(memTotal ?? 0):0} GB" : "");
        // DISK (used% = 100 - free%)
        var used = 100 - s.DiskFreePct;
        SetGauge(3, used, $"{used:0}%", $"{s.DiskLabel} • {s.DiskFreePct:0}% free");
        // NETWORK (scale ring by relative throughput; label KB/s)
        var netFrac = Math.Min(100, s.DownKbps / 10.0);
        SetGauge(4, netFrac, $"{Rate(s.DownKbps)}", $"{Rate(s.UpKbps)} ↑ • {Rate(s.DownKbps)} ↓");
        _pct[4].FontSize = 15; // network value is longer text

        Push(4, s.DownKbps);
    }

    // Gauge-ring tween: the arc SWEEPS smoothly to each new reading instead of snapping, so the gauges feel
    // alive. Eased on a 30fps timer that stops itself once every ring has settled (no idle cost).
    private readonly double[] _arcCur = new double[5];
    private readonly double[] _arcTarget = new double[5];
    private readonly bool[] _arcAmber = new bool[5];
    private DispatcherTimer? _arcTween;

    private void SetGauge(int i, double? loadPct, string bigText, string sub)
    {
        var frac = Math.Clamp((loadPct ?? 0) / 100.0, 0, 1);
        _arcTarget[i] = frac;
        _arcAmber[i] = frac > 0.85;
        if (IsVisible)
        {
            (_arcTween ??= NewArcTween()).Start();
        }
        else
        {
            _arcCur[i] = frac; // off-screen: snap, don't animate
            _arc[i].Data = Arc(27, 27, 23, frac);
            _arc[i].Stroke = _arcAmber[i] ? Amber : Green;
        }
        _ringSmall[i].Text = loadPct is { } v && i != 4 ? $"{v:0}%" : (i == 4 ? "⇅" : "");
        _pct[i].Text = bigText;
        _sub[i].Text = sub;
        if (i != 4) Push(i, loadPct ?? 0);
    }

    private DispatcherTimer NewArcTween()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        t.Tick += (_, _) =>
        {
            var settled = true;
            for (var i = 0; i < 5; i++)
            {
                var d = _arcTarget[i] - _arcCur[i];
                if (Math.Abs(d) < 0.004) _arcCur[i] = _arcTarget[i];
                else { _arcCur[i] += d * 0.18; settled = false; }
                _arc[i].Data = Arc(27, 27, 23, _arcCur[i]);
                _arc[i].Stroke = _arcAmber[i] ? Amber : Green;
            }
            if (settled) ((DispatcherTimer)_arcTween!).Stop();
        };
        return t;
    }

    private void Push(int i, double v)
    {
        var h = _hist[i];
        Array.Copy(h, 1, h, 0, h.Length - 1);
        h[^1] = v;
        _histN[i] = Math.Min(_histN[i] + 1, h.Length);
        DrawSpark(i);
    }

    private void DrawSpark(int i)
    {
        var h = _hist[i]; var n = _histN[i];
        if (n < 2) { _spark[i].Points = new PointCollection(); if (_sparkFill[i] != null) _sparkFill[i].Points = new PointCollection(); return; }
        double w = 90, ht = 40, peak = 1;
        for (var k = h.Length - n; k < h.Length; k++) peak = Math.Max(peak, h[k]);
        var pts = new PointCollection();
        for (var k = 0; k < n; k++)
        {
            var val = h[h.Length - n + k];
            var x = w * k / (n - 1);
            var y = ht - ht * Math.Min(1, val / peak) * 0.82 - 3;
            pts.Add(new Point(x, y));
        }
        _spark[i].Points = pts;
        var area = new PointCollection(pts) { };
        area.Insert(0, new Point(pts[0].X, ht));
        area.Add(new Point(pts[^1].X, ht));
        _sparkFill[i].Points = area;
    }

    // ================= center orb =================
    private readonly RotateTransform _orbSpin = new(), _orbSpin2 = new(), _orbSpin3 = new();
    private readonly ScaleTransform _corePulse = new(1, 1);

    private void BuildOrb()
    {
        // built lazily on size; placeholder handled in StartOrb via SizeChanged
        OrbCanvas.SizeChanged += (_, _) => LayoutOrb();
    }

    private void LayoutOrb()
    {
        OrbCanvas.Children.Clear();
        double w = OrbCanvas.ActualWidth, h = OrbCanvas.ActualHeight;
        if (w < 40 || h < 40) return;
        double cx = w / 2, cy = h / 2;
        // Base scale on the SHORTER dimension but keep the sphere modest so the big rings + mesh read like
        // the concept (small bright core, mesh visible, large orbital rings around it).
        double R = Math.Min(w, h) * 0.36;
        double Rs = R * 0.56;                 // sphere radius (kept small on purpose)
        double ringX = Math.Min(w * 0.42, R * 2.3); // rings reach out toward the panel edges
        Color Ac(byte a) => Color.FromArgb(a, GlowC.R, GlowC.G, GlowC.B);

        // ---- faint targeting reticle behind everything (crosshair + dashed ring + ticks) ----
        void Reticle()
        {
            OrbCanvas.Children.Add(new Line { X1 = cx, Y1 = 0, X2 = cx, Y2 = h, Stroke = new SolidColorBrush(Ac(0x12)), StrokeThickness = 1 });
            OrbCanvas.Children.Add(new Line { X1 = 0, Y1 = cy, X2 = w, Y2 = cy, Stroke = new SolidColorBrush(Ac(0x12)), StrokeThickness = 1 });
            var dash = Circle(cx, cy, Rs * 1.35, Ac(0x1E), 1);
            dash.StrokeDashArray = new DoubleCollection { 2, 5 };
            OrbCanvas.Children.Add(dash);
            OrbCanvas.Children.Add(Circle(cx, cy, Rs * 1.9, Ac(0x12), 1));
        }
        Reticle();

        // soft glow (subtle — must not wash out the mesh)
        var glow = new Ellipse
        {
            Width = Rs * 3.4, Height = Rs * 3.4,
            Fill = new RadialGradientBrush(new GradientStopCollection { new(Ac(0x3E), 0), new(Ac(0x12), 0.45), new(Ac(0x00), 1) }),
        };
        Canvas.SetLeft(glow, cx - Rs * 1.7); Canvas.SetTop(glow, cy - Rs * 1.7);
        OrbCanvas.Children.Add(glow);

        // ---- geodesic sphere: Fibonacci points, tilted, meshed by nearest neighbours, depth-shaded ----
        BuildGeodesicSphere(cx, cy, Rs, Ac);

        // ---- small, bright, defined core (lets the mesh show around it) ----
        var core = new Ellipse
        {
            Width = Rs * 0.62, Height = Rs * 0.62,
            Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xFF, 0xF2, 0xFF, 0xF8), 0),
                new(Color.FromArgb(0xE6, 0xB6, 0xFB, 0xD2), 0.35),
                new(Color.FromArgb(0x66, GlowC.R, GlowC.G, GlowC.B), 0.75), new(Ac(0x00), 1),
            }),
            Effect = new DropShadowEffect { Color = GlowC, BlurRadius = 26, ShadowDepth = 0, Opacity = 0.9 },
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _corePulse,
        };
        Canvas.SetLeft(core, cx - Rs * 0.31); Canvas.SetTop(core, cy - Rs * 0.31);
        OrbCanvas.Children.Add(core);

        // ---- large tilted crossing orbital rings (atom-like); two counter-rotating groups, nodes ride ----
        var amberC = (Color)ColorConverter.ConvertFromString("#E8A54B");
        foreach (var spin in new[] { _orbSpin, _orbSpin2 }) { spin.CenterX = cx; spin.CenterY = cy; }

        var g1 = new Canvas { RenderTransform = _orbSpin };
        AddTiltedOrbit(g1, cx, cy, ringX, ringX * 0.34, 14, 0x9C, new[] { (0.4, GlowC), (3.7, amberC) });
        AddTiltedOrbit(g1, cx, cy, ringX, ringX * 0.34, 76, 0x70, new[] { (1.5, GlowC) });
        AddTiltedOrbit(g1, cx, cy, ringX, ringX * 0.34, 138, 0x64, new[] { (2.5, amberC) });
        OrbCanvas.Children.Add(g1);

        var g2 = new Canvas { RenderTransform = _orbSpin2 };
        AddTiltedOrbit(g2, cx, cy, ringX * 0.92, ringX * 0.5, 44, 0x64, new[] { (5.4, GlowC) });
        AddTiltedOrbit(g2, cx, cy, ringX * 0.92, ringX * 0.5, 108, 0x50, System.Array.Empty<(double, Color)>());
        OrbCanvas.Children.Add(g2);
    }

    // Evenly-distributed sphere points (Fibonacci spiral), tilted for a 3D read, meshed to nearest
    // neighbours; lines + dots fade with depth so the near hemisphere is brighter than the far one.
    private void BuildGeodesicSphere(double cx, double cy, double Rs, Func<byte, Color> Ac)
    {
        const int N = 150;
        var ga = Math.PI * (3 - Math.Sqrt(5)); // golden angle
        var tilt = 20 * Math.PI / 180;
        var p = new (double x, double y, double z)[N];
        for (var i = 0; i < N; i++)
        {
            var y = 1 - i / (N - 1.0) * 2;
            var r = Math.Sqrt(Math.Max(0, 1 - y * y));
            var th = i * ga;
            double x = Math.Cos(th) * r, z = Math.Sin(th) * r;
            // tilt around X so we look slightly down onto it
            var y2 = y * Math.Cos(tilt) - z * Math.Sin(tilt);
            var z2 = y * Math.Sin(tilt) + z * Math.Cos(tilt);
            p[i] = (x, y2, z2);
        }
        Point Sc(int i) => new(cx + p[i].x * Rs, cy + p[i].y * Rs);
        byte Depth(double z, byte lo, byte hi) => (byte)(lo + (hi - lo) * ((z + 1) / 2));

        // mesh: connect each point to its 3 nearest neighbours (deduped)
        var drawn = new HashSet<(int, int)>();
        for (var i = 0; i < N; i++)
        {
            var near = Enumerable.Range(0, N).Where(j => j != i)
                .OrderBy(j => { double dx = p[i].x - p[j].x, dy = p[i].y - p[j].y, dz = p[i].z - p[j].z; return dx * dx + dy * dy + dz * dz; })
                .Take(3);
            foreach (var j in near)
            {
                var key = i < j ? (i, j) : (j, i);
                if (!drawn.Add(key)) continue;
                var midZ = (p[i].z + p[j].z) / 2;
                var a = Sc(i); var b = Sc(j);
                OrbCanvas.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = new SolidColorBrush(Ac(Depth(midZ, 0x0C, 0x4E))), StrokeThickness = 0.7 });
            }
        }
        // nodes on top, near hemisphere brighter/larger, drawn back-to-front
        foreach (var i in Enumerable.Range(0, N).OrderBy(i => p[i].z))
        {
            var s = Sc(i);
            var size = 1.2 + (p[i].z + 1) / 2 * 1.5;
            var d = new Ellipse { Width = size, Height = size, Fill = new SolidColorBrush(Ac(Depth(p[i].z, 0x24, 0xC8))) };
            Canvas.SetLeft(d, s.X - size / 2); Canvas.SetTop(d, s.Y - size / 2);
            OrbCanvas.Children.Add(d);
        }
    }

    // One tilted orbital ellipse (+ optional glowing nodes) added to a rotating group. The ellipse is
    // rotated about the orb centre by tiltDeg; node params t are radians on the ellipse, tilt baked in.
    private void AddTiltedOrbit(Canvas group, double cx, double cy, double rx, double ry, double tiltDeg, byte alpha, (double t, Color col)[] nodes)
    {
        var e = new Ellipse
        {
            Width = rx * 2, Height = ry * 2,
            Stroke = new SolidColorBrush(Color.FromArgb(alpha, GlowC.R, GlowC.G, GlowC.B)), StrokeThickness = 1.3,
            RenderTransform = new RotateTransform(tiltDeg, rx, ry),
        };
        Canvas.SetLeft(e, cx - rx); Canvas.SetTop(e, cy - ry);
        group.Children.Add(e);

        var tr = tiltDeg * Math.PI / 180;
        foreach (var (t, col) in nodes)
        {
            double ex = rx * Math.Cos(t), ey = ry * Math.Sin(t);
            double sx = cx + ex * Math.Cos(tr) - ey * Math.Sin(tr);
            double sy = cy + ex * Math.Sin(tr) + ey * Math.Cos(tr);
            var node = new Ellipse { Width = 11, Height = 11, Fill = new SolidColorBrush(col), Effect = new DropShadowEffect { Color = col, BlurRadius = 14, ShadowDepth = 0, Opacity = 1 } };
            Canvas.SetLeft(node, sx - 5.5); Canvas.SetTop(node, sy - 5.5);
            group.Children.Add(node);
        }
    }

    private static Ellipse Circle(double cx, double cy, double r, Color c, double th)
    {
        var e = new Ellipse { Width = r * 2, Height = r * 2, Stroke = new SolidColorBrush(c), StrokeThickness = th };
        Canvas.SetLeft(e, cx - r); Canvas.SetTop(e, cy - r);
        return e;
    }

    private void StartOrb()
    {
        LayoutOrb();
        void Spin(RotateTransform t, double from, double to, double secs)
        {
            var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(secs)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(a, 30);
            t.BeginAnimation(RotateTransform.AngleProperty, a);
        }
        Spin(_orbSpin, 0, 360, 30);
        Spin(_orbSpin2, 360, 0, 44);
        Spin(_orbSpin3, 0, 360, 66);

        // gentle core "breathing"
        var pulse = new DoubleAnimation(1.0, 1.09, TimeSpan.FromSeconds(2.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        Timeline.SetDesiredFrameRate(pulse, 30);
        _corePulse.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        _corePulse.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    private void BuildPhaseLabels()
    {
        foreach (var (t, on) in new[] { ("ANALYZE", false), ("REASON", false), ("PLAN", false), ("EXECUTE", true) })
            LeftPhases.Children.Add(PhaseRow(t, on));
        foreach (var t in new[] { "CONTEXT AWARE", "MULTI-THREAD", "SELF IMPROVING" })
            RightCaps.Children.Add(PhaseRow(t, false, right: true));
    }

    private static StackPanel PhaseRow(string text, bool on, bool right = false)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 5), FlowDirection = right ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        sp.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = on ? Amber : GreenDim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        sp.Children.Add(new TextBlock { Text = text, Foreground = on ? Text : Dim, FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight });
        return sp;
    }

    // ================= mic ring =================
    private Path _micArc = null!;
    private void BuildMicRing()
    {
        MicCanvas.SizeChanged += (_, _) => LayoutMic();
    }
    private void LayoutMic()
    {
        MicCanvas.Children.Clear();
        double w = MicCanvas.ActualWidth, h = MicCanvas.ActualHeight;
        if (w < 20 || h < 20) return;
        double cx = w / 2, cy = h / 2, r = Math.Min(w, h) * 0.32;
        MicCanvas.Children.Add(Circle(cx, cy, r, Color.FromArgb(0x33, GlowC.R, GlowC.G, GlowC.B), 2));
        _micArc = new Path { Stroke = Green, StrokeThickness = 2.5, StrokeStartLineCap = PenLineCap.Round, Effect = new DropShadowEffect { Color = GlowC, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.7 } };
        _micArc.Data = ArcAt(cx, cy, r, 0.7);
        MicCanvas.Children.Add(_micArc);
    }
    private void OnVoice(AssistantState st)
    {
        MicState.Text = st switch
        {
            AssistantState.Listening => "LISTENING",
            AssistantState.Transcribing or AssistantState.Thinking => "THINKING",
            AssistantState.Speaking => "SPEAKING",
            _ => "IDLE",
        };
        PushOrbEnergy(st);
        if (st != AssistantState.Idle) RefreshChat();
    }

    // Drive the orb's liveliness from AEGIS's state: calm at rest, energized while it listens/thinks/speaks.
    private void PushOrbEnergy(AssistantState st)
    {
        if (!_orbWebReady || OrbWeb.CoreWebView2 is null) return;
        var e = st switch
        {
            AssistantState.Listening => 0.55,
            AssistantState.Transcribing or AssistantState.Thinking => 0.9,
            AssistantState.Speaking => 0.65,
            _ => 0.0,
        };
        try { _ = OrbWeb.CoreWebView2.ExecuteScriptAsync($"window.setEnergy&&window.setEnergy({e.ToString(System.Globalization.CultureInfo.InvariantCulture)})"); }
        catch { /* orb not ready / navigating — ignore */ }
    }
    private void OnLevel(float a)
    {
        if (_micArc?.Effect is DropShadowEffect d) { d.BlurRadius = 8 + a * 26; d.Opacity = Math.Min(1, 0.5 + a * 0.6); }
    }

    // ================= chat =================
    private void RefreshChat()
    {
        if (_conversation is null) return;
        ChatLog.Children.Clear();
        foreach (var e in _conversation.LoadRecent(6))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(new TextBlock { Text = e.Role == "user" ? "USER" : "AEGIS", Foreground = e.Role == "user" ? Dim : Green, FontSize = 10.5, FontWeight = FontWeights.Bold, Width = 52 });
            row.Children.Add(new TextBlock { Text = e.Text, Foreground = Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 });
            ChatLog.Children.Add(row);
        }
        ChatScroll.ScrollToEnd();
    }

    // ================= right column =================
    private void RefreshRight()
    {
        RightColumn.Children.Clear();
        RightColumn.Children.Add(AgendaCard());
        RightColumn.Children.Add(TaskFocusCard());
        RightColumn.Children.Add(EnvironmentCard());
    }

    private Border AgendaCard()
    {
        var body = new StackPanel();
        body.Children.Add(CardHeader("", $"AGENDA · {DateTime.Now:ddd MMM d}".ToUpperInvariant()));
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var events = _memory?.GetScheduleEvents(today) ?? [];
        var nowMin = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
        if (events.Count == 0)
            body.Children.Add(new TextBlock { Text = "Nothing scheduled today.", Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) });
        foreach (var e in events.Take(6))
        {
            var upcoming = e.Minutes >= nowMin;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
            row.Children.Add(new TextBlock { Text = e.Time.Length > 0 ? e.Time.Split('–')[0] : "—", Foreground = upcoming ? Green : Dim, FontSize = 12, Width = 66 });
            row.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = upcoming ? Green : GreenDim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            row.Children.Add(new TextBlock { Text = e.Description, Foreground = upcoming ? Text : Dim, FontSize = 12.5 });
            body.Children.Add(row);
        }
        // next event countdown
        var next = events.FirstOrDefault(e => e.Minutes >= nowMin && e.Minutes < 24 * 60);
        if (next is not null)
        {
            body.Children.Add(new Border { Height = 1, Background = CardBorder, Margin = new Thickness(0, 12, 0, 10) });
            var delta = next.Minutes - nowMin;
            var cd = new Grid();
            cd.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cd.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = "NEXT EVENT", Foreground = Dim, FontSize = 9.5, FontWeight = FontWeights.SemiBold });
            left.Children.Add(new TextBlock { Text = $"{delta / 60}h {delta % 60}m", Foreground = Text, FontSize = 22, FontWeight = FontWeights.Bold });
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock { Text = next.Description, Foreground = Text, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Right });
            right.Children.Add(new TextBlock { Text = next.Time, Foreground = Dim, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right });
            Grid.SetColumn(left, 0); Grid.SetColumn(right, 1);
            cd.Children.Add(left); cd.Children.Add(right);
            body.Children.Add(cd);
        }
        return Card(body);
    }

    private Border TaskFocusCard()
    {
        var body = new StackPanel();
        body.Children.Add(CardHeader("", "TASK FOCUS"));
        // Focus = the next upcoming event; progress = how far through today's schedule window we are.
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var events = _memory?.GetScheduleEvents(today) ?? [];
        var nowMin = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
        var next = events.FirstOrDefault(e => e.Minutes >= nowMin);
        if (next is null)
        {
            body.Children.Add(new TextBlock { Text = "No active focus. Ask AEGIS to plan one.", Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) });
            return Card(body);
        }
        body.Children.Add(new TextBlock { Text = next.Description, Foreground = Text, FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 8) });
        var done = events.Count(e => e.Minutes < nowMin);
        var frac = events.Count > 0 ? done / (double)events.Count : 0;
        body.Children.Add(ProgressBar(frac));
        body.Children.Add(new TextBlock { Text = $"{done} of {events.Count} on today's plan done", Foreground = Dim, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
        return Card(body);
    }

    private Border EnvironmentCard()
    {
        var body = new StackPanel();
        body.Children.Add(CardHeader("", "ENVIRONMENT"));
        var s = _metrics?.Last;
        var f = s?.WeatherTempC is { } c ? Math.Round(c * 9 / 5 + 32) : (double?)null;
        var top = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var wx = new StackPanel();
        wx.Children.Add(new TextBlock { Text = f is { } v ? $"{v:0}°F" : "—°F", Foreground = Text, FontSize = 26, FontWeight = FontWeights.Bold });
        wx.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(s?.WeatherDesc) ? "—" : s!.WeatherDesc.Split(',')[0], Foreground = Dim, FontSize = 11.5 });
        Grid.SetColumn(wx, 0);

        // right side: humidity / wind / UV (real when weather has loaded them)
        var stats = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stats.Children.Add(EnvRow("Humidity", s?.WeatherHumidity is { } h ? $"{h:0}%" : "—"));
        stats.Children.Add(EnvRow("Wind", s?.WeatherWindKph is { } wk ? $"{wk * 0.621:0} mph" : "—"));
        stats.Children.Add(EnvRow("UV", s?.WeatherUv is { } uv ? $"{uv:0} ({UvBand(uv)})" : "—"));
        Grid.SetColumn(stats, 1);

        top.Children.Add(wx); top.Children.Add(stats);
        body.Children.Add(top);
        body.Children.Add(new Border { Height = 1, Background = CardBorder, Margin = new Thickness(0, 10, 0, 8) });
        body.Children.Add(new TextBlock { Text = $"♪ {(string.IsNullOrWhiteSpace(s?.NowPlaying) ? "nothing playing" : s!.NowPlaying)}", Foreground = Dim, FontSize = 11.5 });
        return Card(body);
    }

    private Grid EnvRow(string label, string value)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = new TextBlock { Text = label, Foreground = Dim, FontSize = 11 };
        var v = new TextBlock { Text = value, Foreground = Text, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(l, 0); Grid.SetColumn(v, 1);
        g.Children.Add(l); g.Children.Add(v);
        return g;
    }

    private static string UvBand(double uv) => uv < 3 ? "Low" : uv < 6 ? "Moderate" : uv < 8 ? "High" : "Very High";

    private Border ProgressBar(double frac)
    {
        var fill = new Border { Background = Green, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Border { Height = 6, Background = CardBorder, CornerRadius = new CornerRadius(3), Child = fill };
        track.Loaded += (_, _) => fill.Width = Math.Max(0, Math.Min(1, frac)) * track.ActualWidth;
        track.SizeChanged += (_, _) => fill.Width = Math.Max(0, Math.Min(1, frac)) * track.ActualWidth;
        return track;
    }

    private static Grid CardHeader(string glyph, string title)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Mdl2, Foreground = Green, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) });
        sp.Children.Add(new TextBlock { Text = title, Foreground = Green, FontSize = 12.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        var chev = new TextBlock { Text = "›", Foreground = Dim, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sp, 0); Grid.SetColumn(chev, 1);
        g.Children.Add(sp); g.Children.Add(chev);
        return g;
    }

    private Border Card(UIElement child) => new()
    {
        Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
        Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 0, 0, 14), Child = child,
    };

    // ================= day-rhythm rail =================
    private void RefreshRhythm()
    {
        RhythmRail.Children.Clear();
        RhythmRail.ColumnDefinitions.Clear();
        var now = DateTime.Now;
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var events = _memory?.GetScheduleEvents(today) ?? [];
        var nowMin = now.Hour * 60 + now.Minute;
        var nextEv = events.FirstOrDefault(e => e.Minutes >= nowMin);
        var focusEv = events.FirstOrDefault(e => e.Description.Contains("focus", StringComparison.OrdinalIgnoreCase)) ?? events.FirstOrDefault();

        var morning = _settings?.MorningBriefTime ?? "07:00";
        var evening = _settings?.EveningRecapTime ?? "20:00";

        var nodes = new List<(string title, string time, string sub, int min, string icon)>
        {
            ("Morning Brief", To12(morning), "News • Calendar • Priorities", Mins(morning), ""),
            focusEv is not null ? ("Focus Block", focusEv.Time, "Deep Work • " + focusEv.Description, focusEv.Minutes, "")
                                 : ("Focus Block", "—", "Deep Work", 9 * 60, ""),
            nextEv is not null ? ("Next Event", nextEv.Time, nextEv.Description, nextEv.Minutes, "")
                               : ("Next Event", "—", "nothing upcoming", 24 * 60, ""),
            ("Evening Recap", To12(evening), "Reflection • Notes • Tomorrow", Mins(evening), ""),
        };

        var doneCount = nodes.Count(n => n.min < nowMin);
        var amber = (Color)ColorConverter.ConvertFromString("#E8A54B");

        for (var i = 0; i < nodes.Count; i++) RhythmRail.ColumnDefinitions.Add(new ColumnDefinition());

        // connector line behind the node markers: dim across, green up to the current point
        var track = new Border { Height = 2, Background = new SolidColorBrush(Color.FromArgb(0x40, GlowC.R, GlowC.G, GlowC.B)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(30, 8, 30, 0) };
        Grid.SetColumnSpan(track, nodes.Count);
        RhythmRail.Children.Add(track);
        if (doneCount > 0)
        {
            var lit = new Border { Height = 2, Background = Green, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(30, 8, 0, 0) };
            Grid.SetColumnSpan(lit, Math.Min(nodes.Count, doneCount + 1));
            lit.Loaded += (_, _) => lit.Width = Math.Max(0, RhythmRail.ActualWidth * (doneCount + 0.5) / nodes.Count - 30);
            RhythmRail.Children.Add(lit);
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            var (title, time, sub, min, icon) = nodes[i];
            var state = min < nowMin ? 0 : (min <= nowMin + 90 ? 1 : 2); // done / current / upcoming
            var col = state == 0 ? Green : state == 1 ? Amber : Dim;

            var cell = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };

            // node marker (sits on the connector line)
            var marker = new Grid { Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(22, 0, 0, 12) };
            marker.Children.Add(new Ellipse { Width = 16, Height = 16, Stroke = col, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0x05, 0x09, 0x0B)) });
            if (state == 0) marker.Children.Add(new TextBlock { Text = "", FontFamily = Mdl2, FontSize = 9, Foreground = Green, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            else if (state == 1) marker.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Amber, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Effect = new DropShadowEffect { Color = amber, BlurRadius = 10, ShadowDepth = 0 } });
            cell.Children.Add(marker);

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock { Text = icon, FontFamily = Mdl2, FontSize = 14, Foreground = col, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            titleRow.Children.Add(new TextBlock { Text = title, Foreground = Text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            cell.Children.Add(titleRow);
            cell.Children.Add(new TextBlock { Text = time, Foreground = col, FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0) });
            cell.Children.Add(new TextBlock { Text = sub, Foreground = Dim, FontSize = 10.5, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(cell, i);
            RhythmRail.Children.Add(cell);
        }
    }

    private static int Mins(string hhmm) => TimeSpan.TryParse(hhmm, out var t) ? (int)t.TotalMinutes : 0;
    private static string To12(string hhmm) => TimeSpan.TryParse(hhmm, out var t) ? new DateTime(1, 1, 1, t.Hours, t.Minutes, 0).ToString("h:mm tt") : hhmm;

    // ================= geometry + helpers =================
    private static Geometry Arc(double cx, double cy, double r, double frac) => ArcAt(cx, cy, r, frac);
    private static Geometry ArcAt(double cx, double cy, double r, double frac)
    {
        frac = Math.Clamp(frac, 0, 0.999);
        double start = -Math.PI / 2, end = start + frac * 2 * Math.PI;
        var p0 = new Point(cx + r * Math.Cos(start), cy + r * Math.Sin(start));
        var p1 = new Point(cx + r * Math.Cos(end), cy + r * Math.Sin(end));
        var fig = new PathFigure { StartPoint = p0, IsClosed = false };
        fig.Segments.Add(new ArcSegment(p1, new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true));
        var g = new PathGeometry(); g.Figures.Add(fig); return g;
    }

    private static string Pct(double? p) => p is { } v ? $"{v:0}%" : "—";
    private static string Rate(double kbps) => kbps >= 1024 ? $"{kbps / 1024:0.0} MB/s" : $"{kbps:0.0} KB/s";

    // ================= command bar + window =================
    private async void OnCommandKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = CommandInput.Text.Trim();
        if (text.Length == 0 || _submit is null) return;
        CommandInput.Text = "";
        try { await _submit(text); } catch { }
        RefreshChat();
    }

    private void OnCommandTextChanged(object sender, TextChangedEventArgs e) =>
        CmdPlaceholder.Visibility = string.IsNullOrEmpty(CommandInput.Text) ? Visibility.Visible : Visibility.Collapsed;

    // Self-contained (offline) glowing orb: a 3D geodesic sphere + tilted crossing orbital rings + pulsing
    // core, drawn on an HTML canvas with ADDITIVE compositing + multi-pass blur bloom — the luminous look
    // WPF vector shapes can't produce. Transparent background so it blends into the deck.
    private const string OrbHtml = """
<!doctype html><html><head><meta charset="utf-8"><style>
html,body{margin:0;height:100%;background:transparent;overflow:hidden}
canvas{display:block;width:100%;height:100%}
</style></head><body><canvas id="c"></canvas><script>
const cv=document.getElementById('c'), ctx=cv.getContext('2d');
const os=document.createElement('canvas'), oc=os.getContext('2d');
const G=[67,224,122], A=[232,165,75];
let W=0,H=0,DPR=Math.min(2,window.devicePixelRatio||1);
function resize(){ W=cv.clientWidth; H=cv.clientHeight; for(const q of [cv,os]){q.width=W*DPR|0; q.height=H*DPR|0;} ctx.setTransform(DPR,0,0,DPR,0,0); oc.setTransform(DPR,0,0,DPR,0,0);}
window.addEventListener('resize',resize);
// ---- fibonacci sphere points + nearest-neighbour edges (built once) ----
const N=190, GA=Math.PI*(3-Math.sqrt(5)), pts=[];
for(let i=0;i<N;i++){const y=1-i/(N-1)*2, r=Math.sqrt(Math.max(0,1-y*y)), th=i*GA; pts.push([Math.cos(th)*r,y,Math.sin(th)*r]);}
const edges=[]; const seen=new Set();
for(let i=0;i<N;i++){const d=[];for(let j=0;j<N;j++){if(i==j)continue;const dx=pts[i][0]-pts[j][0],dy=pts[i][1]-pts[j][1],dz=pts[i][2]-pts[j][2];d.push([dx*dx+dy*dy+dz*dz,j]);}d.sort((a,b)=>a[0]-b[0]);for(let k=0;k<3;k++){const j=d[k][1],key=i<j?i*1000+j:j*1000+i;if(!seen.has(key)){seen.add(key);edges.push([i,j]);}}}
// ---- rings (euler-oriented circles) ----
const rings=[
 {R:2.35,e:[1.2,0.2,0.0],c:G,sp:0.0055,node:G},
 {R:2.35,e:[0.5,1.15,0.35],c:G,sp:-0.0040,node:A},
 {R:2.10,e:[1.5,0.8,1.0],c:G,sp:0.0050,node:G},
 {R:2.05,e:[0.3,0.6,1.45],c:A,sp:-0.0070,node:A},
 {R:2.45,e:[1.0,1.45,0.5],c:G,sp:0.0032,node:G},
];
function rotXYZ(p,ax,ay,az){let[x,y,z]=p;let cy=Math.cos(ay),sy=Math.sin(ay);let x1=x*cy-z*sy,z1=x*sy+z*cy;let cx=Math.cos(ax),sx=Math.sin(ax);let y1=y*cx-z1*sx,z2=y*sx+z1*cx;let cz=Math.cos(az),sz=Math.sin(az);return[x1*cz-y1*sz,x1*sz+y1*cz,z2];}
function col(c,a){return 'rgba('+c[0]+','+c[1]+','+c[2]+','+a+')';}
let t=0, energy=0, eTarget=0;
// AEGIS's state drives the orb: idle = calm, listening/thinking/speaking = faster + brighter (set from C#).
window.setEnergy=function(v){ eTarget=Math.max(0,Math.min(1,+v||0)); };
function frame(){
 t++; resizeIfNeeded(); energy+=(eTarget-energy)*0.05;
 const cx=W/2, cy=H/2, S=Math.min(W,H)*0.19; // sphere radius in px
 // Slow, calm rotation. When AEGIS is active the liveliness comes from the core PULSING (brightness/size),
 // not a fast spin — so energy barely nudges the rotation. Keeps the look, reads like a gentle wavelength.
 const ay=t*0.0015*(1+energy*0.15), ax=0.42;
 oc.clearRect(0,0,W,H); oc.globalCompositeOperation='lighter';
 // rotate sphere pts
 const P=pts.map(p=>rotXYZ(p,ax,ay,0));
 // mesh edges (depth-shaded, additive)
 oc.lineWidth=0.9;
 for(const [i,j] of edges){const a=P[i],b=P[j];const mz=(a[2]+b[2])/2;const al=0.05+0.22*((mz+1)/2);oc.strokeStyle=col(G,al);oc.beginPath();oc.moveTo(cx+a[0]*S,cy+a[1]*S);oc.lineTo(cx+b[0]*S,cy+b[1]*S);oc.stroke();}
 // sphere points
 for(const a of P){const al=0.10+0.55*((a[2]+1)/2);const r=0.6+1.0*((a[2]+1)/2);oc.fillStyle=col(G,al);oc.beginPath();oc.arc(cx+a[0]*S,cy+a[1]*S,r,0,7);oc.fill();}
 // core (pulsing radial)
 const pr=S*(0.62+(0.05+energy*0.07)*Math.sin(t*0.05)+energy*0.08); // deeper "breathing" when active
 const cg=oc.createRadialGradient(cx,cy,0,cx,cy,pr);
 cg.addColorStop(0,'rgba(235,255,244,0.95)');cg.addColorStop(0.3,col(G,0.55+energy*0.30));cg.addColorStop(0.75,col(G,0.12+energy*0.12));cg.addColorStop(1,col(G,0));
 oc.fillStyle=cg;oc.beginPath();oc.arc(cx,cy,pr,0,7);oc.fill();
 // rings (each a tilted circle; depth-shaded; a glowing node travels)
 const SEG=96;
 for(const rg of rings){const RR=S*rg.R;let prev=null;for(let k=0;k<=SEG;k++){const th=k/SEG*Math.PI*2 + t*rg.sp;const q=rotXYZ([Math.cos(th),Math.sin(th),0],rg.e[0],rg.e[1]+ay*0.3,rg.e[2]);const sx=cx+q[0]*RR, sy=cy+q[1]*RR;if(prev){const al=0.08+0.38*((q[2]+1)/2);oc.strokeStyle=col(rg.c,al);oc.lineWidth=1.1;oc.beginPath();oc.moveTo(prev[0],prev[1]);oc.lineTo(sx,sy);oc.stroke();}prev=[sx,sy,q[2]];}
  // node
  const nth=t*rg.sp*2.0;const nq=rotXYZ([Math.cos(nth),Math.sin(nth),0],rg.e[0],rg.e[1]+ay*0.3,rg.e[2]);const nx=cx+nq[0]*RR,ny=cy+nq[1]*RR;const na=0.5+0.5*((nq[2]+1)/2);oc.fillStyle=col(rg.node,na);oc.beginPath();oc.arc(nx,ny,3.2,0,7);oc.fill();}
 // ---- composite with bloom (crisp + additive blurred passes) ----
 ctx.setTransform(1,0,0,1,0,0); ctx.clearRect(0,0,cv.width,cv.height);
 // faint reticle (crisp, low alpha)
 ctx.save();ctx.setTransform(DPR,0,0,DPR,0,0);ctx.strokeStyle=col(G,0.06);ctx.lineWidth=1;ctx.beginPath();ctx.moveTo(cx,0);ctx.lineTo(cx,H);ctx.moveTo(0,cy);ctx.lineTo(W,cy);ctx.stroke();ctx.setLineDash([2,6]);ctx.strokeStyle=col(G,0.10);ctx.beginPath();ctx.arc(cx,cy,S*1.4,0,7);ctx.stroke();ctx.restore();
 ctx.globalCompositeOperation='source-over'; ctx.drawImage(os,0,0);
 ctx.globalCompositeOperation='lighter';
 ctx.globalAlpha=Math.min(1,0.55+energy*0.30); ctx.filter='blur(4px)'; ctx.drawImage(os,0,0);
 ctx.globalAlpha=Math.min(1,0.45+energy*0.30); ctx.filter='blur(11px)'; ctx.drawImage(os,0,0);
 ctx.globalAlpha=Math.min(1,0.30+energy*0.35); ctx.filter='blur(24px)'; ctx.drawImage(os,0,0);
 ctx.filter='none'; ctx.globalAlpha=1; ctx.globalCompositeOperation='source-over';
 requestAnimationFrame(frame);
}
let lastW=0,lastH=0;
function resizeIfNeeded(){ if(cv.clientWidth!=lastW||cv.clientHeight!=lastH){lastW=cv.clientWidth;lastH=cv.clientHeight;resize();} }
resize(); requestAnimationFrame(frame);
</script></body></html>
""";

    private void OnTopBarDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) _drag?.Invoke(); }
    private void OnMin(object sender, RoutedEventArgs e) => _min?.Invoke();
    private void OnMax(object sender, RoutedEventArgs e) => _max?.Invoke();
    private void OnClose(object sender, RoutedEventArgs e) => _close?.Invoke();
}
