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

    public ThemeView() => InitializeComponent();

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

    private Border Card(Theme t, bool active)
    {
        var body = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
        body.Children.Add(new TextBlock
        {
            Text = t.Name.ToUpperInvariant(),
            Foreground = new SolidColorBrush(t.AccentPrimary),
            FontSize = 14, FontWeight = FontWeights.Bold, FontFamily = new FontFamily(t.Font),
        });
        body.Children.Add(new TextBlock
        {
            Text = t.Status, Foreground = new SolidColorBrush(t.TextDim),
            FontSize = 11, Margin = new Thickness(0, 3, 0, 10), FontFamily = new FontFamily(t.Font),
        });

        var swatches = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in new[] { t.AccentPrimary, t.AccentSecondary, t.Warning, t.TextBright })
            swatches.Children.Add(new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(c),
            });
        body.Children.Add(swatches);

        var card = new Border
        {
            Width = 230, Height = 116, Margin = new Thickness(0, 0, 14, 14), CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(t.BgSurface),
            BorderBrush = new SolidColorBrush(active ? t.AccentPrimary : t.BgRaised),
            BorderThickness = new Thickness(active ? 2 : 1),
            Cursor = Cursors.Hand,
            Child = body,
            ToolTip = active ? "Active theme" : $"Switch to {t.Name}",
        };
        if (active)
            card.Effect = new System.Windows.Media.Effects.DropShadowEffect
            { Color = t.Glow, ShadowDepth = 0, BlurRadius = 16, Opacity = 0.45 };

        card.MouseLeftButtonUp += (_, _) => { _apply?.Invoke(t.Id); Rebuild(); };
        return card;
    }
}
