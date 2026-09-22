using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aegis.Core;

namespace Aegis.App.Views;

/// <summary>
/// The week's weather (opened from the deck's Environment card). "Right now" comes from the cockpit's cached
/// snapshot; the 7-day forecast from WeatherService (pinned home town, else IP location), cached ~15 min so
/// flipping between screens doesn't re-hit the API. Each day card draws its low→high on one shared scale.
/// </summary>
public partial class WeatherView : UserControl
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(15);

    private readonly WeatherService _weather = new();
    private CockpitMetrics? _metrics;
    private (string City, IReadOnlyList<WeatherService.DayForecast> Days)? _forecast;
    private DateTime _fetchedAt = DateTime.MinValue;
    private bool _loading;

    public WeatherView()
    {
        InitializeComponent();
        DeckUi.TrackAll(TitleText, NowLabel, WeekLabel);
    }

    public void Bind(CockpitMetrics metrics) => _metrics = metrics;

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = RefreshAsync(force: true);

    public async Task RefreshAsync(bool force = false)
    {
        RenderNow();
        if (_loading) return;
        if (!force && _forecast is not null && DateTime.Now - _fetchedAt < CacheFor) { RenderWeek(); return; }

        _loading = true;
        if (_forecast is null) Status.Text = "Getting the forecast…";
        try
        {
            var f = await _weather.GetForecastAsync(7);
            if (f is not null) { _forecast = f; _fetchedAt = DateTime.Now; }
        }
        finally { _loading = false; }
        RenderWeek();
    }

    // ---- right now ----
    private void RenderNow()
    {
        var s = _metrics?.Last;
        var desc = s?.WeatherDesc?.Split(',')[0].Trim() ?? "";
        NowTemp.Text = s?.WeatherTempC is { } c ? $"{WeatherService.ToF(c):0}°F" : "—°F";
        NowDesc.Text = desc.Length > 0 ? desc : "—";
        NowIcon.Text = Glyph(desc);
        NowIcon.Foreground = GlyphBrush(desc);

        NowStats.Children.Clear();
        NowStats.Children.Add(Stat("HUMIDITY", s?.WeatherHumidity is { } h ? $"{h:0}%" : "—"));
        NowStats.Children.Add(Stat("WIND", s?.WeatherWindKph is { } w ? $"{w * 0.621:0} mph" : "—"));
        NowStats.Children.Add(Stat("UV", s?.WeatherUv is { } uv ? $"{uv:0}" : "—"));
    }

    private static StackPanel Stat(string label, string value)
    {
        var sp = new StackPanel();
        sp.Children.Add(DeckUi.Label(label, DeckUi.Dim, 10));
        sp.Children.Add(new TextBlock { Text = value, Foreground = DeckUi.Text, FontFamily = DeckUi.SerifFont, FontSize = 18, Margin = new Thickness(0, 2, 0, 0) });
        return sp;
    }

    // ---- the week ----
    private void RenderWeek()
    {
        Days.Children.Clear();
        Summary.Children.Clear();
        if (_forecast is not { Days.Count: > 0 } f)
        {
            Status.Text = "Couldn't get the forecast — check the internet connection, then refresh.";
            UpdatedText.Text = "";
            return;
        }
        Status.Text = "";
        SubtitleText.Text = DeckUi.Track($"// {(f.City.Length > 0 ? f.City + " · " : "")}NEXT {f.Days.Count} DAYS".ToUpperInvariant());
        UpdatedText.Text = $"Updated {_fetchedAt:h:mm tt}";

        var today = DateOnly.FromDateTime(DateTime.Today);
        foreach (var line in WeatherSummary.Describe(f.Days, today))
            Summary.Children.Add(new TextBlock
            {
                Text = char.ToUpperInvariant(line[0]) + line[1..], Foreground = DeckUi.Text, FontFamily = DeckUi.SerifFont,
                FontSize = 17, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap,
            });

        // one shared °F scale so every card's bar is comparable across the week
        var lo = f.Days.Min(d => WeatherService.ToF(d.LowC));
        var hi = f.Days.Max(d => WeatherService.ToF(d.HighC));
        foreach (var d in f.Days) Days.Children.Add(DayCard(d, today, lo, hi));
    }

    private const double BarHeight = 120;

    private static Border DayCard(WeatherService.DayForecast d, DateOnly today, double weekLo, double weekHi)
    {
        var isToday = d.Date == today;
        var name = WeatherSummary.Name(d.Date, today);
        var body = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

        body.Children.Add(Centered(DeckUi.Label(isToday ? "TODAY" : d.Date.DayOfWeek.ToString()[..3], isToday ? DeckUi.GreenBright : DeckUi.Dim, 11)));
        body.Children.Add(Centered(new TextBlock { Text = d.Date.ToString("MMM d"), Foreground = DeckUi.Faint, FontFamily = DeckUi.SerifFont, FontSize = 13, Margin = new Thickness(0, 2, 0, 0) }));
        body.Children.Add(Centered(new TextBlock { Text = Glyph(d.Description), FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 30, Foreground = GlyphBrush(d.Description), Margin = new Thickness(0, 10, 0, 4) }));
        body.Children.Add(Centered(new TextBlock { Text = d.Description, Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120 }));

        var hiF = WeatherService.ToF(d.HighC);
        var loF = WeatherService.ToF(d.LowC);
        body.Children.Add(Centered(new TextBlock { Text = $"{hiF:0}°", Foreground = Frozen("#EEF6F0"), FontFamily = DeckUi.SerifFont, FontSize = 26, Margin = new Thickness(0, 10, 0, 6) }));

        // the day's range on the week's scale: a track, and a green span from low to high
        var span = Math.Max(1, weekHi - weekLo);
        var top = (weekHi - hiF) / span * BarHeight;
        var len = Math.Max(6, (hiF - loF) / span * BarHeight);
        var track = new Grid { Width = 8, Height = BarHeight, HorizontalAlignment = HorizontalAlignment.Center };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Frozen("#15271C") });
        track.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Top, Height = len, Margin = new Thickness(0, top, 0, 0),
            Background = new LinearGradientBrush(Color.FromRgb(0xF0, 0xA0, 0x42), Color.FromRgb(0x45, 0xD4, 0x83), 90),
        });
        body.Children.Add(track);

        body.Children.Add(Centered(new TextBlock { Text = $"{loF:0}°", Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 18, Margin = new Thickness(0, 6, 0, 12) }));

        // chance of rain
        var rain = d.PrecipChancePct ?? 0;
        var wet = rain >= WeatherSummary.LikelyRainPct;
        var rainRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        rainRow.Children.Add(new TextBlock { Text = "☂", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 13, Foreground = wet ? Frozen("#6FB3FF") : DeckUi.Faint, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
        rainRow.Children.Add(new TextBlock { Text = d.PrecipChancePct is null ? "—" : $"{rain}%", Foreground = wet ? Frozen("#B9D9FF") : DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(rainRow);

        return new Border
        {
            Background = isToday ? DeckUi.ActiveBg : DeckUi.Panel, BorderBrush = isToday ? DeckUi.Green : DeckUi.CardBorder,
            BorderThickness = new Thickness(isToday ? 1.5 : 1), CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 16, 10, 16),
            Margin = new Thickness(0, 0, 10, 0), Child = body,
            ToolTip = $"{char.ToUpperInvariant(name[0]) + name[1..]}: {d.Description}, {loF:0}–{hiF:0}°F" + (d.PrecipChancePct is { } p ? $", {p}% chance of rain" : ""),
        };
    }

    private static TextBlock Centered(TextBlock tb) { tb.HorizontalAlignment = HorizontalAlignment.Center; return tb; }
    private static Brush Frozen(string hex) => DeckUi.Frozen(hex);

    // Open-Meteo's WMO descriptions → a Segoe UI Symbol glyph (monochrome, so it can take the deck's colours).
    private static string Glyph(string desc)
    {
        var d = desc.ToLowerInvariant();
        return d.Contains("thunder") ? "⚡"
            : d.Contains("snow") ? "❄"
            : d.Contains("rain") || d.Contains("drizzle") || d.Contains("shower") ? "☂"
            : d.Contains("fog") ? "≡"
            : d.Contains("overcast") ? "☁"
            : d.Contains("partly") || d.Contains("mainly") ? "⛅"
            : d.Contains("clear") ? "☀"
            : "☁";
    }

    private static Brush GlyphBrush(string desc)
    {
        var d = desc.ToLowerInvariant();
        return d.Contains("clear") || d.Contains("mainly") ? Frozen("#F5C07A")
            : d.Contains("rain") || d.Contains("drizzle") || d.Contains("shower") || d.Contains("snow") ? Frozen("#9CCBFF")
            : d.Contains("thunder") ? DeckUi.Amber
            : Frozen("#CFE2D5");
    }
}
