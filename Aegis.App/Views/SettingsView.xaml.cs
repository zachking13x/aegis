using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Aegis.App.Theming;

namespace Aegis.App.Views;

/// <summary>
/// Settings: renders <see cref="App.GetSettingsControls"/> — switches, pick-one lists and action buttons — in
/// the Command Deck style, plus the theme gallery. The control list owns the behaviour, this owns the look, so
/// a control added there appears here without touching this file. Re-read every time the view is shown (and
/// after anything is changed) so states/choices are always current.
/// </summary>
public partial class SettingsView : UserControl
{
    private Func<IReadOnlyList<SettingsControl>>? _controls;
    private Func<string>? _activeTheme;
    private Action<string>? _applyTheme;
    private bool _building; // ignore SelectionChanged while a rebuild repopulates the combos

    public SettingsView()
    {
        InitializeComponent();
        DeckUi.TrackAll(TitleText, SubtitleText);
    }

    public void Bind(Func<IReadOnlyList<SettingsControl>> controls, Func<string> activeThemeId, Action<string> applyTheme)
    {
        _controls = controls; _activeTheme = activeThemeId; _applyTheme = applyTheme;
        Refresh();
    }

    public void Refresh()
    {
        if (_controls is null) return;
        _building = true;
        ColumnA.Children.Clear();
        ColumnB.Children.Clear();

        // group in the order the list declares them, then drop each group into the shorter column so the two
        // columns stay roughly even without hard-coding which group goes where
        var groups = _controls().GroupBy(c => c.Group).ToList();
        int rowsA = 0, rowsB = 0;
        void Place(UIElement card, int weight)
        {
            var toB = rowsB < rowsA;
            (toB ? ColumnB : ColumnA).Children.Add(card);
            if (toB) rowsB += weight; else rowsA += weight;
        }
        foreach (var g in groups)
        {
            var items = g.ToList();
            Place(GroupCard(g.Key, items), items.Count);
        }
        Place(ThemeCard(), 5); // the gallery rides along as one more group card so the page stays short
        _building = false;
    }

    // ---- one group = one card ----
    private Border GroupCard(string group, IReadOnlyList<SettingsControl> items)
    {
        var body = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(new TextBlock { Text = GroupIcon(group), FontFamily = DeckUi.Icons, Foreground = DeckUi.Green, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        head.Children.Add(DeckUi.Label(group, DeckUi.TitleText, 12.5));
        body.Children.Add(head);

        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0) body.Children.Add(new Border { Height = 1, Background = DeckUi.Line, Margin = new Thickness(0, 12, 0, 12) });
            body.Children.Add(items[i] switch
            {
                SettingsToggle t => ToggleRow(t),
                SettingsChoice c => ChoiceRow(c),
                SettingsAction a => ActionRow(a),
                _ => Labels(items[i].Name, items[i].Hint),
            });
        }

        return new Border
        {
            Background = DeckUi.Panel, BorderBrush = DeckUi.CardBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 18, 20, 18), Margin = new Thickness(0, 0, 12, 12),
            Child = body,
        };
    }

    private static string GroupIcon(string group) => group switch
    {
        "Voice" => "", "Display" => "", "Behavior" => "",
        "Phone" => "", "Data" => "", _ => "",
    };

    private static StackPanel Labels(string name, string? hint)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = name, Foreground = DeckUi.Text, FontFamily = DeckUi.SerifFont, FontSize = 15, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(hint))
            sp.Children.Add(new TextBlock { Text = hint, Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        return sp;
    }

    private Grid ToggleRow(SettingsToggle t)
    {
        var row = new Grid { MinHeight = 32 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labels = Labels(t.Name, t.Hint);
        labels.Margin = new Thickness(0, 0, 16, 0);
        var sw = new ToggleButton
        {
            Style = (Style)FindResource("DeckSwitch"), IsChecked = Safe(t.Get), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = t.Name,
        };
        // Some toggles do their real work asynchronously (the wake word downloads models on first enable), so
        // re-read every state afterwards rather than trusting the switch's own position.
        sw.Click += (_, _) => { Run(t.Toggle); Refresh(); };
        Grid.SetColumn(sw, 1);
        row.Children.Add(labels); row.Children.Add(sw);
        return row;
    }

    private StackPanel ChoiceRow(SettingsChoice c)
    {
        var sp = new StackPanel();
        sp.Children.Add(Labels(c.Name, c.Hint));
        var options = Safe(c.Options) ?? [];
        var combo = new ComboBox { Style = (Style)FindResource("DeckCombo"), Margin = new Thickness(0, 8, 0, 0) };
        foreach (var o in options) combo.Items.Add(new ComboBoxItem { Content = o.Label, Tag = o });
        combo.SelectedIndex = options.ToList().FindIndex(o => o.Selected);
        combo.SelectionChanged += (_, _) =>
        {
            if (_building || combo.SelectedItem is not ComboBoxItem { Tag: SettingsOption option }) return;
            Run(option.Choose);
            Refresh(); // a pick can change other rows (e.g. choosing a display moves the wall HUD)
        };
        sp.Children.Add(combo);
        return sp;
    }

    private StackPanel ActionRow(SettingsAction a)
    {
        var sp = new StackPanel();
        var button = new Button
        {
            Style = (Style)FindResource("DeckButton"), Content = a.Name, HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        button.Click += (_, _) => { Run(a.Invoke); Refresh(); };
        sp.Children.Add(button);
        if (!string.IsNullOrWhiteSpace(a.Hint))
            sp.Children.Add(new TextBlock { Text = a.Hint, Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0) });
        return sp;
    }

    // A control that throws must not take the whole panel down with it — say so in the header instead.
    private void Run(Action act)
    {
        try { act(); StatusText.Text = ""; }
        catch (Exception ex) { StatusText.Text = $"That didn't work: {ex.Message}"; }
    }

    private T? Safe<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) { StatusText.Text = $"Couldn't read a setting: {ex.Message}"; return default; }
    }

    // ---- appearance: one card holding the theme gallery (each tile previews its own palette) ----
    private WrapPanel? _gallery;

    private Border ThemeCard()
    {
        var body = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        head.Children.Add(new TextBlock { Text = "", FontFamily = DeckUi.Icons, Foreground = DeckUi.Green, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        head.Children.Add(DeckUi.Label("Theme", DeckUi.TitleText, 12.5));
        body.Children.Add(head);
        body.Children.Add(new TextBlock
        {
            Text = "Colours the status pill, pop-ups, the wall HUD and your phone's accent. Applies instantly and is saved. The Command Deck itself keeps its green look.",
            Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(27, 0, 0, 14),
        });
        _gallery = new WrapPanel();
        body.Children.Add(_gallery);
        BuildGallery();
        return new Border
        {
            Background = DeckUi.Panel, BorderBrush = DeckUi.CardBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 18, 20, 8), Margin = new Thickness(0, 0, 12, 12),
            Child = body,
        };
    }

    private void BuildGallery()
    {
        if (_activeTheme is null || _gallery is null) return;
        _gallery.Children.Clear();
        var active = Safe(_activeTheme);
        foreach (var t in Themes.All) _gallery.Children.Add(ThemeTile(t, t.Id == active));
    }

    private Border ThemeTile(Theme t, bool active)
    {
        var body = new StackPanel();
        var head = new Grid();
        head.Children.Add(DeckUi.Label(t.Name, new SolidColorBrush(t.AccentPrimary), 12.5));
        if (active)
            head.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right, Background = DeckUi.ActiveBg, BorderBrush = DeckUi.ActiveBorder,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2),
                Child = DeckUi.Label("ACTIVE", DeckUi.GreenBright, 9.5),
            });
        body.Children.Add(head);
        body.Children.Add(new TextBlock
        {
            Text = t.Status, Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 13.5,
            Margin = new Thickness(0, 4, 0, 14), TextTrimming = TextTrimming.CharacterEllipsis,
        });

        // the palette as one strip: background, surface, then the accents
        var strip = new Grid { Height = 14 };
        var colours = new[] { t.BgBase, t.BgSurface, t.AccentPrimary, t.AccentSecondary, t.Warning, t.TextBright };
        for (var i = 0; i < colours.Length; i++)
        {
            strip.ColumnDefinitions.Add(new ColumnDefinition());
            var sw = new Border { Background = new SolidColorBrush(colours[i]) };
            if (i == 0) sw.CornerRadius = new CornerRadius(7, 0, 0, 7);
            if (i == colours.Length - 1) sw.CornerRadius = new CornerRadius(0, 7, 7, 0);
            Grid.SetColumn(sw, i);
            strip.Children.Add(sw);
        }
        body.Children.Add(new Border { BorderBrush = DeckUi.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = strip });

        var rest = active ? DeckUi.Green : DeckUi.CardBorder;
        var card = new Border
        {
            Width = 232, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 14),
            Background = active ? DeckUi.ActiveBg : DeckUi.Well, BorderBrush = rest, BorderThickness = new Thickness(active ? 1.5 : 1),
            Cursor = Cursors.Hand, Child = body, ToolTip = active ? "Active theme" : $"Switch to {t.Name}",
        };
        card.MouseEnter += (_, _) => { if (!active) card.BorderBrush = DeckUi.ActiveBorder; };
        card.MouseLeave += (_, _) => card.BorderBrush = rest;
        card.MouseLeftButtonUp += (_, _) => { if (_applyTheme is { } apply) Run(() => apply(t.Id)); BuildGallery(); };
        return card;
    }
}
