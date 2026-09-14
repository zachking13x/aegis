using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Aegis.Core.Memory;
using Aegis.Core.Reminders;

namespace Aegis.App.Views;

/// <summary>
/// The "what does AEGIS actually know about me?" screen — a single, honest, read-only view of everything
/// it has stored: remembered facts/preferences, name shortcuts, saved routines, lists, the week's schedule,
/// active reminders, and how much conversation history it's holding. This is a trust surface: you can see
/// exactly what's kept (all local) and it points at how to change or forget each kind. Reads straight from
/// the stores; Refresh() rebuilds it whenever the tab is shown. Themes automatically via the shared brushes.
/// </summary>
public partial class KnowledgeView : UserControl
{
    private MemoryStore? _memory;
    private ReminderStore? _reminders;
    private ConversationStore? _conversation;

    public KnowledgeView() => InitializeComponent();

    public void Bind(MemoryStore memory, ReminderStore reminders, ConversationStore conversation)
    {
        _memory = memory; _reminders = reminders; _conversation = conversation;
    }

    public void Refresh()
    {
        Sections.Children.Clear();
        if (_memory is null) return;

        // Facts AEGIS has remembered about you.
        var prefs = _memory.GetPreferences();
        Section("FACTS I REMEMBER", "say \"forget …\" to drop one",
            prefs.Select(p => (p.Key.ToUpperInvariant(), p.Value)).ToList(),
            "Nothing saved yet. Tell me things like \"my coffee order is a flat white\" and I'll keep them.");

        // Names / shortcuts you've taught it.
        var aliases = _memory.GetAliases();
        Section("NAMES & SHORTCUTS", "who/what a word means to you",
            aliases.Select(a => (a.Term, a.Meaning)).ToList(),
            "None yet — e.g. \"when I say 'the shop' I mean my Etsy store\".");

        // Saved multi-step routines.
        var routines = _memory.ListRoutines();
        Section("ROUTINES", "multi-step things I can run",
            routines.Select(r => (r, StepPreview(_memory.GetRoutine(r)))).ToList(),
            "No routines saved. Say \"save a routine called …\" to teach me one.");

        // Named lists (grocery / to-do / custom) with counts.
        var lists = _memory.GetListNames();
        Section("LISTS", "your named lists",
            lists.Select(l => (l.ToUpperInvariant(), $"{_memory.GetList(l).Count} item(s)")).ToList(),
            "No lists yet — \"add milk to my grocery list\".");

        // This week's schedule at a glance (details live on the SCHED tab).
        Section("SCHEDULE — NEXT 7 DAYS", "full view on the SCHED tab", ScheduleRows(),
            "Nothing scheduled. Tell me your week and it'll show here and on the SCHED tab.");

        // Active reminders that will fire.
        var pending = _reminders?.Pending() ?? [];
        Section("ACTIVE REMINDERS", "I'll alert you when these are due",
            pending.OrderBy(r => r.DueUtc)
                   .Select(r => (r.DueUtc.ToLocalTime().ToString("ddd MMM d, h:mm tt"), r.Text))
                   .ToList(),
            "No reminders set. \"Remind me to call the vet at 3pm.\"");

        // How much of our talk it's keeping.
        var turns = _conversation?.Count ?? 0;
        Section("CONVERSATION MEMORY", "searchable across restarts",
            new List<(string, string)> { ("ARCHIVED TURNS", turns == 0 ? "none yet" : $"{turns} turns of our chat") },
            "");
    }

    private static string StepPreview(IReadOnlyList<string>? steps)
    {
        if (steps is null || steps.Count == 0) return "(empty)";
        var head = string.Join(" → ", steps.Take(3));
        return steps.Count > 3 ? $"{head} → …(+{steps.Count - 3})" : head;
    }

    private List<(string, string)> ScheduleRows()
    {
        var rows = new List<(string, string)>();
        if (_memory is null) return rows;
        var today = DateTime.Today;
        for (var i = 0; i < 7; i++)
        {
            var date = today.AddDays(i);
            var events = _memory.GetSchedule(date.ToString("yyyy-MM-dd"));
            if (events.Count == 0) continue;
            var label = (i == 0 ? "TODAY" : date.ToString("ddd MMM d").ToUpperInvariant());
            var line = string.Join(", ", events.Select(e => e.Time.Length > 0 ? $"{e.Description} @ {e.Time}" : e.Description));
            rows.Add((label, line));
        }
        return rows;
    }

    // One titled block: a header (+ hint), then key/value rows, or a dim "nothing yet" line.
    private void Section(string title, string hint, IReadOnlyList<(string Key, string Value)> rows, string emptyHint)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };

        var header = new TextBlock { Margin = new Thickness(0, 0, 0, 5) };
        header.Inlines.Add(new Run(title) { FontWeight = FontWeights.Bold, Foreground = B("AccentBrush") });
        var count = rows.Count > 0 ? $"  ({rows.Count})" : "";
        header.Inlines.Add(new Run(count) { Foreground = B("TextDimBrush") });
        if (hint.Length > 0) header.Inlines.Add(new Run($"   {hint}") { Foreground = B("TextDimBrush"), FontStyle = FontStyles.Italic });
        header.FontSize = 12.5;
        panel.Children.Add(header);

        if (rows.Count == 0)
        {
            if (emptyHint.Length > 0)
                panel.Children.Add(new TextBlock
                {
                    Text = "   " + emptyHint, Foreground = B("TextDimBrush"), FontSize = 12,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2),
                });
        }
        else
        {
            foreach (var (key, value) in rows)
            {
                var row = new TextBlock { FontSize = 13, Margin = new Thickness(0, 1, 0, 1), TextWrapping = TextWrapping.Wrap, Foreground = B("TextBrush") };
                row.Inlines.Add(new Run($"   {key}:  ") { Foreground = B("AccentBrush") });
                row.Inlines.Add(new Run(value));
                panel.Children.Add(row);
            }
        }

        Sections.Children.Add(panel);
    }

    private static Brush B(string key) => (Brush)Application.Current.FindResource(key);
}
