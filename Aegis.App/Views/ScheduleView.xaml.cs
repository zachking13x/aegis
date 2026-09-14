using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Aegis.Core.Memory;

namespace Aegis.App.Views;

/// <summary>The visual schedule — the next 7 days with events + times, today first and highlighted. Reads
/// straight from the memory DB; Refresh() rebuilds it (called whenever the tab is shown or "show my
/// schedule" fires). Uses the shared theme brushes, so it recolours with the theme automatically.</summary>
public partial class ScheduleView : UserControl
{
    private MemoryStore? _memory;

    public ScheduleView() => InitializeComponent();

    public void Bind(MemoryStore memory) => _memory = memory;

    public void Refresh()
    {
        Days.Children.Clear();
        if (_memory is null) return;

        var today = DateTime.Today;
        var anyEvents = false;
        for (var i = 0; i < 7; i++)
        {
            var date = today.AddDays(i);
            var events = _memory.GetSchedule(date.ToString("yyyy-MM-dd"));
            if (events.Count > 0) anyEvents = true;
            Days.Children.Add(DayBlock(date, events, isToday: i == 0));
        }

        if (!anyEvents)
            Days.Children.Insert(0, new TextBlock
            {
                Text = "Nothing scheduled yet. Tell AEGIS your week — e.g. \"Tuesday I work 9 to 5, gym at 6\".",
                Foreground = B("TextDimBrush"),
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 16),
                TextWrapping = TextWrapping.Wrap,
            });
    }

    private static UIElement DayBlock(DateTime date, IReadOnlyList<(string Time, string Description)> events, bool isToday)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };

        panel.Children.Add(new TextBlock
        {
            Text = (isToday ? "TODAY · " : "") + date.ToString("dddd, MMM d").ToUpperInvariant(),
            FontWeight = FontWeights.Bold,
            FontSize = 13,
            Foreground = B(isToday ? "AccentBrush" : "TextBrush"),
            Margin = new Thickness(0, 0, 0, 4),
        });

        if (events.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "   —", Foreground = B("TextDimBrush"), FontSize = 12 });
            return panel;
        }

        foreach (var e in events)
        {
            var row = new TextBlock { FontSize = 13, Margin = new Thickness(0, 1, 0, 1), Foreground = B("TextBrush") };
            row.Inlines.Add(new Run(e.Time.Length > 0 ? $"   {e.Time,-8}  " : "   •  ") { Foreground = B("AccentBrush") });
            row.Inlines.Add(new Run(e.Description));
            panel.Children.Add(row);
        }
        return panel;
    }

    private static Brush B(string key) => (Brush)Application.Current.FindResource(key);
}
