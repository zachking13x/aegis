using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Aegis.Core.Memory;
using Aegis.Core.Reminders;

namespace Aegis.App.Views;

/// <summary>
/// The "what does Marvin actually know about me?" screen — a single, honest, read-only view of everything
/// it has stored: remembered facts/preferences, name shortcuts, saved routines, lists, the week's schedule,
/// active reminders, and how much conversation history it's holding. This is a trust surface: you can see
/// exactly what's kept (all local) and it points at how to change or forget each kind. Reads straight from
/// the stores; Refresh() rebuilds it whenever the tab is shown. Styled with the Command Deck palette (DeckUi).
/// </summary>
public partial class KnowledgeView : UserControl
{
    private MemoryStore? _memory;
    private ReminderStore? _reminders;
    private ConversationStore? _conversation;

    public KnowledgeView()
    {
        InitializeComponent();
        DeckUi.TrackAll(TitleText, SubtitleText);
    }

    // Groups flow into two columns in order (A, B, A, B …) so the screen reads as a grid of cards.
    private int _placed;
    private void AddSection(UIElement card) => (_placed++ % 2 == 0 ? ColumnA : ColumnB).Children.Add(card);

    public void Bind(MemoryStore memory, ReminderStore reminders, ConversationStore conversation)
    {
        _memory = memory; _reminders = reminders; _conversation = conversation;
    }

    public void Refresh()
    {
        ColumnA.Children.Clear(); ColumnB.Children.Clear(); _placed = 0;
        if (_memory is null) return;

        // Lessons Marvin learned from your corrections (injected into every turn so it won't repeat them).
        var corrections = _memory.GetCorrections();
        Section("LESSONS LEARNED", "from correcting me — I won't repeat these",
            corrections.Select(c => ("•", c.Lesson)).ToList(),
            "Nothing yet. When you correct a mistake, I save the lesson so I don't make it again.");

        // Self-fixing log: turns Marvin struggled on and whether it recovered (a ✓ = a last-resort Claude
        // retry pulled it off and a lesson was saved so the local model won't need help next time).
        var issues = _memory.GetIssues(12);
        Section("SELF-FIXING LOG", "problems I hit — and whether I recovered",
            issues.Select(i => (
                (i.Resolved ? "✓ " : "• ") + (i.Request.Length > 0 ? Shorten(i.Request) : "(a turn)"),
                i.Failure)).ToList(),
            "Nothing logged. When a task trips me up, I record it here and try to learn the fix.");

        // Capability gaps: things Marvin had to say "can't do that yet" to — most-asked first, ✎ = fix plan drafted.
        var gaps = _memory.GetGaps(limit: 12);
        Section("CAN'T DO YET", "things you asked for that I don't have — say \"draft a fix\"",
            gaps.Select(g => (
                (g.Status == "proposed" ? "✎ " : "• ") + g.Capability + (g.Asks > 1 ? $" ×{g.Asks}" : ""),
                g.Proposal.Length > 0 ? Shorten(g.Proposal) : Shorten(g.Request))).ToList(),
            "Nothing missing. When you ask for something I can't do yet, I note it here and can draft the fix.");

        // Facts Marvin has remembered about you.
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

        // Skills it's taught itself — procedures it worked out and can reuse/adapt.
        var skills = _memory.AllSkills();
        Section("SKILLS I'VE LEARNED", "how-to procedures I reuse",
            skills.Take(12).Select(s => (s.Name, SkillLine(s))).ToList(),
            "None yet — as I work out how to do reusable tasks, I'll record and reuse the steps.");

        // Named lists (grocery / to-do / custom) with counts.
        var lists = _memory.GetListNames();
        Section("LISTS", "your named lists",
            lists.Select(l => (l.ToUpperInvariant(), $"{_memory.GetList(l).Count} item(s)")).ToList(),
            "No lists yet — \"add milk to my grocery list\".");

        // Documents Marvin has written for you (write_document) — click a row to reopen the file.
        DocumentsSection();

        // Background jobs Marvin is working on / recently finished ("keep working, ping me when done").
        var jobs = _memory.RecentJobs(12);
        Section("WORKING ON", "background jobs — running & recently finished",
            jobs.Select(j => (
                (j.Status == "running" ? "⏳ " : j.Status == "done" ? "✓ " : "• ") + j.Goal,
                j.Status == "running" ? "working…" : (j.Result.Length > 0 ? Shorten(j.Result) : j.Status))).ToList(),
            "Nothing running. Say \"research X and let me know when you're done\" and I'll work in the background.");

        // This week's schedule at a glance (details live on the SCHED tab).
        Section("SCHEDULE — NEXT 7 DAYS", "full view on the Calendar tab", ScheduleRows(),
            "Nothing scheduled. Tell me your week and it'll show here and on the Calendar tab.");

        // Active reminders that will fire.
        var pending = _reminders?.Pending() ?? [];
        Section("ACTIVE REMINDERS", "I'll alert you when these are due",
            pending.OrderBy(r => r.DueUtc)
                   .Select(r => (r.DueUtc.ToLocalTime().ToString("ddd MMM d, h:mm tt"), r.Text))
                   .ToList(),
            "No reminders set. \"Remind me to call the vet at 3pm.\"");

        // Notes / decisions / ideas.
        var records = _memory.RecentRecords(null, 8);
        Section("NOTES & DECISIONS", "say \"note that…\" or \"we decided…\"",
            records.Select(r => ($"[{r.Kind}] {r.Title}", r.Body.Length > 0 ? Shorten(r.Body) : r.Ts.ToLocalTime().ToString("MMM d"))).ToList(),
            "Nothing captured yet. I'll remember notes, decisions (with the why), and ideas.");

        // People & businesses.
        var contacts = _memory.AllContacts();
        Section("CONTACTS", "people & businesses I remember",
            contacts.Take(12).Select(c => (c.Name, ContactLine(c))).ToList(),
            "No contacts yet — \"remember my supplier Dana, she prefers email\".");

        // Today's wellness check-ins + streaks.
        var habits = _memory.DistinctHabits(30);
        Section("HEALTH & HABITS", "today's check-ins (tracker only)",
            habits.Select(h => (h.ToUpperInvariant(), HabitLine(h))).ToList(),
            "No check-ins tracked. \"Log a glass of water\", \"took my meds\".");

        // Bills + spending.
        Section("BILLS & SPENDING", "no banking — only what you enter", FinanceRows(),
            "No bills or expenses tracked. \"Track my Netflix subscription\", \"log $40 on groceries\".");

        // Trips.
        var trips = _memory.UpcomingTrips();
        Section("TRIPS", "upcoming trips + packing",
            trips.Select(t => (t.Name, TripLine(t))).ToList(),
            "No trips planned. \"Planning a trip to Denver March 3 to 7\".");

        // How much of our talk it's keeping.
        var turns = _conversation?.Count ?? 0;
        Section("CONVERSATION MEMORY", "searchable across restarts",
            new List<(string, string)> { ("ARCHIVED TURNS", turns == 0 ? "none yet" : $"{turns} turns of our chat") },
            "");
    }

    // Documents Marvin wrote (write_document logs each one). Unlike the other sections these rows are
    // clickable — the title is a hyperlink that shell-opens the file, so "pull up the doc you made me" works
    // straight from the KNOWS tab. Opening your own document is a plain read (no gate).
    private void DocumentsSection()
    {
        var docs = _memory!.RecentDocuments(20);
        var body = new StackPanel();
        if (docs.Count == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "Nothing yet — ask me to \"write a paper on …\", \"make a spreadsheet of …\" or \"write up notes on …\" and it'll show here to reopen.",
                Foreground = B("TextDimBrush"), FontSize = 14, FontStyle = FontStyles.Italic, TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            foreach (var d in docs)
            {
                var row = new TextBlock { FontSize = 15, Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap, Foreground = B("TextBrush") };
                var link = new Hyperlink(new Run(d.Title)) { Foreground = B("AccentBrush") };
                var path = d.Path; // capture for the closure
                link.Click += (_, _) => OpenDocument(path);
                row.Inlines.Add(link);
                var meta = d.Kind.Length > 0 ? $"   {d.Kind} · {d.Created.ToLocalTime():MMM d}" : $"   {d.Created.ToLocalTime():MMM d}";
                row.Inlines.Add(new Run(meta) { Foreground = B("TextDimBrush") });
                body.Children.Add(row);
            }
        }
        AddSection(DeckUi.Expander("DOCUMENTS I MADE", docs.Count, body, expanded: false, hint: "click one to open it"));
    }

    private static void OpenDocument(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path))
            {
                MessageBox.Show($"That file isn't there anymore:\n{path}", "Marvin", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show($"Couldn't open it: {ex.Message}", "Marvin", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static string Shorten(string s) => s.Length <= 70 ? s : s[..70] + "…";

    private static string ContactLine(MemoryStore.Contact c)
    {
        var bits = new List<string>();
        if (c.Role.Length > 0) bits.Add(c.Role);
        if (c.ContactMethod.Length > 0) bits.Add(c.ContactMethod);
        if (c.Dates.Length > 0) bits.Add(c.Dates);
        return bits.Count > 0 ? string.Join(" · ", bits) : "—";
    }

    private string HabitLine(string habit)
    {
        var total = _memory!.HabitTotalOn(habit);
        var streak = _memory.HabitStreak(habit);
        var t = total == Math.Floor(total) ? ((long)total).ToString() : total.ToString("0.#");
        return total > 0
            ? $"{t} today" + (streak > 1 ? $" · {streak}-day streak" : "")
            : (streak > 1 ? $"{streak}-day streak" : "none today");
    }

    private List<(string, string)> FinanceRows()
    {
        var rows = new List<(string, string)>();
        if (_memory is null) return rows;
        var bills = _memory.AllBills();
        if (bills.Count > 0)
        {
            var monthly = bills.Where(b => b.Cadence == "monthly").Sum(b => b.Amount);
            rows.Add(("BILLS", $"{bills.Count} tracked" + (monthly > 0 ? $" · ${monthly:0.##}/mo" : "")));
            var due = _memory.BillsDueWithin(14);
            if (due.Count > 0) rows.Add(("DUE SOON", string.Join(", ", due.Select(d => $"{d.Bill.Name} {d.Due:MMM d}"))));
        }
        var (total, byCat) = _memory.SpendingSummary(30);
        if (total > 0)
            rows.Add(("SPENT (30d)", $"${total:0.##}" + (byCat.Count > 0 ? $" · top: {byCat[0].Category} ${byCat[0].Amount:0.##}" : "")));
        return rows;
    }

    private static string TripLine(MemoryStore.Trip t)
    {
        var bits = new List<string>();
        if (t.Destination.Length > 0) bits.Add($"→ {t.Destination}");
        if (t.Start.Length > 0) bits.Add(DateTime.TryParse(t.Start, out var s) ? s.ToString("MMM d") : t.Start);
        return bits.Count > 0 ? string.Join(" ", bits) : "—";
    }

    private static string SkillLine(MemoryStore.Skill s)
    {
        var head = s.Steps.Replace('\n', ' ');
        if (head.Length > 70) head = head[..70] + "…";
        return s.Uses > 0 ? $"{head}  (used {s.Uses}×)" : head;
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

    // One collapsible group: a clickable header (title + count + hint) that expands to show the rows, so
    // the screen reads as tidy groups you click into — not one long flat list. Groups with content default
    // open; empty ones stay collapsed with a "nothing yet" hint inside.
    private void Section(string title, string hint, IReadOnlyList<(string Key, string Value)> rows, string emptyHint)
    {
        var body = new StackPanel();
        if (rows.Count == 0)
        {
            if (emptyHint.Length > 0)
                body.Children.Add(new TextBlock { Text = emptyHint, Foreground = B("TextDimBrush"), FontSize = 14, FontStyle = FontStyles.Italic, TextWrapping = TextWrapping.Wrap });
        }
        else
        {
            foreach (var (key, value) in rows)
            {
                var row = new TextBlock { FontSize = 15, Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap, Foreground = B("TextBrush") };
                row.Inlines.Add(new Run($"{key}:  ") { Foreground = B("AccentBrush") });
                row.Inlines.Add(new Run(value));
                body.Children.Add(row);
            }
        }

        AddSection(DeckUi.Expander(title, rows.Count, body, expanded: false, hint: hint.Length > 0 ? hint : null));
    }

    private static Brush B(string key) => DeckUi.B(key);
}
