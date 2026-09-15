using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aegis.Core.Memory;

namespace Aegis.App.Views;

/// <summary>The Calendar — a real month grid: navigate months, each day cell shows its events, click a day
/// to see its full schedule in the detail panel below. Today is highlighted; days outside the month are
/// dimmed. Reads straight from the memory DB; Refresh() rebuilds it.</summary>
public partial class ScheduleView : UserControl
{
    private MemoryStore? _memory;
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _selected = DateTime.Today;

    public ScheduleView()
    {
        InitializeComponent();
        BuildWeekHeader();
    }

    public void Bind(MemoryStore memory) => _memory = memory;

    private static Brush B(string k) => DeckUi.B(k);

    private void BuildWeekHeader()
    {
        foreach (var d in new[] { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" })
            WeekHeader.Children.Add(new TextBlock { Text = d, Foreground = B("TextDimBrush"), FontSize = 10.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
    }

    private void OnPrev(object s, RoutedEventArgs e) { _month = _month.AddMonths(-1); Refresh(); }
    private void OnNext(object s, RoutedEventArgs e) { _month = _month.AddMonths(1); Refresh(); }
    private void OnToday(object s, RoutedEventArgs e) { _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); _selected = DateTime.Today; Refresh(); }

    public void Refresh()
    {
        if (_memory is null) return;
        MonthLabel.Text = _month.ToString("MMMM yyyy");

        // one range query for the whole visible grid, grouped by date
        var gridStart = _month.AddDays(-(int)_month.DayOfWeek);
        var gridEnd = gridStart.AddDays(41);
        var events = _memory.GetScheduleRange(gridStart.ToString("yyyy-MM-dd"), gridEnd.ToString("yyyy-MM-dd"))
            .GroupBy(e => e.Date)
            .ToDictionary(g => g.Key, g => g.ToList());

        DayGrid.Children.Clear();
        for (var i = 0; i < 42; i++)
        {
            var date = gridStart.AddDays(i);
            var key = date.ToString("yyyy-MM-dd");
            events.TryGetValue(key, out var dayEv);
            DayGrid.Children.Add(DayCell(date, dayEv));
        }

        BuildDetail();
    }

    private Border DayCell(DateTime date, List<(string Date, string Time, string Description)>? ev)
    {
        var inMonth = date.Month == _month.Month;
        var isToday = date == DateTime.Today;
        var isSel = date == _selected;

        var panel = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
        panel.Children.Add(new TextBlock
        {
            Text = date.Day.ToString(),
            Foreground = isToday ? B("AccentBrush") : inMonth ? B("TextBrush") : B("TextDimBrush"),
            FontSize = 13, FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
            Opacity = inMonth ? 1 : 0.45,
        });

        if (ev is { Count: > 0 })
        {
            foreach (var e in ev.Take(2))
            {
                var chip = new Border
                {
                    Background = DeckUi.Frozen("#14351F"), CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(0, 3, 0, 0),
                    Child = new TextBlock { Text = ChipText(e), Foreground = B("AccentBrush"), FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis },
                };
                panel.Children.Add(chip);
            }
            if (ev.Count > 2)
                panel.Children.Add(new TextBlock { Text = $"+{ev.Count - 2} more", Foreground = B("TextDimBrush"), FontSize = 9.5, Margin = new Thickness(2, 2, 0, 0) });
        }

        var cell = new Border
        {
            BorderBrush = isToday ? B("AccentBrush") : DeckUi.CardBorder,
            BorderThickness = new Thickness(isToday ? 1.4 : 1),
            Background = isSel ? DeckUi.Frozen("#12281C") : B("BgSurfaceBrush"),
            CornerRadius = new CornerRadius(8), Margin = new Thickness(2), Cursor = Cursors.Hand,
            Child = panel, MinHeight = 66,
        };
        cell.MouseLeftButtonUp += (_, _) => { _selected = date; Refresh(); };
        return cell;
    }

    private static string ChipText((string Date, string Time, string Description) e)
    {
        var t = e.Time.Length > 0 ? e.Time.Split('–')[0].Replace(":00", "") + " " : "";
        return (t + e.Description).Trim();
    }

    private void BuildDetail()
    {
        DayDetail.Children.Clear();
        DayDetail.Children.Add(new TextBlock
        {
            Text = _selected.ToString("dddd, MMMM d").ToUpperInvariant() + (_selected == DateTime.Today ? "  ·  TODAY" : ""),
            Foreground = B("AccentBrush"), FontSize = 12.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8),
        });

        var events = _memory?.GetSchedule(_selected.ToString("yyyy-MM-dd")) ?? [];
        if (events.Count == 0)
        {
            DayDetail.Children.Add(new TextBlock { Text = "Nothing scheduled — say \"Tuesday I work 9 to 5\" to add.", Foreground = B("TextDimBrush"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            return;
        }
        foreach (var e in events)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(new TextBlock { Text = e.Time.Length > 0 ? e.Time : "—", Foreground = B("AccentBrush"), FontSize = 12.5, Width = 130 });
            row.Children.Add(new TextBlock { Text = e.Description, Foreground = B("TextBrush"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            DayDetail.Children.Add(row);
        }
    }
}
