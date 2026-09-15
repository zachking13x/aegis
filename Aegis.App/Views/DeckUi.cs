using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Aegis.App.Views;

/// <summary>Shared building blocks for the cockpit sub-views so they read as grouped, tidy panels (not flat
/// lists): a collapsible "expander" card and the green palette accessors.</summary>
internal static class DeckUi
{
    public static Brush B(string key) => (Brush)Application.Current.FindResource(key);
    public static Brush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    public static readonly Brush CardBorder = Frozen("#15281C");
    public static readonly FontFamily Icons = new("Segoe MDL2 Assets");

    /// <summary>A collapsible section card: a clickable header (chevron + title + count [+ hint]) that
    /// shows/hides the body. Groups related rows so the screen isn't one long list.</summary>
    public static Border Expander(string title, int count, UIElement body, bool expanded = false, string? hint = null)
    {
        var chevron = new TextBlock
        {
            Text = expanded ? "" : "", FontFamily = Icons, FontSize = 11,
            Foreground = B("AccentBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
        };

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = title, Foreground = B("AccentBrush"), FontSize = 12.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = count > 0 ? $"  {count}" : "", Foreground = B("TextDimBrush"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        if (!string.IsNullOrEmpty(hint))
            head.Children.Add(new TextBlock { Text = $"   {hint}", Foreground = B("TextDimBrush"), FontSize = 11, FontStyle = FontStyles.Italic, VerticalAlignment = VerticalAlignment.Center });

        var headerRow = new Grid { Cursor = Cursors.Hand, Background = Brushes.Transparent };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(chevron, 0); Grid.SetColumn(head, 1);
        headerRow.Children.Add(chevron); headerRow.Children.Add(head);

        body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (body is FrameworkElement fe && expanded) fe.Margin = new Thickness(0, 10, 0, 0);

        headerRow.MouseLeftButtonUp += (_, _) =>
        {
            var show = body.Visibility != Visibility.Visible;
            body.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = show ? "" : "";
            if (body is FrameworkElement f) f.Margin = new Thickness(0, show ? 10 : 0, 0, 0);
        };

        var stack = new StackPanel();
        stack.Children.Add(headerRow);
        stack.Children.Add(body);

        return new Border
        {
            Background = B("BgSurfaceBrush"), BorderBrush = CardBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10),
            Child = stack,
        };
    }
}
