using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Aegis.App.Theming;
using Aegis.Core;
using Aegis.Core.Briefing;

namespace Aegis.App;

/// <summary>
/// TASK-C1: Marvin's home base. The radial dashboard is the default center view; a left nav
/// rail swaps the center to Chat or Diagnostics or Voice — one window, multiple views, the
/// one ConversationController state machine driving all of them. The overlay (HudWindow)
/// stays a separate surface. Motion is throttled to ~30fps (R7 budget) as before.
/// </summary>
public partial class CockpitWindow : Window
{
    private enum View { Dashboard, Chat, Diagnostics, Voice, Schedule, Knowledge, Files, Settings, Weather, Wall }

    private static readonly Color Cyan = Color.FromRgb(0x00, 0xD4, 0xFF);
    private static readonly Color Amber = Color.FromRgb(0xFF, 0xB0, 0x20);
    private static readonly Color Red = Color.FromRgb(0xFF, 0x47, 0x57);
    private static readonly Color DimC = Color.FromRgb(0x8B, 0x94, 0x9E);

    private static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static SolidColorBrush B(byte a, byte r, byte g, byte bl) { var b = new SolidColorBrush(Color.FromArgb(a, r, g, bl)); b.Freeze(); return b; }
    // TASK-THEME0: these shared brushes are NON-frozen so ApplyTheme can mutate .Color in place and
    // every element that uses them (panel titles, labels, nav, frames, tracks, bars, feed) reskins live.
    private static readonly SolidColorBrush CyanB = new(Cyan), DimB = new(DimC), TextB = new(Color.FromRgb(0xE6, 0xED, 0xF3));
    private static readonly SolidColorBrush FrameB = new(Color.FromRgb(0x13, 0x20, 0x2C)), PanelBg = new(Color.FromArgb(0xCC, 0x0D, 0x11, 0x17)), TrackC = new(Color.FromRgb(0x0A, 0x0E, 0x14));

    // TASK-THEME0: live theme colours (seeded from the active theme in the ctor; updated by ApplyTheme).
    private Color _accent = Cyan, _accent2 = Cyan, _warn = Amber, _red = Red, _dim = DimC, _glow = Cyan;
    private SolidColorBrush AccentWash(byte a) => new(Color.FromArgb(a, _accent.R, _accent.G, _accent.B));
    private Color AccentArgb(byte a) => Color.FromArgb(a, _accent.R, _accent.G, _accent.B);
    private ThemeBackground _scene = null!;

    private readonly AegisServices _services;
    private readonly App _app;
    private readonly CockpitMetrics _metrics;
    private readonly Settings _settings;
    private readonly Action _saveSettings;

    private readonly ArcGauge _cpu = new("CPU", 1.8), _gpu = new("GPU", 1.8),
                              _ram = new("RAM", 1.8), _disk = new("DISK", 1.8);

    // Core
    private readonly Ellipse _bloom = new();
    private readonly ScaleTransform _bloomScale = new(1, 1);
    private readonly Ellipse _ring = new();
    private readonly RotateTransform _ringRotate = new();
    private readonly Ellipse _ring2 = new();
    private readonly RotateTransform _ring2Rotate = new();
    private readonly TextBlock _clock = Core("--:--:--", 0, 0xD4, 0xFF, 54, true);
    private readonly TextBlock _date = Core("—", 0x8B, 0x94, 0x9E, 17, false);
    private readonly TextBlock _state = Core("◦ online", 0x5B, 0x6B, 0x78, 14, false);

    // Panels
    private readonly TextBlock _netDownText = Mono(Cyan, 15), _netUpText = Mono(Color.FromRgb(0x5B, 0x8C, 0xA0), 15);
    private readonly Polyline _netDownLine = new() { Stroke = B(Cyan), StrokeThickness = 1.6 };
    private readonly Polyline _netUpLine = new() { Stroke = B(Color.FromRgb(0x3A, 0x6B, 0x80)), StrokeThickness = 1.3 };
    private readonly Polygon _netDownFill = new() { Fill = B(0x22, 0x00, 0xD4, 0xFF) };
    private readonly Canvas _netGraph = new();
    private readonly TextBlock _gpuName = Mono(DimC, 12.5), _vramText = Mono(Color.FromRgb(0xE6, 0xED, 0xF3), 16);
    private Border _vramBar = null!; private double _vramBarW;
    private readonly TextBlock _diskText = Mono(Color.FromRgb(0xE6, 0xED, 0xF3), 16), _diskSub = Mono(DimC, 12.5);
    private Border _diskBar = null!; private double _diskBarW;
    private readonly TextBlock _weatherText = Mono(Color.FromRgb(0xE6, 0xED, 0xF3), 18), _weatherDesc = Mono(DimC, 12.5);
    private readonly TextBlock _nowPlaying = Mono(Color.FromRgb(0x9F, 0xB4, 0xC0), 13);
    private readonly ItemsControl _feed = new();
    private Border _netPanel = null!, _gpuPanel = null!, _diskPanel = null!, _envPanel = null!, _feedPanel = null!;

    private readonly double[] _downHist = new double[72];
    private readonly double[] _upHist = new double[72];
    private int _histCount;
    private readonly List<UIElement> _decor = new();
    private StackPanel _coreStack = null!;

    // TASK-F2: the core echoes the voice state machine (LISTENING / SPEAKING) with an
    // amplitude-reactive glow, then returns to the clock at Idle.
    private readonly DropShadowEffect _clockGlow = new() { Color = Cyan, ShadowDepth = 0, BlurRadius = 14, Opacity = 0.7 };
    private AssistantState _voice = AssistantState.Idle;

    // Shell
    private readonly List<(View view, Button button)> _nav = new();
    private View _current = View.Dashboard;
    private Action? _startupYes;
    private string? _startupRoutine;

    public CockpitWindow(AegisServices services, App app, Settings settings, Action saveSettings)
    {
        _services = services;
        _app = app;
        _metrics = services.Cockpit;
        _settings = settings;
        _saveSettings = saveSettings;
        SeedThemeColors(services.Theme.Active); // so the radial builds in the active theme's colours
        InitializeComponent();
        _scene = new ThemeBackground(SceneLayer);
        BuildPersistentVisuals();
        RetintRadial(); // apply the active theme's accent to the clock/rings/bloom at startup too
        RetintChrome(); // and the briefing card / startup prompt glows
        BuildNav();
        FontFamily = new FontFamily(services.Theme.Active.Font);
        services.Theme.Changed += t => Dispatcher.Invoke(() => ApplyTheme(t)); // live reskin on switch

        ChatPanel.Bind(services.Controller, services.Usage, services.Diagnostics, services.Conversation);
        DiagPanel.Bind(services.Diagnostics, services.Memory, services.Usage);
        VoicePanel.Bind(services.Tts, services.Controller, services.Mic, settings, saveSettings);
        // Settings renders App.GetSettingsControls() (the tray menu's controls, data-driven) + the theme picker
        SettingsPanel.Bind(app.GetSettingsControls, () => services.Theme.Active.Id, app.SetTheme);
        SchedulePanel.Bind(services.Memory);                            // visual weekly schedule
        KnowledgePanel.Bind(services.Memory, services.Reminders, services.Conversation); // "what Marvin knows" trust view
        FilesPanel.Bind(services.FileIndex);                            // file search + recent files
        WeatherPanel.Bind(services.Cockpit);                            // the week's forecast (deck Environment card)
        DeckPanel.OpenWeather = () => ShowView(View.Weather);
        WallPanel.Bind(services, app.SearchSceneryAsync);  // (query, rank) — previews skip the brightness ranking              // the projector picker (scenes, ambient, favorites)
        // Command Deck (home surface) — live data + its own nav/top bar drive the cockpit's ShowView/window ops.
        DeckPanel.Bind(services.Cockpit, services.Controller, services.Memory, services.Conversation, settings,
            text => services.Controller.SubmitTextAsync(text),
            onHome: () => ShowView(View.Dashboard),
            onChat: () => ShowView(View.Chat),
            onCalendar: () => { ShowView(View.Schedule); SchedulePanel.ShowToday(); },
            onFiles: () => ShowView(View.Files),
            onKnowledge: () => ShowView(View.Knowledge),
            onVoice: () => ShowView(View.Voice),
            onSettings: () => ShowView(View.Settings),
            minimize: () => WindowState = WindowState.Minimized,
            maximizeToggle: () => Monitors.FillWindowWorkArea(this), // fill the screen but leave the taskbar visible
            close: Hide,
            drag: DragDeck);
        DeckPanel.AddNavAction("wall", () => ShowView(View.Wall));
        OverlayToggle.Visibility = System.Windows.Visibility.Collapsed; // HUD orb retired — hide its toggle

        // TASK-F2: drive the core from the voice state machine (events fire on worker threads).
        var c = services.Controller;
        c.StateChanged += s => Dispatcher.InvokeAsync(() => OnVoiceState(s));
        c.TtsAmplitude += a => Dispatcher.InvokeAsync(() => OnLevel(a));
        c.MicLevel += a => Dispatcher.InvokeAsync(() => OnLevel(a));
        c.StartupAnswered += () => Dispatcher.Invoke(() => StartupPrompt.Visibility = Visibility.Collapsed);

        Loaded += (_, _) => { Layout(); StartAnimations(); BuildScene(); ShowView(View.Dashboard); };
        SizeChanged += (_, _) => { Layout(); BuildScene(); };
        _metrics.Updated += OnUpdated;
        Closed += (_, _) => _metrics.Updated -= OnUpdated;
        KeyDown += OnKey;
    }

    // ---- view navigation ----
    private void BuildNav()
    {
        AddNav(View.Dashboard, "◎", "DASH");
        AddNav(View.Chat, "▤", "CHAT");
        AddNav(View.Diagnostics, "◈", "DIAG");
        AddNav(View.Voice, "♪", "VOICE");
        AddNav(View.Schedule, "▦", "SCHED");
        AddNav(View.Knowledge, "◐", "KNOWS");
        AddNav(View.Settings, "◑", "SETTINGS");
    }

    /// <summary>Bring the cockpit's Schedule tab up (used by "show my schedule").</summary>
    public void ShowSchedule() => ShowView(View.Schedule);

    /// <summary>Bring the Settings tab up (the tray menu and voice both use this).</summary>
    public void ShowSettings() => ShowView(View.Settings);

    /// <summary>Bring the "what Marvin knows about you" tab up.</summary>
    public void ShowKnowledge() => ShowView(View.Knowledge);

    /// <summary>Bring the Wall picker up ("open the wall picker").</summary>
    public void ShowWallPicker() => ShowView(View.Wall);

    /// <summary>Re-render the knowledge tab if it's the one showing (e.g. after an undo elsewhere).</summary>
    public void RefreshKnowledgeIfVisible() { if (_current == View.Knowledge) KnowledgePanel.Refresh(); }

    private void AddNav(View view, string glyph, string label)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = glyph, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, Foreground = DimB });
        stack.Children.Add(new TextBlock { Text = label, FontSize = 9, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Foreground = DimB });
        var btn = new Button { Content = stack, Width = 64, Height = 62, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Template = NavTemplate() };
        btn.Click += (_, _) => ShowView(view);
        Nav.Children.Add(btn);
        _nav.Add((view, btn));
    }

    private static ControlTemplate NavTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(0));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        t.VisualTree = bd;
        return t;
    }

    private void ShowView(View view)
    {
        _current = view;
        var dash = view == View.Dashboard;
        Scrim.Visibility = dash ? Visibility.Collapsed : Visibility.Visible;
        ViewHost.Visibility = dash ? Visibility.Collapsed : Visibility.Visible;
        ChatPanel.Visibility = view == View.Chat ? Visibility.Visible : Visibility.Collapsed;
        DiagPanel.Visibility = view == View.Diagnostics ? Visibility.Visible : Visibility.Collapsed;
        VoicePanel.Visibility = view == View.Voice ? Visibility.Visible : Visibility.Collapsed;
        SchedulePanel.Visibility = view == View.Schedule ? Visibility.Visible : Visibility.Collapsed;
        KnowledgePanel.Visibility = view == View.Knowledge ? Visibility.Visible : Visibility.Collapsed;
        FilesPanel.Visibility = view == View.Files ? Visibility.Visible : Visibility.Collapsed;
        WeatherPanel.Visibility = view == View.Weather ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = view == View.Settings ? Visibility.Visible : Visibility.Collapsed;
        WallPanel.Visibility = view == View.Wall ? Visibility.Visible : Visibility.Collapsed;

        if (view == View.Diagnostics) DiagPanel.Refresh();
        if (view == View.Schedule) SchedulePanel.Refresh(); // always show the latest events
        if (view == View.Knowledge) KnowledgePanel.Refresh(); // always reflect what's stored right now
        if (view == View.Files) FilesPanel.Refresh();
        if (view == View.Weather) _ = WeatherPanel.RefreshAsync();
        if (view == View.Settings) SettingsPanel.Refresh(); // states/choices are read fresh every time it opens
        if (view == View.Chat) ChatPanel.FocusInput();

        // The Command Deck is the always-present home backdrop; refresh it when returning home and keep its
        // nav rail highlight in sync with whichever sub-view is up. Hide the (airspace) orb off the home view.
        DeckPanel.SetOrbVisible(dash);
        if (dash) DeckPanel.RefreshAll();
        DeckPanel.SetActiveNav(view switch
        {
            View.Chat => "chat", View.Schedule => "calendar", View.Knowledge => "knowledge",
            View.Files => "files", View.Voice => "voice", View.Settings => "settings", View.Wall => "wall", _ => "home",
        });

        // nav highlight
        foreach (var (v, b) in _nav)
        {
            var active = v == view;
            foreach (var child in ((StackPanel)b.Content).Children.OfType<TextBlock>())
                child.Foreground = active ? CyanB : DimB;
            b.Background = active ? AccentWash(0x22) : Brushes.Transparent;
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_current != View.Dashboard) ShowView(View.Dashboard); // back out of a sub-view
        else WindowState = WindowState.Minimized;                 // home base → minimize, never close
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnHide(object sender, RoutedEventArgs e) => Hide();

    // TASK-R2: the briefing card — populated whenever a report fires (even if the cockpit is
    // hidden), so it's there waiting when Zach opens the cockpit. Themed to match. Collapsible
    // (chevron / click the header), and the last one is remembered so it can be re-shown.
    public void ShowBriefing(Briefing b)
    {
        BriefingTitle.Text = $"BRIEFING · {b.Slot.ToUpperInvariant()} · {b.LocalTime:HH:mm}";
        BriefingBody.Children.Clear();
        foreach (var s in b.Sections)
        {
            BriefingBody.Children.Add(new TextBlock
            {
                Text = s.Title, Foreground = CyanB,
                FontSize = 10.5, FontWeight = FontWeights.SemiBold, Opacity = 0.85, Margin = new Thickness(0, 9, 0, 3),
            });
            foreach (var line in s.Lines)
                BriefingBody.Children.Add(new TextBlock
                {
                    Text = line, Foreground = TextB,
                    FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1),
                });
        }
        ApplyBriefingCollapsed(_settings.BriefingCardCollapsed); // honor the remembered state
        BriefingCard.Visibility = Visibility.Visible;
    }

    private void ApplyBriefingCollapsed(bool collapsed)
    {
        BriefingBody.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        BriefingChevron.Text = collapsed ? "▸" : "▾";
    }

    // Click the header (or chevron) to collapse to just the title bar / expand again; remembered.
    private void OnToggleBriefing(object sender, MouseButtonEventArgs e)
    {
        _settings.BriefingCardCollapsed = !_settings.BriefingCardCollapsed;
        ApplyBriefingCollapsed(_settings.BriefingCardCollapsed);
        _saveSettings();
    }

    private void OnDismissBriefing(object sender, RoutedEventArgs e) => BriefingCard.Visibility = Visibility.Collapsed;

    /// <summary>Re-show the last briefing (tray "Show last briefing" / on cockpit open). No-op if none yet.</summary>
    public bool HasBriefing => BriefingBody.Children.Count > 0;
    public void ReshowBriefing()
    {
        if (HasBriefing) { ApplyBriefingCollapsed(_settings.BriefingCardCollapsed); BriefingCard.Visibility = Visibility.Visible; }
    }

    // Drag the fullscreen home base onto another monitor; on drop, snap-fill whichever
    // display the window centre landed on and remember it (persists as the cockpit monitor).
    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch { /* not in a draggable state */ }
        var mon = Monitors.ContainingWindow(this);
        Monitors.FillWindow(this, mon);
        _app.PersistCockpitMonitor(mon.DeviceName);
    }

    // Command Deck top-bar drag → move between monitors, then re-center at the deck's framed size + remember.
    private void DragDeck()
    {
        try { DragMove(); } catch { /* not in a draggable state */ }
        var mon = Monitors.ContainingWindow(this);
        PlaceFramed(mon);
        _app.PersistCockpitMonitor(mon.DeviceName);
    }

    // The Command Deck is a framed window (shorter than full screen), centered on its monitor. The ▢ button
    // fills the screen for those who want it.
    private const double DeckWidthFrac = 0.95;
    private const double DeckHeightFrac = 0.74;

    /// <summary>Place the cockpit as a shorter, centered framed window on the given monitor (used by the App
    /// on show and after a monitor pick). The ▢ button still fills the screen.</summary>
    internal void PlaceFramed(Monitors.Info mon) => Monitors.PlaceWindow(this, mon, DeckWidthFrac, DeckHeightFrac);

    // TASK-M2: cockpit-side overlay toggle (kept in sync with the tray item via SetOverlayChecked).
    private bool _suppressOverlayEvent;
    private void OnOverlayToggle(object sender, RoutedEventArgs e)
    {
        if (_suppressOverlayEvent) return;
        var on = OverlayToggle.IsChecked == true;
        OverlayToggle.Foreground = on ? CyanB : DimB;
        _app.SetOverlayEnabled(on);
    }

    public void SetOverlayChecked(bool on)
    {
        _suppressOverlayEvent = true;
        OverlayToggle.IsChecked = on;
        OverlayToggle.Foreground = on ? CyanB : DimB;
        _suppressOverlayEvent = false;
    }

    // ---- TASK-C2 startup prompt ----
    public void ShowStartupPrompt(string appsText, string routineName, Action onYes)
    {
        StartupApps.Text = appsText;
        _startupRoutine = routineName;
        _startupYes = onYes;
        StartupPrompt.Visibility = Visibility.Visible;
    }

    private void OnStartupYes(object sender, RoutedEventArgs e)
    {
        StartupPrompt.Visibility = Visibility.Collapsed;
        _startupYes?.Invoke();
    }

    private void OnStartupNo(object sender, RoutedEventArgs e) => StartupPrompt.Visibility = Visibility.Collapsed;

    private void OnStartupEdit(object sender, RoutedEventArgs e)
    {
        StartupPrompt.Visibility = Visibility.Collapsed;
        ShowView(View.Chat);
    }

    // ---- persistent radial visuals (positions/sizes set in Layout) ----
    private void BuildPersistentVisuals()
    {
        _bloom.RenderTransformOrigin = new Point(0.5, 0.5);
        _bloom.RenderTransform = _bloomScale;
        _bloom.Fill = new RadialGradientBrush(
            new GradientStopCollection
            {
                new(AccentArgb(0x55), 0),
                new(AccentArgb(0x11), 0.55),
                new(AccentArgb(0x00), 1),
            });

        _ring.Stroke = B(_accent); _ring.StrokeThickness = 2.5; _ring.StrokeDashArray = new DoubleCollection { 7, 5 };
        _ring.RenderTransformOrigin = new Point(0.5, 0.5); _ring.RenderTransform = _ringRotate;
        _ring.Effect = new DropShadowEffect { Color = _accent, ShadowDepth = 0, BlurRadius = 12, Opacity = 0.75 };

        _ring2.Stroke = B(AccentArgb(0x66)); _ring2.StrokeThickness = 1.4;
        _ring2.StrokeDashArray = new DoubleCollection { 2, 6 };
        _ring2.RenderTransformOrigin = new Point(0.5, 0.5); _ring2.RenderTransform = _ring2Rotate;

        Root.Children.Add(_bloom);
        Root.Children.Add(_ring);
        Root.Children.Add(_ring2);

        var core = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        _clock.Effect = _clockGlow;
        core.Children.Add(_clock);
        core.Children.Add(_date);
        core.Children.Add(_state);
        _coreStack = core;
        Root.Children.Add(core);

        foreach (var g in new[] { _cpu, _gpu, _ram, _disk }) Root.Children.Add(g);

        _netPanel = Panel("NETWORK", out var netBody);
        netBody.Children.Add(_netDownText);
        netBody.Children.Add(_netUpText);
        _netGraph.Margin = new Thickness(0, 6, 0, 0);
        _netGraph.Children.Add(_netDownFill);
        _netGraph.Children.Add(_netDownLine);
        _netGraph.Children.Add(_netUpLine);
        netBody.Children.Add(_netGraph);

        _gpuPanel = Panel("GPU", out var gpuBody);
        gpuBody.Children.Add(_gpuName);
        gpuBody.Children.Add(new TextBlock { Text = "VRAM", Foreground = DimB, FontSize = 10.5, Margin = new Thickness(0, 6, 0, 2) });
        gpuBody.Children.Add(_vramText);
        gpuBody.Children.Add(Bar(out _vramBar));

        _diskPanel = Panel("DISK", out var diskBody);
        diskBody.Children.Add(_diskText);
        diskBody.Children.Add(_diskSub);
        diskBody.Children.Add(Bar(out _diskBar));

        _envPanel = Panel("ENVIRONMENT", out var envBody);
        envBody.Children.Add(_weatherText);
        envBody.Children.Add(_weatherDesc);
        envBody.Children.Add(new Border { Height = 1, Background = FrameB, Margin = new Thickness(0, 8, 0, 6) });
        envBody.Children.Add(_nowPlaying);

        _feedPanel = Panel("ACTIVITY", out var feedBody);
        _feed.ItemTemplate = FeedTemplate();
        _feed.Foreground = CyanB; // inherited by the feed items (kept out of the sealed template)
        feedBody.Children.Add(_feed);

        foreach (var p in new[] { _netPanel, _gpuPanel, _diskPanel, _envPanel, _feedPanel })
            Root.Children.Add(p);
    }

    // ---- responsive layout (inset on the left for the nav rail) ----
    private void Layout()
    {
        const double navW = 64;
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || h < 80) return;
        double usableW = w - navW;
        double cx = navW + usableW / 2, cy = h / 2;
        double R = Math.Min(h * 0.31, usableW * 0.265);

        foreach (var d in _decor) Root.Children.Remove(d);
        _decor.Clear();

        Ring(cx, cy, R, AccentArgb(0x55), 1.6);
        Ring(cx, cy, R * 0.86, AccentArgb(0x3D), 1.2);
        Ring(cx, cy, R * 0.66, AccentArgb(0x2A), 1.0);
        Ring(cx, cy, R * 0.46, AccentArgb(0x1F), 1.0);
        AddTicks(cx, cy, R * 1.0, 60, 5, R * 0.05, R * 0.10);
        AddRadials(cx, cy, R * 0.46, R * 0.66, 12);
        AddArc(cx, cy, R * 0.92, 200, 60, AccentWash(0x55), 2, new DoubleCollection { 3, 4 });
        AddArc(cx, cy, R * 0.92, 20, 60, AccentWash(0x55), 2, new DoubleCollection { 3, 4 });

        Place(_bloom, cx, cy, R * 1.7);
        Place(_ring, cx, cy, R * 2 * 1.13);
        Place(_ring2, cx, cy, R * 2 * 0.55);

        _coreStack.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var cs = _coreStack.DesiredSize;
        Canvas.SetLeft(_coreStack, cx - cs.Width / 2);
        Canvas.SetTop(_coreStack, cy - cs.Height / 2);

        double dx = usableW * 0.37, dy = h * 0.34;
        Center(_cpu, cx - dx, cy - dy);
        Center(_gpu, cx + dx, cy - dy);
        Center(_ram, cx - dx, cy + dy);
        Center(_disk, cx + dx, cy + dy);

        double m = Math.Max(18, w * 0.012);
        double pw = Math.Clamp(usableW * 0.17, 210, 330);
        _netPanel.Width = pw; _gpuPanel.Width = pw; _diskPanel.Width = pw; _envPanel.Width = pw;
        _netGraph.Width = pw - 24; _netGraph.Height = Math.Clamp(h * 0.10, 60, 130);
        _vramBarW = _diskBarW = pw - 24;
        ((FrameworkElement)_vramBar.Parent).Width = _vramBarW;
        ((FrameworkElement)_diskBar.Parent).Width = _diskBarW;

        double leftX = navW + m, rightX = w - pw - m;
        Corner(_netPanel, leftX, h * 0.31);
        Corner(_diskPanel, leftX, h * 0.55);
        Corner(_gpuPanel, rightX, h * 0.31);
        Corner(_envPanel, rightX, h * 0.55);

        double fw = Math.Clamp(usableW * 0.34, 320, 620);
        _feedPanel.Width = fw;
        Corner(_feedPanel, cx - fw / 2, h - PanelH(_feedPanel) - m);
        RebuildNetGraph();
    }

    private double PanelH(Border p) { p.Measure(new Size(p.Width, double.PositiveInfinity)); return p.DesiredSize.Height; }

    // ---- live data ----
    private void OnUpdated(CockpitSnapshot s)
    {
        if (_voice == AssistantState.Idle) _clock.Text = s.Now.ToString("HH:mm:ss"); // F2: state overrides the clock
        _date.Text = s.Now.ToString("ddd MMM d").ToUpperInvariant();
        _state.Text = $"◦ up {TimeSpan.FromMilliseconds(Environment.TickCount64):d'd 'h'h 'm'm'}";

        _cpu.Set(Frac(s.CpuLoad), Pct(s.CpuLoad), LoadColor(s.CpuLoad, s.CpuTempC, 85), Temp(s.CpuTempC));
        _gpu.Set(Frac(s.GpuLoad), Pct(s.GpuLoad), LoadColor(s.GpuLoad, s.GpuTempC, 80), Temp(s.GpuTempC));
        _ram.Set(Frac(s.RamLoad), s.RamUsedGb is { } g ? $"{g:0.0}G" : Pct(s.RamLoad), LoadColor(s.RamLoad, null, 0), Pct(s.RamLoad));
        _disk.Set(Frac(s.DiskFreePct), $"{s.DiskFreePct:0}%", DiskColor(s.DiskFreePct), "free");

        _netDownText.Text = $"↓ {Rate(s.DownKbps)}";
        _netUpText.Text = $"↑ {Rate(s.UpKbps)}";
        Push(_downHist, s.DownKbps);
        Push(_upHist, s.UpKbps);
        _histCount = Math.Min(_histCount + 1, _downHist.Length);
        RebuildNetGraph();

        _gpuName.Text = s.GpuName;
        if (s.VramUsedGb is { } vu && s.VramTotalGb is { } vt && vt > 0)
        {
            _vramText.Text = $"{vu:0.0} / {vt:0.0} GB";
            SetBar(_vramBar, _vramBarW, vu / vt, vu / vt > 0.9 ? _warn : _accent);
        }
        else { _vramText.Text = "—"; SetBar(_vramBar, _vramBarW, 0, _accent); }

        _diskText.Text = $"{s.DiskFreePct:0}% free";
        _diskSub.Text = s.DiskLabel;
        SetBar(_diskBar, _diskBarW, 1 - s.DiskFreePct / 100.0, s.DiskFreePct < 10 ? _red : s.DiskFreePct < 20 ? _warn : _accent);

        // TASK-F3: weather in °F (component temps stay °C — different data source).
        _weatherText.Text = s.WeatherTempC is { } t ? $"{t * 9 / 5 + 32:0} °F" : "— °F";
        _weatherDesc.Text = s.WeatherDesc;
        _nowPlaying.Text = $"♪ {s.NowPlaying}";
        _feed.ItemsSource = s.ActionFeed.Select(a => $"> {a}").ToList();
    }

    // ---- TASK-F2 voice-state core ----
    private void OnVoiceState(AssistantState s)
    {
        _voice = s;
        switch (s)
        {
            case AssistantState.Listening: SetCore("LISTENING", _red); break;
            case AssistantState.Transcribing:
            case AssistantState.Thinking: SetCore("• • •", _warn); break;
            case AssistantState.Speaking: SetCore("SPEAKING", _accent); break;
            default: // Idle → restore the clock look (OnUpdated refreshes the time)
                _clock.FontSize = 54;
                _clock.Foreground = B(_glow);
                _clockGlow.Color = _glow; _clockGlow.BlurRadius = 14; _clockGlow.Opacity = 0.7;
                break;
        }
    }

    private void SetCore(string text, Color c)
    {
        _clock.Text = text;
        _clock.FontSize = 40;
        _clock.Foreground = B(c);
        _clockGlow.Color = c;
        _clockGlow.BlurRadius = 18;
        _clockGlow.Opacity = 0.85;
    }

    private void OnLevel(float a)
    {
        if (_voice is AssistantState.Idle) return; // only react while listening/speaking
        _clockGlow.BlurRadius = 16 + a * 34;
        _clockGlow.Opacity = Math.Min(1.0, 0.55 + a * 0.6);
    }

    private void RebuildNetGraph()
    {
        double gw = _netGraph.Width, gh = _netGraph.Height;
        if (gw <= 0 || gh <= 0 || _histCount < 2) { _netDownLine.Points = _netUpLine.Points = new(); _netDownFill.Points = new(); return; }

        int n = _histCount;
        double peak = 1;
        for (int i = 0; i < n; i++) { peak = Math.Max(peak, _downHist[i]); peak = Math.Max(peak, _upHist[i]); }

        Point Pt(double[] hist, int i)
        {
            double x = gw * i / (_downHist.Length - 1);
            double y = gh - gh * Math.Min(1, hist[i] / peak);
            return new Point(x, y);
        }

        var down = new PointCollection();
        var up = new PointCollection();
        for (int i = 0; i < n; i++) { down.Add(Pt(_downHist, i)); up.Add(Pt(_upHist, i)); }
        var fill = new PointCollection(down);
        fill.Insert(0, new Point(down[0].X, gh));
        fill.Add(new Point(down[^1].X, gh));

        _netDownLine.Points = down;
        _netUpLine.Points = up;
        _netDownFill.Points = fill;
    }

    private void StartAnimations()
    {
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(26)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(spin, 30);
        _ringRotate.BeginAnimation(RotateTransform.AngleProperty, spin);

        var spin2 = new DoubleAnimation(360, 0, TimeSpan.FromSeconds(40)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(spin2, 30);
        _ring2Rotate.BeginAnimation(RotateTransform.AngleProperty, spin2);

        var pulse = new DoubleAnimation(1.0, 1.03, TimeSpan.FromMilliseconds(2600))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        Timeline.SetDesiredFrameRate(pulse, 30);
        _bloomScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        _bloomScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    // ---- TASK-THEME0: live theming ----
    // Seed the live colours + mutate the shared brushes (recolors all StaticResource consumers).
    private void SeedThemeColors(Theme t)
    {
        _accent = t.AccentPrimary; _accent2 = t.AccentSecondary; _warn = t.Warning;
        _red = t.Id == "cyberpunk" ? Red : t.Warning; // non-cyber themes use one warm warning, not red
        _dim = t.TextDim; _glow = t.Glow;
        Recolor(CyanB, _accent);
        Recolor(DimB, _dim);
        Recolor(TextB, t.TextBright);
        Recolor(FrameB, AccentArgb(0x2E));                 // faint accent panel borders
        Recolor(PanelBg, Color.FromArgb(0xCC, t.BgSurface.R, t.BgSurface.G, t.BgSurface.B)); // translucent so scenery shows
        Recolor(TrackC, t.BgBase);
    }

    // Mutate only if the brush isn't frozen (a sealed template can freeze a shared brush — never crash).
    private static void Recolor(SolidColorBrush b, Color c) { if (!b.IsFrozen) b.Color = c; }

    // Re-tint the persistent radial elements (built with frozen/literal brushes) to the new accent.
    private void RetintRadial()
    {
        _bloom.Fill = new RadialGradientBrush(new GradientStopCollection
        { new(AccentArgb(0x55), 0), new(AccentArgb(0x11), 0.55), new(AccentArgb(0x00), 1) });
        _ring.Stroke = B(_accent);
        _ring.Effect = new DropShadowEffect { Color = _accent, ShadowDepth = 0, BlurRadius = 12, Opacity = 0.75 };
        _ring2.Stroke = B(AccentArgb(0x66));
        _netDownLine.Stroke = B(_accent);
        // The clock/time uses the theme GLOW colour (e.g. Emberwood's warm orange) — a deliberate
        // contrast against the accent-coloured rings/gauges.
        if (_voice == AssistantState.Idle) { _clock.Foreground = B(_glow); _clockGlow.Color = _glow; }
    }

    private void BuildScene()
    {
        if (ActualWidth > 60 && ActualHeight > 60)
            _scene.Build(_services.Theme.Active, ActualWidth, ActualHeight, reduced: false);
    }

    // Briefing card + startup prompt carry hardcoded cyan glow effects in XAML — retint them (and
    // their accent borders, already via AccentBrush) to the theme so they match the chosen look.
    private void RetintChrome()
    {
        Reglow(BriefingCard.Effect, _glow);
        Reglow(BriefingTitle.Effect, _glow);
        Reglow(StartupPrompt.Effect, _glow);
    }

    private static void Reglow(System.Windows.Media.Effects.Effect? eff, Color c)
    {
        if (eff is DropShadowEffect d && !d.IsFrozen) d.Color = c;
    }

    /// <summary>Switch the whole cockpit to a theme: colours, font, radial, decor, and the scene.</summary>
    public void ApplyTheme(Theme t)
    {
        SeedThemeColors(t);
        FontFamily = new FontFamily(t.Font);
        RetintRadial();
        RetintChrome();
        Layout();      // rebuild decor (rings/ticks/arcs) with the new accent washes
        BuildScene();
    }

    // ---- geometry helpers ----
    private void Ring(double cx, double cy, double r, Color c, double th)
    {
        var e = new Ellipse { Width = 2 * r, Height = 2 * r, Stroke = B(c), StrokeThickness = th };
        Canvas.SetLeft(e, cx - r); Canvas.SetTop(e, cy - r);
        _decor.Add(e); Root.Children.Insert(0, e);
    }

    private void AddTicks(double cx, double cy, double rOuter, int count, int majorEvery, double minorLen, double majorLen)
    {
        var minor = new PathGeometry();
        var major = new PathGeometry();
        for (int i = 0; i < count; i++)
        {
            double a = i * (2 * Math.PI / count);
            bool maj = i % majorEvery == 0;
            double len = maj ? majorLen : minorLen;
            var p1 = new Point(cx + rOuter * Math.Sin(a), cy - rOuter * Math.Cos(a));
            var p2 = new Point(cx + (rOuter - len) * Math.Sin(a), cy - (rOuter - len) * Math.Cos(a));
            var fig = new PathFigure { StartPoint = p1 };
            fig.Segments.Add(new LineSegment(p2, true));
            (maj ? major : minor).Figures.Add(fig);
        }
        AddDecorPath(minor, AccentWash(0x33), 1.2);
        AddDecorPath(major, AccentWash(0xCC), 2.0);
    }

    private void AddRadials(double cx, double cy, double rIn, double rOut, int count)
    {
        var geo = new PathGeometry();
        for (int i = 0; i < count; i++)
        {
            double a = i * (2 * Math.PI / count);
            var p1 = new Point(cx + rIn * Math.Sin(a), cy - rIn * Math.Cos(a));
            var p2 = new Point(cx + rOut * Math.Sin(a), cy - rOut * Math.Cos(a));
            var fig = new PathFigure { StartPoint = p1 };
            fig.Segments.Add(new LineSegment(p2, true));
            geo.Figures.Add(fig);
        }
        AddDecorPath(geo, AccentWash(0x2A), 1.0);
    }

    private void AddArc(double cx, double cy, double r, double startDeg, double sweepDeg, Brush stroke, double th, DoubleCollection dash)
    {
        Point P(double deg) { var a = deg * Math.PI / 180; return new Point(cx + r * Math.Sin(a), cy - r * Math.Cos(a)); }
        var fig = new PathFigure { StartPoint = P(startDeg), IsClosed = false };
        fig.Segments.Add(new ArcSegment(P(startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true));
        var geo = new PathGeometry(); geo.Figures.Add(fig);
        var path = new Path { Data = geo, Stroke = stroke, StrokeThickness = th, StrokeDashArray = dash };
        _decor.Add(path); Root.Children.Insert(0, path);
    }

    private void AddDecorPath(Geometry geo, Brush stroke, double th)
    {
        var path = new Path { Data = geo, Stroke = stroke, StrokeThickness = th };
        _decor.Add(path); Root.Children.Insert(0, path);
    }

    private static void Place(FrameworkElement e, double cx, double cy, double diameter)
    {
        e.Width = e.Height = diameter;
        Canvas.SetLeft(e, cx - diameter / 2);
        Canvas.SetTop(e, cy - diameter / 2);
    }

    private static void Center(FrameworkElement e, double cx, double cy)
    {
        Canvas.SetLeft(e, cx - e.Width / 2);
        Canvas.SetTop(e, cy - e.Height / 2);
    }

    private static void Corner(FrameworkElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
    }

    private static Border Panel(string title, out StackPanel body)
    {
        body = new StackPanel { Margin = new Thickness(12, 9, 12, 11) };
        body.Children.Add(new TextBlock
        {
            Text = title, Foreground = CyanB, FontSize = 10.5,
            FontWeight = FontWeights.SemiBold, Opacity = 0.85, Margin = new Thickness(0, 0, 0, 5),
        });
        return new Border
        {
            Background = PanelBg, BorderBrush = FrameB, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Child = body,
        };
    }

    private static Border Bar(out Border fill)
    {
        fill = new Border { Background = CyanB, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        return new Border { Height = 7, Background = TrackC, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 7, 0, 0), Child = fill };
    }

    private static void SetBar(Border fill, double trackW, double frac, Color c)
    {
        fill.Width = Math.Max(0, Math.Min(1, frac)) * trackW;
        fill.Background = B(c);
    }

    private DataTemplate FeedTemplate()
    {
        var t = new DataTemplate();
        var f = new FrameworkElementFactory(typeof(TextBlock));
        f.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        // NOTE: do NOT bake CyanB into this DataTemplate — sealing the template would FREEZE the
        // shared brush and break live theming. The feed inherits its colour from _feed.Foreground.
        f.SetValue(TextBlock.FontSizeProperty, 13.0);
        f.SetValue(TextBlock.MarginProperty, new Thickness(0, 1.5, 0, 1.5));
        f.SetValue(TextBlock.OpacityProperty, 0.85);
        f.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        t.VisualTree = f;
        return t;
    }

    // No FontFamily set here on purpose — these inherit the cockpit Window's FontFamily, which
    // ApplyTheme sets to the active theme's font (Consolas for Cyberpunk, serif for the others),
    // so the whole radial reskins its typeface live with the theme. (TASK-THEME0 font theming.)
    private static TextBlock Core(string text, byte r, byte g, byte b, double size, bool bold) => new()
    {
        Text = text, HorizontalAlignment = HorizontalAlignment.Center,
        Foreground = B(Color.FromRgb(r, g, b)), FontSize = size,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        Margin = new Thickness(0, 1, 0, 0),
    };

    private static TextBlock Mono(Color c, double size) => new()
    {
        Foreground = B(c), FontSize = size,
        Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static void Push(double[] buf, double v) { Array.Copy(buf, 1, buf, 0, buf.Length - 1); buf[^1] = v; }
    private static double Frac(double? pct) => (pct ?? 0) / 100.0;
    private static string Pct(double? p) => p is { } v ? $"{v:0}%" : "—";
    private static string Temp(double? t) => t is { } v ? $"{v:0}°C" : "—";
    private static string Rate(double kbps) => kbps >= 1024 ? $"{kbps / 1024:0.0} MB/s" : $"{kbps:0} KB/s";

    private Color LoadColor(double? load, double? tempC, double tempRed)
    {
        var hot = 0;
        if (tempC is { } t && tempRed > 0) hot = t >= tempRed ? 2 : t >= tempRed - 10 ? 1 : 0;
        var loaded = load is { } l ? (l >= 90 ? 2 : l >= 75 ? 1 : 0) : 0;
        return Math.Max(hot, loaded) switch { 2 => _red, 1 => _warn, _ => _accent };
    }

    private Color DiskColor(double freePct) => freePct < 10 ? _red : freePct < 20 ? _warn : _accent;
}
