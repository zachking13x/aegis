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
/// The Command Deck — Marvin's home surface, styled after the orbital command-deck concept: a top command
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
    private static readonly Brush Green = Frozen("#45D483");
    private static readonly Brush GreenBright = Frozen("#6FE39A");
    private static readonly Brush GreenDim = Frozen("#2A6B45");
    private static readonly Brush Amber = Frozen("#F0A042");
    private static readonly Brush Text = Frozen("#E4EEE7");
    private static readonly Brush TextSoft = Frozen("#C4D3C9");
    private static readonly Brush Dim = Frozen("#93A89A");
    private static readonly Brush Faint = Frozen("#6E8577");
    private static readonly Brush CardBg = Frozen("#09100C");
    private static readonly Brush CardBorder = Frozen("#16281D");
    private static readonly Brush WarnBg = Frozen("#0E0F0A");
    private static readonly Brush WarnBorder = Frozen("#3A2A12");
    private static readonly Color GlowC = (Color)ColorConverter.ConvertFromString("#45D483");
    private static readonly Color AmberC = (Color)ColorConverter.ConvertFromString("#F0A042");

    // Type: Bahnschrift (technical, for spaced-caps labels) over Sitka (refined serif, for readings + prose).
    // Both ship with Windows, so the deck needs no bundled fonts.
    private static readonly FontFamily LabelFont = new("Bahnschrift");
    private static readonly FontFamily SerifFont = new("Sitka Text");

    private static SolidColorBrush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

    // WPF TextBlock has no letter-spacing, so spaced caps are faked with thin spaces between letters.
    private static string Track(string s) => string.Join('\u2009', s.ToCharArray());

    private static TextBlock Label(string text, Brush fg, double size = 11) =>
        new() { Text = Track(text), Foreground = fg, FontFamily = LabelFont, FontSize = size };

    // ---- bound services + callbacks ----
    private CockpitMetrics? _metrics;
    private ConversationController? _controller;
    private MemoryStore? _memory;
    private ConversationStore? _conversation;
    private Settings? _settings;
    private Func<string, Task>? _submit;
    private Action? _min, _max, _close, _drag, _home;

    // ---- live gauge refs (0=CPU 1=GPU 2=MEM 3=DISK system drive 4=DISK second drive 5=NET) ----
    // Named slots: the network card is special-cased (no % ring, no amber, own sparkline), so its index must
    // never be a bare literal again — inserting the second disk card would silently re-wire it.
    private const int DiskSlot = 3, Disk2Slot = 4, NetSlot = 5, Slots = 6;
    private readonly TextBlock[] _pct = new TextBlock[Slots];
    private readonly TextBlock[] _sub = new TextBlock[Slots];
    private readonly Path[] _arc = new Path[Slots];
    private readonly Polyline[] _spark = new Polyline[Slots];
    private readonly double[][] _hist = Enumerable.Range(0, Slots).Select(_ => new double[40]).ToArray();
    private readonly int[] _histN = new int[Slots];

    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    public CommandDeckView()
    {
        InitializeComponent();
        BuildNav();
        BuildGauges();
        BuildMicRing();
        foreach (var tb in new[] { TitleText, SubtitleText, OrbTitle, OrbSubtitle, RhythmTitle, MicState, ChatCardTitle }) tb.Text = Track(tb.Text);
        WireChatCard();
        Pulse(OnlineDot, 2.4);
        Loaded += (_, _) => { InitOrbAsync(); RefreshAll(); HookHostWindow(); };
        // Stop the heavy orb renderer whenever the deck isn't actually on screen (Zach's PC is CPU/RAM-tight).
        IsVisibleChanged += (_, _) => UpdateOrb();
    }

    private bool _orbWebReady;
    private Window? _hostWindow;

    // Watch the hosting window's minimize/restore too: WPF keeps IsVisible==true when a window is MINIMIZED, so
    // IsVisibleChanged alone misses it and the orb would keep rendering flat-out behind a minimized deck.
    private void HookHostWindow()
    {
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow is not null) _hostWindow.StateChanged += (_, _) => UpdateOrb();
    }

    // The orb runs ONLY when the deck is truly on screen: visible (not hidden to tray) AND not minimized.
    private bool OrbShown => IsVisible && (_hostWindow?.WindowState ?? WindowState.Normal) != WindowState.Minimized;
    private bool _subviewWantsOrb = true;              // a sub-view (chat/settings/…) hides the orb on the home deck
    private bool OrbLive => OrbShown && _subviewWantsOrb;

    // Single owner of the orb's power. COLLAPSING the WebView2 is what actually stops its heavy render (an airspace
    // surface keeps rendering while merely minimized/suspended); so collapse + suspend when it shouldn't run, and
    // show + resume + re-sync when it should. Scripting a stopped orb would restart it, so OrbScript gates the same.
    private void UpdateOrb()
    {
        var live = OrbLive;
        OrbWeb.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        OrbCanvas.Visibility = live && !_orbWebReady ? Visibility.Visible : Visibility.Collapsed;
        if (_orbWebReady && OrbWeb.CoreWebView2 is { } core)
            try { if (live) { core.Resume(); PushOrbEnergy(_voiceState); } else _ = core.TrySuspendAsync(); } catch { }
    }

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
            OrbWeb.NavigateToString(LoadOrbHtml());
            _orbWebReady = true;
            UpdateOrb();   // reconcile to the deck's current on-screen state instead of force-showing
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
        _subviewWantsOrb = on;
        UpdateOrb();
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
        // The answer starting to stream while still "thinking" is the PLAN step of the orb's phase strip.
        controller.AssistantDelta += _ => Dispatcher.BeginInvoke(() => { if (_voiceState == AssistantState.Thinking) SetOrbPhase("plan"); });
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

    /// <summary>Hook a nav item's action without widening Bind (used by the Wall picker).</summary>
    public void AddNavAction(string key, Action action) => _navActions[key] = action;

    private static readonly Brush NavActiveBg = Frozen("#0D1D14");
    private static readonly Brush NavActiveBorder = Frozen("#1F4630");
    private static readonly FontFamily Mdl2 = new("Segoe MDL2 Assets");

    private void BuildNav()
    {
        (string key, string glyph, string label)[] items =
        {
            ("home", "", "Home"), ("chat", "", "Chat"), ("calendar", "", "Calendar"),
            ("files", "", "Files"), ("knowledge", "", "Knowledge"), ("voice", "", "Voice"), ("wall", "", "Wall"), ("settings", "", "Settings"),
        };
        foreach (var (key, glyph, label) in items)
        {
            var active = key == "home";
            var g = new TextBlock { Text = glyph, FontFamily = Mdl2, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, Foreground = active ? GreenBright : Dim };
            var l = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Foreground = active ? GreenBright : Dim };
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(g); stack.Children.Add(l);
            var cell = new Border { Background = active ? NavActiveBg : Brushes.Transparent, BorderBrush = active ? NavActiveBorder : Brushes.Transparent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(0, 11, 0, 10), Width = 76, Child = stack, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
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
            tb.glyph.Foreground = on ? GreenBright : Dim;
            tb.label.Foreground = on ? GreenBright : Dim;
            tb.cell.Background = on ? NavActiveBg : Brushes.Transparent;
            tb.cell.BorderBrush = on ? NavActiveBorder : Brushes.Transparent;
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
            ("CPU", "▤"), ("GPU", "◪"), ("MEMORY", "▥"), ("DISK", "▧"), ("DISK", "▧"), ("NETWORK", "⇅"),
        };
        for (var i = 0; i < cards.Length; i++)
            StatColumn.Children.Add(BuildGauge(i, cards[i].label, cards[i].icon));
    }

    private Border BuildGauge(int i, string label, string icon)
    {
        const double D = 54; // ring diameter
        var ringBg = new Ellipse { Width = D, Height = D, Stroke = RingTrack, StrokeThickness = 4 };
        var arc = new Path { Stroke = Green, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        _arc[i] = arc;
        var ringPct = new TextBlock { Text = "", Foreground = TextSoft, FontFamily = LabelFont, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _ringSmall[i] = ringPct;
        var ring = new Grid { Width = D, Height = D, VerticalAlignment = VerticalAlignment.Center };
        ring.Children.Add(ringBg); ring.Children.Add(arc); ring.Children.Add(ringPct);

        var big = new TextBlock { Text = "—", Foreground = Text, FontFamily = SerifFont, FontSize = 27, Margin = new Thickness(0, -1, 0, -2) };
        _pct[i] = big;
        _sub[i] = new TextBlock { Text = "", Foreground = Dim, FontFamily = SerifFont, FontSize = 12, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
        _label[i] = Label(label, Dim, 10.5);
        mid.Children.Add(_label[i]);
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

        return _card[i] = new Border
        {
            Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 13, 16, 13), Margin = new Thickness(0, 0, 0, 12), Child = row,
        };
    }

    private static readonly Brush RingTrack = Frozen("#15271C");
    private readonly Border[] _card = new Border[Slots];
    private readonly TextBlock[] _label = new TextBlock[Slots];
    private readonly TextBlock[] _ringSmall = new TextBlock[Slots];
    private readonly Polygon[] _sparkFill = new Polygon[Slots];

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
        // DISK — one card per fixed drive: the system drive here, the first other drive (e.g. D:) in its own card.
        var sysDrive = s.Drives?.FirstOrDefault(d => d.IsSystem);
        var used = 100 - s.DiskFreePct;
        if (sysDrive is not null) _label[DiskSlot].Text = Track($"DISK {sysDrive.Name}");
        SetGauge(DiskSlot, used, $"{used:0}%", sysDrive is { } sd ? DriveSub(sd) : s.DiskLabel);
        var second = s.Drives?.FirstOrDefault(d => !d.IsSystem);
        _card[Disk2Slot].Visibility = second is null ? Visibility.Collapsed : Visibility.Visible; // no 2nd drive → no card
        if (second is not null)
        {
            _label[Disk2Slot].Text = Track($"DISK {second.Name}");
            var used2 = 100 - second.FreePct;
            SetGauge(Disk2Slot, used2, $"{used2:0}%", DriveSub(second));
        }
        // NETWORK (scale ring by relative throughput; label KB/s)
        var netFrac = Math.Min(100, s.DownKbps / 10.0);
        SetGauge(NetSlot, netFrac, $"{Rate(s.DownKbps)}", $"↑ {Rate(s.UpKbps)}");
        _pct[NetSlot].FontSize = 21; // network value is longer text

        Push(NetSlot, s.DownKbps);
    }

    private static string DriveSub(DriveStat d) => $"{d.FreeGb:0} GB free"; // ring shows the %; "of 999" got clipped

    // Gauge-ring tween: the arc SWEEPS smoothly to each new reading instead of snapping, so the gauges feel
    // alive. Eased on a 30fps timer that stops itself once every ring has settled (no idle cost).
    private readonly double[] _arcCur = new double[Slots];
    private readonly double[] _arcTarget = new double[Slots];
    private readonly bool[] _arcAmber = new bool[Slots];
    private DispatcherTimer? _arcTween;

    private void SetGauge(int i, double? loadPct, string bigText, string sub)
    {
        var frac = Math.Clamp((loadPct ?? 0) / 100.0, 0, 1);
        _arcTarget[i] = frac;
        _arcAmber[i] = frac > 0.85;
        // A load past the warning line turns its whole card amber (e.g. a nearly-full disk), not just the ring.
        // Network is excluded: fast throughput isn't a problem.
        var warn = _arcAmber[i] && i != NetSlot;
        _card[i].Background = warn ? WarnBg : CardBg;
        _card[i].BorderBrush = warn ? WarnBorder : CardBorder;
        _label[i].Foreground = warn ? Amber : Dim;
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
        _ringSmall[i].Text = loadPct is { } v && i != NetSlot ? $"{v:0}%" : (i == NetSlot ? "⇅" : "");
        _pct[i].Text = bigText;
        _sub[i].Text = sub;
        if (i != NetSlot) Push(i, loadPct ?? 0);
    }

    private DispatcherTimer NewArcTween()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        t.Tick += (_, _) =>
        {
            var settled = true;
            for (var i = 0; i < Slots; i++)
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

    // ================= mic ring =================
    // Idle ring: a slowly turning tick ring, a 3/4 progress-style arc, and a small dot orbiting — so the button
    // reads as alive even at rest. The arc's glow tracks mic/TTS level (OnLevel).
    private Path _micArc = null!;
    private readonly RotateTransform _micTicks = new(), _micDot = new(), _micArcSpin = new();
    private void BuildMicRing()
    {
        MicCanvas.SizeChanged += (_, _) => LayoutMic();
        Spin(_micTicks, 0, 360, 60);
        Spin(_micDot, 0, 360, 9);
        Spin(_micArcSpin, 0, -360, 24);
    }
    private void LayoutMic()
    {
        MicCanvas.Children.Clear();
        double w = MicCanvas.ActualWidth, h = MicCanvas.ActualHeight;
        if (w < 20 || h < 20) return;
        double cx = w / 2, cy = h / 2, r = Math.Min(w, h) * 0.37;
        foreach (var t in new[] { _micTicks, _micDot, _micArcSpin }) { t.CenterX = cx; t.CenterY = cy; }

        var ticks = Circle(cx, cy, r * 1.2, Color.FromArgb(0xFF, 0x2A, 0x6B, 0x45), 1);
        ticks.StrokeDashArray = new DoubleCollection { 1, 5 };
        ticks.RenderTransform = _micTicks;
        MicCanvas.Children.Add(ticks);
        MicCanvas.Children.Add(Circle(cx, cy, r, Color.FromArgb(0xFF, 0x15, 0x27, 0x1C), 4));
        MicCanvas.Children.Add(Circle(cx, cy, r * 0.83, Color.FromArgb(0xFF, 0x1F, 0x46, 0x30), 1));
        _micArc = new Path
        {
            Stroke = Green, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Effect = new DropShadowEffect { Color = GlowC, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.7 },
            Data = ArcAt(cx, cy, r, 0.75), RenderTransform = _micArcSpin,
        };
        MicCanvas.Children.Add(_micArc);
        var dot = new Ellipse { Width = 7, Height = 7, Fill = Frozen("#B8FFD2"), RenderTransform = _micDot, Effect = new DropShadowEffect { Color = GlowC, BlurRadius = 8, ShadowDepth = 0 } };
        Canvas.SetLeft(dot, cx - 3.5); Canvas.SetTop(dot, cy - r * 1.2 - 3.5);
        MicCanvas.Children.Add(dot);
    }

    private static void Spin(RotateTransform t, double from, double to, double secs)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(secs)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, 30);
        t.BeginAnimation(RotateTransform.AngleProperty, a);
    }

    private static void Pulse(UIElement e, double secs)
    {
        var a = new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(secs / 2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        Timeline.SetDesiredFrameRate(a, 20);
        e.BeginAnimation(OpacityProperty, a);
    }

    private AssistantState _voiceState;
    private void OnVoice(AssistantState st)
    {
        _voiceState = st;
        MicState.Text = Track(st switch
        {
            AssistantState.Listening => "LISTENING",
            AssistantState.Transcribing or AssistantState.Thinking => "THINKING",
            AssistantState.Speaking => "SPEAKING",
            _ => "IDLE",
        });
        PushOrbEnergy(st);
        // The orb's phase strip mirrors the real pipeline: hearing → reasoning → (answer forming = plan) → speaking.
        SetOrbPhase(st switch
        {
            AssistantState.Listening or AssistantState.Transcribing => "analyze",
            AssistantState.Thinking => "reason",
            AssistantState.Speaking => "execute",
            _ => "",
        });
        if (st != AssistantState.Idle) RefreshChat();
    }

    // Drive the orb's liveliness from Marvin's state: calm at rest, energized while it listens/thinks/speaks.
    private void PushOrbEnergy(AssistantState st)
    {
        var e = st switch
        {
            AssistantState.Listening => 0.55,
            AssistantState.Transcribing or AssistantState.Thinking => 0.9,
            AssistantState.Speaking => 0.65,
            _ => 0.0,
        };
        OrbScript($"window.setEnergy&&window.setEnergy({e.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
    }

    private void SetOrbPhase(string phase) => OrbScript($"window.setPhase&&window.setPhase('{phase}')");

    private void OrbScript(string js)
    {
        // A suspended orb (deck hidden or minimized) would be RESUMED by scripting it and then render flat-out in
        // the background — the stuck-CPU bug. Skip unless the deck is actually on screen; ApplyOrbPower re-syncs
        // the orb when it returns.
        if (!OrbLive || !_orbWebReady || OrbWeb.CoreWebView2 is null) return;
        try { _ = OrbWeb.CoreWebView2.ExecuteScriptAsync(js); }
        catch { /* orb not ready / navigating — ignore */ }
    }

    // The orb page ships as an embedded resource (Assets/orb.html) rather than a C# string — it's a real
    // page with its own CSS/JS and is far easier to iterate on in a browser. The phone remote embeds it too.
    private static string LoadOrbHtml() => EmbeddedAssets.Read("orb.html");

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
            var row = new Grid { Margin = new Thickness(0, 4, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var who = Label(e.Role == "user" ? "USER" : "Marvin", e.Role == "user" ? Dim : GreenBright, 11);
            who.Margin = new Thickness(0, 3, 0, 0);
            var msg = new TextBlock { Text = e.Text, Foreground = Text, FontFamily = SerifFont, FontSize = 14, LineHeight = 20, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(msg, 1);
            row.Children.Add(who); row.Children.Add(msg);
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
            body.Children.Add(new TextBlock { Text = "Nothing scheduled today.", Foreground = Dim, FontFamily = SerifFont, FontSize = 14, Margin = new Thickness(0, 10, 0, 0) });
        var firstUpcoming = events.FirstOrDefault(e => e.Minutes >= nowMin);
        foreach (var e in events.Take(6))
        {
            var upcoming = e.Minutes >= nowMin;
            var isNext = e == firstUpcoming;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
            row.Children.Add(new TextBlock { Text = e.Time.Length > 0 ? e.Time.Split('–')[0] : "—", Foreground = isNext ? GreenBright : Dim, FontFamily = SerifFont, FontSize = 14, Width = 76 });
            row.Children.Add(new Ellipse
            {
                Width = 7, Height = 7, Fill = isNext ? Green : upcoming ? GreenDim : RingTrack, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
                Effect = isNext ? new DropShadowEffect { Color = GlowC, BlurRadius = 8, ShadowDepth = 0 } : null,
            });
            row.Children.Add(new TextBlock { Text = e.Description, Foreground = isNext ? Text : upcoming ? TextSoft : Faint, FontFamily = SerifFont, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 210 });
            body.Children.Add(row);
        }
        // next event countdown
        var next = events.FirstOrDefault(e => e.Minutes >= nowMin && e.Minutes < 24 * 60);
        if (next is not null)
        {
            body.Children.Add(new Border { Height = 1, Background = CardBorder, Margin = new Thickness(0, 16, 0, 12) });
            var delta = next.Minutes - nowMin;
            var cd = new Grid();
            cd.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cd.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
            left.Children.Add(Label("NEXT EVENT", Dim, 10.5));
            left.Children.Add(new TextBlock { Text = $"{delta / 60}h {delta % 60}m", Foreground = Text, FontFamily = SerifFont, FontSize = 30 });
            var right = new Border { BorderBrush = CardBorder, BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(18, 0, 0, 0) };
            var rs = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            rs.Children.Add(new TextBlock { Text = next.Description, Foreground = Text, FontFamily = SerifFont, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            rs.Children.Add(new TextBlock { Text = next.Time, Foreground = Dim, FontFamily = SerifFont, FontSize = 13 });
            right.Child = rs;
            Grid.SetColumn(left, 0); Grid.SetColumn(right, 1);
            cd.Children.Add(left); cd.Children.Add(right);
            body.Children.Add(cd);
        }
        return Card(body, OpenCalendar);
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
            body.Children.Add(new TextBlock { Text = "No active focus. Ask Marvin to plan one.", Foreground = Dim, FontFamily = SerifFont, FontSize = 14, Margin = new Thickness(0, 10, 0, 0) });
            return Card(body, OpenCalendar);
        }
        body.Children.Add(new TextBlock { Text = next.Description, Foreground = Text, FontFamily = SerifFont, FontSize = 17, Margin = new Thickness(0, 10, 0, 10), TextTrimming = TextTrimming.CharacterEllipsis });
        var done = events.Count(e => e.Minutes < nowMin);
        var frac = events.Count > 0 ? done / (double)events.Count : 0;
        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pb = ProgressBar(frac); pb.VerticalAlignment = VerticalAlignment.Center;
        var pct = new TextBlock { Text = $"{frac * 100:0}%", Foreground = Text, FontFamily = SerifFont, FontSize = 14, Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(pct, 1);
        bar.Children.Add(pb); bar.Children.Add(pct);
        body.Children.Add(bar);
        body.Children.Add(new TextBlock { Text = $"{done} of {events.Count} on today's plan done", Foreground = Dim, FontFamily = SerifFont, FontSize = 13, Margin = new Thickness(0, 6, 0, 0) });
        return Card(body, OpenCalendar);
    }

    private Border EnvironmentCard()
    {
        var body = new StackPanel();
        body.Children.Add(CardHeader("", "ENVIRONMENT"));
        var s = _metrics?.Last;
        var f = s?.WeatherTempC is { } c ? Math.Round(c * 9 / 5 + 32) : (double?)null;
        var top = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var wx = new StackPanel();
        wx.Children.Add(new TextBlock { Text = f is { } v ? $"{v:0}°F" : "—°F", Foreground = Text, FontFamily = SerifFont, FontSize = 32 });
        wx.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(s?.WeatherDesc) ? "—" : s!.WeatherDesc.Split(',')[0], Foreground = Dim, FontFamily = SerifFont, FontSize = 13.5 });
        Grid.SetColumn(wx, 0);

        // right side: humidity / wind / UV (real when weather has loaded them)
        var stats = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0) };
        stats.Children.Add(EnvRow("Humidity", s?.WeatherHumidity is { } h ? $"{h:0}%" : "—"));
        stats.Children.Add(EnvRow("Wind", s?.WeatherWindKph is { } wk ? $"{wk * 0.621:0} mph" : "—"));
        stats.Children.Add(EnvRow("UV", s?.WeatherUv is { } uv ? $"{uv:0} ({UvBand(uv)})" : "—"));
        Grid.SetColumn(stats, 1);

        top.Children.Add(wx); top.Children.Add(stats);
        body.Children.Add(top);
        body.Children.Add(new Border { Height = 1, Background = CardBorder, Margin = new Thickness(0, 10, 0, 8) });
        body.Children.Add(new TextBlock { Text = $"♪ {(string.IsNullOrWhiteSpace(s?.NowPlaying) ? "nothing playing" : s!.NowPlaying)}", Foreground = Dim, FontFamily = SerifFont, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        return Card(body, () => OpenWeather?.Invoke());
    }

    private Grid EnvRow(string label, string value)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = new TextBlock { Text = label, Foreground = Dim, FontFamily = SerifFont, FontSize = 13 };
        var v = new TextBlock { Text = value, Foreground = Text, FontFamily = SerifFont, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(l, 0); Grid.SetColumn(v, 1);
        g.Children.Add(l); g.Children.Add(v);
        return g;
    }

    private static string UvBand(double uv) => uv < 3 ? "Low" : uv < 6 ? "Moderate" : uv < 8 ? "High" : "Very High";

    private Border ProgressBar(double frac)
    {
        var fill = new Border { Background = Green, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Border { Height = 5, Background = RingTrack, CornerRadius = new CornerRadius(3), Child = fill };
        track.Loaded += (_, _) => fill.Width = Math.Max(0, Math.Min(1, frac)) * track.ActualWidth;
        track.SizeChanged += (_, _) => fill.Width = Math.Max(0, Math.Min(1, frac)) * track.ActualWidth;
        return track;
    }

    // opens: the card clicks through to a detail view, so it shows a chevron. Cards with nowhere to go
    // don't pretend to be buttons.
    private static Grid CardHeader(string glyph, string title, bool opens = true)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Mdl2, Foreground = Green, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        var t = Label(title, TitleBrush, 12);
        t.VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(t);
        var chev = new TextBlock { Text = "", FontFamily = Mdl2, Foreground = Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sp, 0); Grid.SetColumn(chev, 1);
        g.Children.Add(sp);
        if (opens) g.Children.Add(chev);
        return g;
    }

    private static readonly Brush TitleBrush = Frozen("#DCE8DF");

    private static readonly Brush CardHoverBorder = Frozen("#2A6B45");

    private Border Card(UIElement child, Action? open = null)
    {
        var card = new Border
        {
            Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(20, 18, 20, 18), Margin = new Thickness(0, 0, 0, 12), Child = child,
        };
        if (open is null) return card;
        card.Cursor = Cursors.Hand;
        card.MouseEnter += (_, _) => card.BorderBrush = CardHoverBorder;
        card.MouseLeave += (_, _) => card.BorderBrush = CardBorder;
        card.MouseLeftButtonUp += (_, _) => open();
        return card;
    }

    /// <summary>Set by the cockpit: opens the week's weather (the Environment card's detail view).</summary>
    public Action? OpenWeather { get; set; }

    // The conversation card lives in the rail with the others, so it behaves like them: hover lights the edge,
    // clicking opens the full Chat view. (Its chrome is XAML, since the transcript and mic ring are named there.)
    private void WireChatCard()
    {
        ChatCard.Cursor = Cursors.Hand;
        ChatCard.MouseEnter += (_, _) => ChatCard.BorderBrush = CardHoverBorder;
        ChatCard.MouseLeave += (_, _) => ChatCard.BorderBrush = CardBorder;
        ChatCard.MouseLeftButtonUp += (_, _) =>
        {
            SetActiveNav("chat");
            if (_navActions.TryGetValue("chat", out var a)) a();
        };
    }

    // Agenda + Task Focus both come from the schedule, so both open the Calendar (on today).
    private void OpenCalendar()
    {
        SetActiveNav("calendar");
        if (_navActions.TryGetValue("calendar", out var a)) a();
    }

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

        for (var i = 0; i < nodes.Count; i++) RhythmRail.ColumnDefinitions.Add(new ColumnDefinition());
        int State(int k) => nodes[k].min < nowMin ? 0 : (nodes[k].min <= nowMin + 90 ? 1 : 2); // done / soon / later

        for (var i = 0; i < nodes.Count; i++)
        {
            var (title, time, sub, min, icon) = nodes[i];
            var state = State(i);
            var col = state == 0 ? Green : state == 1 ? Amber : Dim;

            // connector from this node to the next: green through finished steps, amber into the step that's
            // coming up, dim beyond. It overhangs into the next column so it meets that node's centre.
            var nextState = i + 1 < nodes.Count ? State(i + 1) : 2;
            var seg = new Border
            {
                Height = 2, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(40, 11, i + 1 < nodes.Count ? -40 : 0, 0),
                Background = nextState == 0 ? Green : state == 0 && nextState == 1 ? Amber : RingTrack,
            };
            Grid.SetColumn(seg, i);
            RhythmRail.Children.Add(seg);

            var cell = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };

            // node marker (sits on the connector line)
            var marker = new Grid { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(24, 0, 0, 10) };
            if (state == 0)
            {
                marker.Children.Add(new Ellipse { Width = 20, Height = 20, Stroke = Green, StrokeThickness = 1.5, Fill = Frozen("#0B1A11") });
                marker.Children.Add(new TextBlock { Text = "", FontFamily = Mdl2, FontSize = 10, Foreground = GreenBright, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            }
            else if (state == 1)
            {
                var ping = new Ellipse { Width = 10, Height = 10, Fill = Amber, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform() };
                Ping(ping);
                marker.Children.Add(ping);
                marker.Children.Add(new Ellipse { Width = 24, Height = 24, Stroke = Amber, StrokeThickness = 2, Fill = Frozen("#1A1308"), Effect = new DropShadowEffect { Color = AmberC, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.7 } });
                marker.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = Frozen("#F5C07A") });
            }
            else marker.Children.Add(new Ellipse { Width = 16, Height = 16, Stroke = Frozen("#5B6F62"), StrokeThickness = 1.5, Fill = Frozen("#0B1410") });
            cell.Children.Add(marker);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = icon, FontFamily = Mdl2, FontSize = 20, Foreground = col, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 2, 14, 0) });
            var txt = new StackPanel();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock { Text = title, Foreground = Text, FontFamily = SerifFont, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
            if (state == 1)
            {
                var tag = Label("SOON", Amber, 10);
                tag.Margin = new Thickness(10, 2, 0, 0); tag.VerticalAlignment = VerticalAlignment.Center;
                titleRow.Children.Add(tag);
            }
            txt.Children.Add(titleRow);
            txt.Children.Add(new TextBlock { Text = time, Foreground = Dim, FontFamily = SerifFont, FontSize = 13 });
            txt.Children.Add(new TextBlock { Text = sub, Foreground = Faint, FontFamily = SerifFont, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(txt, 1);
            row.Children.Add(txt);
            cell.Children.Add(row);
            Grid.SetColumn(cell, i);
            RhythmRail.Children.Add(cell);
        }
    }

    // A soft ring that expands and fades behind a marker — "this one's coming up".
    private static void Ping(Ellipse e)
    {
        var st = (ScaleTransform)e.RenderTransform;
        var grow = new DoubleAnimation(1, 2.6, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        var fade = new DoubleAnimation(0.7, 0, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = RepeatBehavior.Forever };
        foreach (var a in new Timeline[] { grow, fade }) Timeline.SetDesiredFrameRate(a, 30);
        st.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        e.BeginAnimation(OpacityProperty, fade);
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
