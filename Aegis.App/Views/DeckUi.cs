using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Aegis.App.Views;

/// <summary>Shared building blocks so every cockpit sub-view (Calendar, Files, Knowledge, Voice, Settings)
/// matches the Command Deck: its fixed palette, spaced-caps Bahnschrift labels over Sitka serif text, and
/// framed panels. The deck ignores the theme system, so these do too — one look across the whole cockpit.</summary>
internal static class DeckUi
{
    public static Brush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

    // ---- palette (same values as CommandDeckView / ChatView) ----
    public static readonly Brush Green = Frozen("#45D483");
    public static readonly Brush GreenBright = Frozen("#6FE39A");
    public static readonly Brush Amber = Frozen("#F0A042");
    public static readonly Brush Text = Frozen("#E4EEE7");
    public static readonly Brush Dim = Frozen("#93A89A");
    public static readonly Brush Faint = Frozen("#6E8577");
    public static readonly Brush TitleText = Frozen("#DCE8DF");
    public static readonly Brush Panel = Frozen("#09100C");
    public static readonly Brush Well = Frozen("#070D09");
    public static readonly Brush CardBorder = Frozen("#16281D");
    public static readonly Brush Line = Frozen("#14231A");
    public static readonly Brush ActiveBg = Frozen("#0D1D14");
    public static readonly Brush ActiveBorder = Frozen("#1F4630");

    public static readonly FontFamily Icons = new("Segoe MDL2 Assets");
    public static readonly FontFamily LabelFont = new("Bahnschrift");
    public static readonly FontFamily SerifFont = new("Sitka Text");

    /// <summary>The views were written against the theme's brush keys; map them onto the deck palette so the
    /// existing code reads the deck colours without a rewrite of every row builder.</summary>
    public static Brush B(string key) => key switch
    {
        "AccentBrush" => GreenBright,
        "TextBrush" => Text,
        "TextDimBrush" => Dim,
        "BgSurfaceBrush" => Panel,
        "BgRaisedBrush" => ActiveBg,
        _ => (Brush)Application.Current.FindResource(key),
    };

    // WPF TextBlock has no letter-spacing, so spaced caps are faked with thin spaces between letters.
    public static string Track(string s) => string.Join(' ', s.ToCharArray());

    public static TextBlock Label(string text, Brush? fg = null, double size = 11) =>
        new() { Text = Track(text.ToUpperInvariant()), Foreground = fg ?? Dim, FontFamily = LabelFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Applies spaced caps to XAML-declared labels (their Text is written plainly in the XAML).</summary>
    public static void TrackAll(params TextBlock[] blocks) { foreach (var tb in blocks) tb.Text = Track(tb.Text); }

    /// <summary>A collapsible section card: a clickable header (chevron + title + count [+ hint]) that
    /// shows/hides the body. Groups related rows so the screen isn't one long list.</summary>
    public static Border Expander(string title, int count, UIElement body, bool expanded = false, string? hint = null)
    {
        var chevron = new TextBlock
        {
            Text = expanded ? "" : "", FontFamily = Icons, FontSize = 11,
            Foreground = Green, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        };

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Label(title, TitleText, 11.5));
        if (count > 0)
            head.Children.Add(new Border
            {
                Background = ActiveBg, BorderBrush = ActiveBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = $"{count}", Foreground = GreenBright, FontFamily = LabelFont, FontSize = 11 },
            });

        var headerRow = new Grid { Cursor = Cursors.Hand, Background = Brushes.Transparent, MinHeight = 28 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(chevron, 0); Grid.SetColumn(head, 1);
        headerRow.Children.Add(chevron); headerRow.Children.Add(head);

        var stack = new StackPanel();
        stack.Children.Add(headerRow);
        if (!string.IsNullOrEmpty(hint))
            stack.Children.Add(new TextBlock { Text = hint, Foreground = Faint, FontFamily = SerifFont, FontSize = 13, FontStyle = FontStyles.Italic, Margin = new Thickness(23, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(body);

        body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (body is FrameworkElement fe) fe.Margin = new Thickness(23, expanded ? 10 : 0, 0, 0);

        var card = new Border
        {
            Background = Panel, BorderBrush = CardBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 12),
            Child = stack,
        };
        headerRow.MouseLeftButtonUp += (_, _) =>
        {
            var show = body.Visibility != Visibility.Visible;
            body.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = show ? "" : "";
            card.BorderBrush = show ? ActiveBorder : CardBorder;
            if (body is FrameworkElement f) f.Margin = new Thickness(23, show ? 10 : 0, 0, 0);
        };
        if (expanded) card.BorderBrush = ActiveBorder;
        return card;
    }

    /// <summary>A deck-styled flat button (optionally the green primary one) for code-built rows.</summary>
    public static Button Button(string text, bool primary = false, string? icon = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (icon is not null) content.Children.Add(new TextBlock { Text = icon, FontFamily = Icons, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = primary ? Frozen("#04130A") : GreenBright });
        content.Children.Add(new TextBlock { Text = text, FontFamily = SerifFont, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = primary ? Frozen("#04130A") : Text });
        var bd = new Border
        {
            Background = primary ? Green : Brushes.Transparent, BorderBrush = primary ? Green : ActiveBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 0, 16, 0), Height = 36, Child = content,
        };
        var tpl = new ControlTemplate(typeof(System.Windows.Controls.Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        var b = new System.Windows.Controls.Button { Content = bd, Template = tpl, Cursor = Cursors.Hand };
        b.MouseEnter += (_, _) => bd.BorderBrush = primary ? GreenBright : Green;
        b.MouseLeave += (_, _) => bd.BorderBrush = primary ? Green : ActiveBorder;
        return b;
    }
}
