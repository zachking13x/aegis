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
        DeckUi.TrackAll(TitleText);
        BuildWeekHeader();
    }

    /// <summary>Jump to this month with today selected (the deck's Agenda / Task Focus cards open here).</summary>
    public void ShowToday() { _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); _selected = DateTime.Today; Refresh(); }

    public void Bind(MemoryStore memory) => _memory = memory;

    private static Brush B(string k) => DeckUi.B(k);

    private void BuildWeekHeader()
    {
        foreach (var d in new[] { "SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT" })
            WeekHeader.Children.Add(new TextBlock { Text = DeckUi.Track(d), Foreground = DeckUi.Dim, FontFamily = DeckUi.LabelFont, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center });
    }

    private void OnPrev(object s, RoutedEventArgs e) { _month = _month.AddMonths(-1); Refresh(); }
    private void OnNext(object s, RoutedEventArgs e) { _month = _month.AddMonths(1); Refresh(); }
    private void OnToday(object s, RoutedEventArgs e) => ShowToday();

    public void Refresh()
    {
        if (_memory is null) return;
        MonthLabel.Text = DeckUi.Track("// " + _month.ToString("MMMM yyyy").ToUpperInvariant());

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

        var panel = new StackPanel { Margin = new Thickness(8, 5, 8, 5) };
        panel.Children.Add(new TextBlock
        {
            Text = date.Day.ToString(),
            Foreground = isToday ? DeckUi.GreenBright : inMonth ? DeckUi.Text : DeckUi.Dim,
            FontFamily = DeckUi.SerifFont, FontSize = 15,
            Opacity = inMonth ? 1 : 0.4,
        });

        if (ev is { Count: > 0 })
        {
            foreach (var e in ev.Take(2))
            {
                var chip = new Border
                {
                    Background = DeckUi.Frozen("#0F2418"), BorderBrush = DeckUi.Frozen("#24573A"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 1, 5, 2), Margin = new Thickness(0, 4, 0, 0),
                    Child = new TextBlock { Text = ChipText(e), Foreground = DeckUi.Text, FontFamily = DeckUi.SerifFont, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis },
                };
                panel.Children.Add(chip);
            }
            if (ev.Count > 2)
                panel.Children.Add(new TextBlock { Text = $"+{ev.Count - 2} more", Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 11, Margin = new Thickness(2, 3, 0, 0) });
        }

        var restBorder = isToday ? DeckUi.Green : isSel ? DeckUi.ActiveBorder : DeckUi.Line;
        var cell = new Border
        {
            BorderBrush = restBorder,
            BorderThickness = new Thickness(isToday ? 1.5 : 1),
            Background = isSel ? DeckUi.ActiveBg : inMonth ? DeckUi.Panel : DeckUi.Well,
            CornerRadius = new CornerRadius(10), Margin = new Thickness(3), Cursor = Cursors.Hand,
            Child = panel, MinHeight = 66,
        };
        cell.MouseEnter += (_, _) => { if (!isToday) cell.BorderBrush = DeckUi.ActiveBorder; };
        cell.MouseLeave += (_, _) => cell.BorderBrush = restBorder;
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
        DayDetail.Children.Add(DeckUi.Label(_selected == DateTime.Today ? "TODAY" : _selected.ToString("dddd"), _selected == DateTime.Today ? DeckUi.GreenBright : DeckUi.Dim));
        DayDetail.Children.Add(new TextBlock { Text = _selected.ToString("MMMM d"), Foreground = DeckUi.Frozen("#EEF6F0"), FontFamily = DeckUi.SerifFont, FontSize = 30, Margin = new Thickness(0, 2, 0, 0) });
        DayDetail.Children.Add(new TextBlock { Text = _selected.ToString("dddd, yyyy"), Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 14 });
        DayDetail.Children.Add(new Border { Height = 1, Background = DeckUi.Line, Margin = new Thickness(0, 16, 0, 14) });

        var events = _memory?.GetSchedule(_selected.ToString("yyyy-MM-dd")) ?? [];
        if (events.Count == 0)
        {
            DayDetail.Children.Add(new TextBlock { Text = "Nothing scheduled. Say \"Tuesday I work 9 to 5\" to add something.", Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 14, FontStyle = FontStyles.Italic, TextWrapping = TextWrapping.Wrap });
            return;
        }
        foreach (var e in events)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = DeckUi.Green, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 12, 0) });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = e.Description, Foreground = DeckUi.Text, FontFamily = DeckUi.SerifFont, FontSize = 16, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = e.Time.Length > 0 ? e.Time : "All day", Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 13.5 });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            DayDetail.Children.Add(row);
        }
    }
}
