using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Aegis.App;

/// <summary>
/// A one-click quick-controls flyout for Marvin's most-used toggles, so you don't have to dig through the tray's
/// right-click menu. Opened by a single left-click on the tray icon; positions itself by the tray and closes when
/// you click away (like a system flyout). Its own small window — it doesn't touch the cockpit.
/// </summary>
public sealed class ControlsWindow : Window
{
    public sealed record Toggle(string Name, Func<bool> Get, Action Do);
    public sealed record Act(string Name, Action Do);

    private static readonly Brush Bg = new SolidColorBrush(Color.FromRgb(0x0D, 0x11, 0x17));
    private static readonly Brush On = new SolidColorBrush(Color.FromRgb(0x1B, 0x3A, 0x2A));
    private static readonly Brush Off = new SolidColorBrush(Color.FromRgb(0x1A, 0x1F, 0x27));
    private static readonly Brush GreenBright = new SolidColorBrush(Color.FromRgb(0x5B, 0xF0, 0x9A));
    private static readonly Brush Text = new SolidColorBrush(Color.FromRgb(0xCF, 0xE9, 0xD8));
    private static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x82));

    private readonly List<(Toggle t, Button b)> _toggles = new();

    public ControlsWindow(IReadOnlyList<Toggle> toggles, IReadOnlyList<Act> actions)
    {
        Title = "Marvin — Controls";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Bg;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var border = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x3A, 0x33)), BorderThickness = new Thickness(1), Background = Bg };
        var stack = new StackPanel { Margin = new Thickness(12), MinWidth = 240 };
        stack.Children.Add(new TextBlock { Text = "Marvin", Foreground = GreenBright, FontFamily = new FontFamily("Bahnschrift, Segoe UI Semibold"), FontSize = 15, Margin = new Thickness(2, 0, 0, 10) });

        foreach (var t in toggles)
        {
            var b = MakeButton();
            b.Click += (_, _) => { try { t.Do(); } catch { } Refresh(); };
            _toggles.Add((t, b));
            stack.Children.Add(b);
        }
        if (actions.Count > 0)
        {
            stack.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(0x22, 0x2A, 0x25)), Margin = new Thickness(0, 8, 0, 8) });
            foreach (var a in actions)
            {
                var b = MakeButton();
                b.Content = a.Name; b.Foreground = Text; b.Background = Off;
                b.Click += (_, _) => { Close(); try { a.Do(); } catch { } };
                stack.Children.Add(b);
            }
        }
        border.Child = stack;
        Content = border;

        Loaded += (_, _) => { Refresh(); PositionByTray(); };
        Deactivated += (_, _) => { try { Close(); } catch { } }; // click away dismisses, like a flyout
    }

    private static Button MakeButton() => new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Padding = new Thickness(12, 9, 12, 9),
        Margin = new Thickness(0, 0, 0, 6),
        FontSize = 14,
        BorderThickness = new Thickness(0),
        Cursor = System.Windows.Input.Cursors.Hand,
    };

    private void Refresh()
    {
        foreach (var (t, b) in _toggles)
        {
            var on = false; try { on = t.Get(); } catch { }
            b.Content = $"{(on ? "●" : "○")}  {t.Name}";
            b.Background = on ? On : Off;
            b.Foreground = on ? GreenBright : Dim;
        }
    }

    // Sit just above the taskbar in the bottom-right, near the tray.
    private void PositionByTray()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth - 8;
        Top = wa.Bottom - ActualHeight - 8;
    }
}
