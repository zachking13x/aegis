using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Aegis.Core;
using Aegis.Core.Memory;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Aegis.App;

/// <summary>
/// Wave B P0 — WALL MODE: a big, read-across-the-room ambient HUD for the projector (clock, weather, today's
/// agenda, and the orb). It is a SEPARATE window from the Command Deck cockpit (Claude Design owns that); it
/// only REUSES the orb page read-only. Hand control drives the OS cursor over it, so it doubles as the surface
/// you point at on the wall. Fullscreen-per-monitor placement is done by <see cref="Monitors.FillWindow"/>.
///
/// Layout is laid out in non-overlapping grid cells on purpose: the orb WebView2 is a separate-HWND (airspace)
/// surface that draws above any WPF element sharing its rectangle, so the text panels sit in their own rows/
/// columns beside it, never on top of it.
/// </summary>
public sealed class WallModeWindow : Window
{
    private static readonly Brush Bg = new SolidColorBrush(Color.FromRgb(0x05, 0x09, 0x0A));
    private static readonly Brush GreenBright = new SolidColorBrush(Color.FromRgb(0x5B, 0xF0, 0x9A));
    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x2F, 0xA4, 0x5C));
    private static readonly Brush Text = new SolidColorBrush(Color.FromRgb(0xCF, 0xE9, 0xD8));
    private static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x6F, 0x8F, 0x7A));
    private static readonly Brush Faint = new SolidColorBrush(Color.FromRgb(0x3A, 0x54, 0x46));
    private static readonly FontFamily Face = new("Bahnschrift, Segoe UI Semibold, Segoe UI");

    private readonly CockpitMetrics _metrics;
    private readonly MemoryStore _memory;
    private readonly ConversationController _controller;

    private readonly WebView2 _orb = new();
    private readonly TextBlock _clock = Big(96), _date = Mid(26, Dim);
    private readonly TextBlock _temp = Big(70), _wdesc = Mid(22, Dim);
    private readonly StackPanel _agenda = new();
    private readonly TextBlock _state = Mid(22, Dim);
    private readonly Ellipse _statedot = new() { Width = 12, Height = 12, Fill = Faint, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private int _tick;

    public WallModeWindow(CockpitMetrics metrics, MemoryStore memory, ConversationController controller)
    {
        _metrics = metrics; _memory = memory; _controller = controller;

        Title = "Marvin — Wall";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Bg;

        Content = BuildLayout();

        Loaded += async (_, _) => await InitOrbAsync();
        _metrics.Updated += OnMetrics;
        _controller.StateChanged += OnState;
        if (_metrics.Last is { } last) OnMetrics(last);
        OnState(AssistantState.Idle);
        RefreshAgenda();

        Closed += (_, _) =>
        {
            _metrics.Updated -= OnMetrics;
            _controller.StateChanged -= OnState;
            try { _orb.Dispose(); } catch { }
        };
    }

    private UIElement BuildLayout()
    {
        var grid = new Grid { Margin = new Thickness(56, 44, 56, 40) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // top bar
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // orb + agenda
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // status

        // --- top bar: clock/date (left), weather (right) ---
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var clockStack = new StackPanel();
        _clock.Foreground = Text;
        clockStack.Children.Add(_clock);
        clockStack.Children.Add(_date);
        var wStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        _temp.Foreground = GreenBright;
        _temp.HorizontalAlignment = HorizontalAlignment.Right;
        _wdesc.HorizontalAlignment = HorizontalAlignment.Right;
        wStack.Children.Add(_temp);
        wStack.Children.Add(_wdesc);
        Grid.SetColumn(clockStack, 0); Grid.SetColumn(wStack, 1);
        top.Children.Add(clockStack); top.Children.Add(wStack);
        Grid.SetRow(top, 0); grid.Children.Add(top);

        // --- middle: orb (left, star) + agenda (right, fixed) ---
        var mid = new Grid { Margin = new Thickness(0, 24, 0, 24) };
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(460) });
        _orb.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        Grid.SetColumn(_orb, 0); mid.Children.Add(_orb);

        var agendaPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        agendaPanel.Children.Add(new TextBlock { Text = "TODAY", Foreground = Green, FontFamily = Face, FontSize = 22, Margin = new Thickness(0, 0, 0, 18) });
        agendaPanel.Children.Add(_agenda);
        Grid.SetColumn(agendaPanel, 1); mid.Children.Add(agendaPanel);
        Grid.SetRow(mid, 1); grid.Children.Add(mid);

        // --- bottom: voice state ---
        var stateRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        stateRow.Children.Add(_statedot);
        stateRow.Children.Add(_state);
        Grid.SetRow(stateRow, 2); grid.Children.Add(stateRow);

        return grid;
    }

    // Reuse the cockpit orb page read-only (a real glowing WebGL render WPF can't match). Its own WebView2 user
    // data folder so it never contends with the cockpit's orb.
    private async System.Threading.Tasks.Task InitOrbAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(
                userDataFolder: System.IO.Path.Combine(AegisPaths.DataDir, "webview2-wall"));
            await _orb.EnsureCoreWebView2Async(env);
            var s = _orb.CoreWebView2.Settings;
            s.AreDefaultContextMenusEnabled = false; s.IsStatusBarEnabled = false;
            s.AreDevToolsEnabled = false; s.IsZoomControlEnabled = false;
            _orb.NavigateToString(EmbeddedAssets.Read("orb.html"));
        }
        catch { /* if WebView2 is unavailable the rest of the wall HUD still shows */ }
    }

    private void OnMetrics(CockpitSnapshot s)
    {
        Dispatcher.Invoke(() =>
        {
            _clock.Text = s.Now.ToString("h:mm");
            _date.Text = s.Now.ToString("dddd, MMMM d").ToUpperInvariant();
            _temp.Text = s.WeatherTempC is { } c ? $"{CtoF(c):0}°" : "—";
            _wdesc.Text = s.WeatherDesc == "—" ? "" : s.WeatherDesc.ToUpperInvariant();
            if (_tick++ % 30 == 0) RefreshAgenda(); // schedule changes rarely; don't hit SQLite every second
        });
    }

    private static double CtoF(double c) => c * 9 / 5 + 32;

    private void RefreshAgenda()
    {
        _agenda.Children.Clear();
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var events = _memory.GetScheduleEvents(today);
        var nowMin = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
        if (events.Count == 0)
        {
            _agenda.Children.Add(new TextBlock { Text = "Nothing scheduled.", Foreground = Dim, FontFamily = Face, FontSize = 24 });
            return;
        }
        var firstUpcoming = events.FirstOrDefault(e => e.Minutes >= nowMin);
        foreach (var e in events.Take(7))
        {
            var isNext = e == firstUpcoming;
            var past = e.Minutes < nowMin;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            row.Children.Add(new TextBlock
            {
                Text = e.Time.Length > 0 ? e.Time.Split('–')[0] : "—",
                Foreground = isNext ? GreenBright : Dim, FontFamily = Face, FontSize = 24, Width = 118,
            });
            row.Children.Add(new Ellipse
            {
                Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
                Fill = isNext ? GreenBright : past ? Faint : Green,
                Effect = isNext ? new DropShadowEffect { Color = Color.FromRgb(0x5B, 0xF0, 0x9A), BlurRadius = 12, ShadowDepth = 0 } : null,
            });
            row.Children.Add(new TextBlock
            {
                Text = e.Description, Foreground = isNext ? Text : past ? Faint : Text, FontFamily = Face, FontSize = 24,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center,
            });
            _agenda.Children.Add(row);
        }
    }

    private void OnState(AssistantState st) => Dispatcher.Invoke(() =>
    {
        var (label, on) = st switch
        {
            AssistantState.Listening => ("Listening…", true),
            AssistantState.Transcribing => ("…", true),
            AssistantState.Thinking => ("Thinking…", true),
            AssistantState.Speaking => ("Speaking…", true),
            _ => ($"Say “{Aegis.Core.Activation.OpenWakeWordModels.Phrase}”", false),
        };
        _state.Text = label;
        _state.Foreground = on ? Text : Dim;
        _statedot.Fill = on ? GreenBright : Faint;
        _statedot.Effect = on ? new DropShadowEffect { Color = Color.FromRgb(0x5B, 0xF0, 0x9A), BlurRadius = 12, ShadowDepth = 0 } : null;
    });

    private static TextBlock Big(double size) => new() { FontFamily = Face, FontSize = size, Foreground = Text };
    private static TextBlock Mid(double size, Brush fg) => new() { FontFamily = Face, FontSize = size, Foreground = fg };
}
