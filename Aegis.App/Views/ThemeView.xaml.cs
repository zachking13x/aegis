using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aegis.App.Theming;

namespace Aegis.App.Views;

/// <summary>
/// TASK-THEME0 picker: a gallery of theme cards (each previews its own palette). Clicking one applies
/// it live and persists it (via the injected callback), then re-highlights the active card.
/// </summary>
public partial class ThemeView : UserControl
{
    private Func<string>? _activeId;
    private Action<string>? _apply;

    public ThemeView()
    {
        InitializeComponent();
        DeckUi.TrackAll(TitleText, SubtitleText, ThemeTitle);
    }

    public void Bind(Func<string> activeId, Action<string> apply)
    {
        _activeId = activeId;
        _apply = apply;
        Rebuild();
    }

    private void Rebuild()
    {
        if (_activeId is null) return;
        Gallery.Children.Clear();
        foreach (var t in Themes.All)
            Gallery.Children.Add(Card(t, t.Id == _activeId()));
    }

    // A deck-framed card previewing the theme's own palette: name in its accent, a swatch strip, and an
    // ACTIVE chip on the current one.
    private Border Card(Theme t, bool active)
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
            Width = 250, Margin = new Thickness(0, 0, 12, 12), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 14, 16, 16),
            Background = active ? DeckUi.ActiveBg : DeckUi.Panel, BorderBrush = rest, BorderThickness = new Thickness(active ? 1.5 : 1),
            Cursor = Cursors.Hand, Child = body, ToolTip = active ? "Active theme" : $"Switch to {t.Name}",
        };
        card.MouseEnter += (_, _) => { if (!active) card.BorderBrush = DeckUi.ActiveBorder; };
        card.MouseLeave += (_, _) => card.BorderBrush = rest;
        card.MouseLeftButtonUp += (_, _) => { _apply?.Invoke(t.Id); Rebuild(); };
        return card;
    }
}
