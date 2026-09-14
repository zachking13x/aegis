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
        BuildOrb();
        BuildMicRing();
        BuildPhaseLabels();
        Loaded += (_, _) => { StartOrb(); RefreshAll(); };
    }

    public void Bind(CockpitMetrics metrics, ConversationController controller, MemoryStore memory,
        ConversationStore conversation, Settings settings, Func<string, Task> submitCommand,
        Action onHome, Action onChat, Action onCalendar, Action onFiles, Action onKnowledge, Action onSettings,
        Action minimize, Action maximizeToggle, Action close, Action drag)
    {
        _metrics = metrics; _controller = controller; _memory = memory;
        _conversation = conversation; _settings = settings; _submit = submitCommand;
        _min = minimize; _max = maximizeToggle; _close = close; _drag = drag; _home = onHome;
        _navActions["home"] = onHome; _navActions["chat"] = onChat; _navActions["calendar"] = onCalendar;
        _navActions["files"] = onFiles; _navActions["knowledge"] = onKnowledge; _navActions["settings"] = onSettings;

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

    private void BuildNav()
    {
        (string key, string glyph, string label)[] items =
        {
            ("home", "⌂", "Home"), ("chat", "▤", "Chat"), ("calendar", "▦", "Calendar"),
            ("files", "▢", "Files"), ("knowledge", "◈", "Knowledge"), ("settings", "⚙", "Settings"),
        };
        foreach (var (key, glyph, label) in items)
        {
            var active = key == "home";
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 20), HorizontalAlignment = HorizontalAlignment.Center };
            var g = new TextBlock { Text = glyph, FontSize = 19, HorizontalAlignment = HorizontalAlignment.Center, Foreground = active ? Green : Dim };
            var l = new TextBlock { Text = label, FontSize = 9.5, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Foreground = active ? Green : Dim };
            stack.Children.Add(g); stack.Children.Add(l);
            var btn = new Button { Content = stack, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Template = FlatButton() };
            var thisKey = key;
            btn.Click += (_, _) => { SetActiveNav(thisKey); if (_navActions.TryGetValue(thisKey, out var a)) a?.Invoke(); };
            _navGlyphs[key] = (g, l);
            NavRail.Children.Add(btn);
        }
    }

    private readonly Dictionary<string, (TextBlock glyph, TextBlock label)> _navGlyphs = new();
    public void SetActiveNav(string key)
    {
        foreach (var (k, tb) in _navGlyphs)
        {
            var on = k == key;
            tb.glyph.Foreground = on ? Green : Dim;
            tb.label.Foreground = on ? Green : Dim;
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
        // ring
        var ringBg = new Ellipse { Width = 62, Height = 62, Stroke = CardBorder, StrokeThickness = 5 };
        var arc = new Path { Stroke = Green, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        _arc[i] = arc;
        var pct = new TextBlock { Text = "—", Foreground = Text, FontSize = 12.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _pct[i] = pct;
        var ring = new Grid { Width = 62, Height = 62, VerticalAlignment = VerticalAlignment.Center };
        ring.Children.Add(ringBg); ring.Children.Add(arc); ring.Children.Add(pct);

        // right side: label, big value, sub, sparkline
        var big = new TextBlock { Text = "—", Foreground = Text, FontSize = 26, FontWeight = FontWeights.Bold, Margin = new Thickness(0, -2, 0, 0) };
        _sub[i] = new TextBlock { Text = "", Foreground = Dim, FontSize = 10.5, Margin = new Thickness(0, 1, 0, 0) };
        // reuse _pct as the big value; keep ring center as small % — simpler: ring shows %, big shows %
        _pct[i] = big; // the BIG number is the live percent
        var ringPctSmall = new TextBlock { Text = "", Foreground = Dim, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        ring.Children.RemoveAt(2); ring.Children.Add(ringPctSmall);
        _ringSmall[i] = ringPctSmall;

        var spark = new Polyline { Stroke = Green, StrokeThickness = 1.4, Opacity = 0.85 };
        _spark[i] = spark;
        var sparkBox = new Border { Width = 96, Height = 40, Child = spark, VerticalAlignment = VerticalAlignment.Center };

        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        mid.Children.Add(new TextBlock { Text = label, Foreground = Dim, FontSize = 10.5, FontWeight = FontWeights.SemiBold });
        mid.Children.Add(big);
        mid.Children.Add(_sub[i]);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(ring, 0); Grid.SetColumn(mid, 1); Grid.SetColumn(sparkBox, 2);
        row.Children.Add(ring); row.Children.Add(mid); row.Children.Add(sparkBox);

        return new Border
        {
            Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 12), Child = row,
        };
    }

    private readonly TextBlock[] _ringSmall = new TextBlock[5];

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
        _pct[4].FontSize = 18; // network value is longer text

        Push(4, s.DownKbps);
    }

    private void SetGauge(int i, double? loadPct, string bigText, string sub)
    {
        var frac = Math.Clamp((loadPct ?? 0) / 100.0, 0, 1);
        _arc[i].Data = Arc(31, 31, 27, frac);
        _arc[i].Stroke = frac > 0.85 ? Amber : Green;
        _ringSmall[i].Text = loadPct is { } v && i != 4 ? $"{v:0}%" : "";
        _pct[i].Text = bigText;
        _sub[i].Text = sub;
        if (i != 4) Push(i, loadPct ?? 0);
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
        if (n < 2) { _spark[i].Points = new PointCollection(); return; }
        double w = 96, ht = 40, peak = 1;
        for (var k = h.Length - n; k < h.Length; k++) peak = Math.Max(peak, h[k]);
        var pts = new PointCollection();
        for (var k = 0; k < n; k++)
        {
            var val = h[h.Length - n + k];
            var x = w * k / (n - 1);
            var y = ht - ht * Math.Min(1, val / peak) * 0.9 - 2;
            pts.Add(new Point(x, y));
        }
        _spark[i].Points = pts;
    }

    // ================= center orb =================
    private readonly RotateTransform _orbSpin = new(), _orbSpin2 = new();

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
        double cx = w / 2, cy = h / 2, R = Math.Min(w, h) * 0.30;

        // faint concentric rings
        for (var k = 0; k < 3; k++)
            OrbCanvas.Children.Add(Circle(cx, cy, R * (0.55 + k * 0.28), Color.FromArgb((byte)(0x30 - k * 0x0C), GlowC.R, GlowC.G, GlowC.B), 1));

        // two elliptical orbits (rotating)
        var o1 = OrbitEllipse(cx, cy, R * 1.55, R * 0.7, _orbSpin);
        var o2 = OrbitEllipse(cx, cy, R * 1.2, R * 1.5, _orbSpin2);
        OrbCanvas.Children.Add(o1); OrbCanvas.Children.Add(o2);

        // soft glow behind the sphere (contained, not a big blob)
        var glow = new Ellipse
        {
            Width = R * 2.0, Height = R * 2.0,
            Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0x66, GlowC.R, GlowC.G, GlowC.B), 0),
                new(Color.FromArgb(0x1A, GlowC.R, GlowC.G, GlowC.B), 0.5),
                new(Color.FromArgb(0x00, GlowC.R, GlowC.G, GlowC.B), 1),
            }),
        };
        Canvas.SetLeft(glow, cx - R); Canvas.SetTop(glow, cy - R);
        OrbCanvas.Children.Add(glow);

        // wireframe sphere: outer circle + latitude + longitude ellipses
        double Rs = R * 0.72;
        OrbCanvas.Children.Add(Circle(cx, cy, Rs, Color.FromArgb(0xAA, GlowC.R, GlowC.G, GlowC.B), 1.3));
        for (var k = -2; k <= 2; k++) // latitudes (flattened horizontal ellipses)
        {
            var frac = k / 3.0;
            var half = Rs * Math.Sqrt(Math.Max(0, 1 - frac * frac));
            var yy = cy + frac * Rs;
            var lat = new Ellipse { Width = half * 2, Height = Math.Max(6, Rs * 0.5 * (1 - Math.Abs(frac) * 0.3)), Stroke = new SolidColorBrush(Color.FromArgb(0x4E, GlowC.R, GlowC.G, GlowC.B)), StrokeThickness = 0.8 };
            Canvas.SetLeft(lat, cx - half); Canvas.SetTop(lat, yy - lat.Height / 2);
            OrbCanvas.Children.Add(lat);
        }
        for (var k = -2; k <= 2; k++) // longitudes (vertical ellipses of varying width)
        {
            var frac = k / 3.0;
            var half = Rs * Math.Sqrt(Math.Max(0, 1 - frac * frac));
            var lon = new Ellipse { Width = Math.Max(6, half * 2), Height = Rs * 2, Stroke = new SolidColorBrush(Color.FromArgb(0x3C, GlowC.R, GlowC.G, GlowC.B)), StrokeThickness = 0.8 };
            Canvas.SetLeft(lon, cx - lon.Width / 2); Canvas.SetTop(lon, cy - Rs);
            OrbCanvas.Children.Add(lon);
        }
        // bright core
        var core = new Ellipse
        {
            Width = Rs * 0.5, Height = Rs * 0.5,
            Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xFF, 0xCF, 0xFF, 0xDF), 0),
                new(Color.FromArgb(0xCC, GlowC.R, GlowC.G, GlowC.B), 0.6),
                new(Color.FromArgb(0x00, GlowC.R, GlowC.G, GlowC.B), 1),
            }),
            Effect = new DropShadowEffect { Color = GlowC, BlurRadius = 34, ShadowDepth = 0, Opacity = 0.9 },
        };
        Canvas.SetLeft(core, cx - Rs * 0.25); Canvas.SetTop(core, cy - Rs * 0.25);
        OrbCanvas.Children.Add(core);

        // orbiting nodes
        foreach (var (ang, col) in new[] { (20.0, GlowC), (140.0, GlowC), (250.0, (Color)ColorConverter.ConvertFromString("#E8A54B")), (320.0, GlowC) })
        {
            var a = ang * Math.PI / 180;
            var node = new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(col), Effect = new DropShadowEffect { Color = col, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.9 } };
            Canvas.SetLeft(node, cx + Math.Cos(a) * R * 1.4 - 4.5);
            Canvas.SetTop(node, cy + Math.Sin(a) * R * 0.9 - 4.5);
            OrbCanvas.Children.Add(node);
        }
    }

    private static Ellipse Circle(double cx, double cy, double r, Color c, double th)
    {
        var e = new Ellipse { Width = r * 2, Height = r * 2, Stroke = new SolidColorBrush(c), StrokeThickness = th };
        Canvas.SetLeft(e, cx - r); Canvas.SetTop(e, cy - r);
        return e;
    }

    private Ellipse OrbitEllipse(double cx, double cy, double rx, double ry, RotateTransform rot)
    {
        var e = new Ellipse
        {
            Width = rx * 2, Height = ry * 2,
            Stroke = new SolidColorBrush(Color.FromArgb(0x55, GlowC.R, GlowC.G, GlowC.B)), StrokeThickness = 1,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = rot,
        };
        Canvas.SetLeft(e, cx - rx); Canvas.SetTop(e, cy - ry);
        return e;
    }

    private void StartOrb()
    {
        LayoutOrb();
        var a1 = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(38)) { RepeatBehavior = RepeatBehavior.Forever };
        var a2 = new DoubleAnimation(360, 0, TimeSpan.FromSeconds(52)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a1, 30); Timeline.SetDesiredFrameRate(a2, 30);
        _orbSpin.BeginAnimation(RotateTransform.AngleProperty, a1);
        _orbSpin2.BeginAnimation(RotateTransform.AngleProperty, a2);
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
        if (st != AssistantState.Idle) RefreshChat();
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
        body.Children.Add(CardHeader("▦", $"AGENDA · {DateTime.Now:ddd MMM d}".ToUpperInvariant()));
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
        body.Children.Add(CardHeader("◎", "TASK FOCUS"));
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
        body.Children.Add(CardHeader("❋", "ENVIRONMENT"));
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

    private static StackPanel CardHeader(string glyph, string title)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, Foreground = Green, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        sp.Children.Add(new TextBlock { Text = title, Foreground = Green, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private Border Card(UIElement child) => new()
    {
        Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
        Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 0, 0, 12), Child = child,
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

        var nodes = new List<(string title, string time, string sub, int min)>
        {
            ("Morning Brief", To12(morning), "News • Calendar • Priorities", Mins(morning)),
            focusEv is not null ? ("Focus Block", focusEv.Time, "Deep Work • " + focusEv.Description, focusEv.Minutes)
                                 : ("Focus Block", "—", "Deep Work", 9 * 60),
            nextEv is not null ? ("Next Event", nextEv.Time, nextEv.Description, nextEv.Minutes)
                               : ("Next Event", "—", "nothing upcoming", 24 * 60),
            ("Evening Recap", To12(evening), "Reflection • Notes • Tomorrow", Mins(evening)),
        };

        for (var i = 0; i < nodes.Count; i++) RhythmRail.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < nodes.Count; i++)
        {
            var (title, time, sub, min) = nodes[i];
            var state = min < nowMin ? 0 : (min <= nowMin + 90 ? 1 : 2); // done / current / upcoming
            var col = state == 0 ? Green : state == 1 ? Amber : Dim;

            var cell = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };
            var node = new StackPanel { Orientation = Orientation.Horizontal };
            node.Children.Add(new Ellipse { Width = 14, Height = 14, Stroke = col, StrokeThickness = 2, Fill = state == 1 ? Amber : Brushes.Transparent, Margin = new Thickness(0, 0, 0, 8), Effect = state == 1 ? new DropShadowEffect { Color = (Color)ColorConverter.ConvertFromString("#E8A54B"), BlurRadius = 10, ShadowDepth = 0 } : null });
            cell.Children.Add(node);
            cell.Children.Add(new TextBlock { Text = title, Foreground = Text, FontSize = 13, FontWeight = FontWeights.Bold });
            cell.Children.Add(new TextBlock { Text = time, Foreground = col, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) });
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

    private void OnTopBarDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) _drag?.Invoke(); }
    private void OnMin(object sender, RoutedEventArgs e) => _min?.Invoke();
    private void OnMax(object sender, RoutedEventArgs e) => _max?.Invoke();
    private void OnClose(object sender, RoutedEventArgs e) => _close?.Invoke();
}
