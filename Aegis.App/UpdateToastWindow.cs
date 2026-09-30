using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Aegis.App.Theming;

namespace Aegis.App;

/// <summary>
/// A subtle, themed "updates are ready" popup in the bottom-right corner. Never steals focus
/// (WS_EX_NOACTIVATE tool window, like the status pill), fades in, and auto-fades after a while if ignored —
/// so it's a gentle nudge, not a modal interruption. It only ASKS: Update now / Tonight / Not now (+ a hand-off
/// to Windows Update when the OS has updates). The actual install is driven by the callbacks, gated upstream.
/// Visuals read from the active theme so it matches the cockpit.
/// </summary>
public sealed class UpdateToastWindow : Window
{
    private readonly DispatcherTimerLike _autoClose;
    private bool _acted;

    public UpdateToastWindow(Theme t, string headline, string detail, int windowsUpdates,
        Action onUpdateNow, Action onTonight, Action onDismiss, Action onOpenWindowsUpdate)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;

        Color Fg = t.TextBright, Dim = t.TextDim, Accent = t.AccentPrimary, Surface = t.BgRaised;

        var panel = new StackPanel { Margin = new Thickness(16, 13, 16, 13), MaxWidth = 360 };

        panel.Children.Add(new TextBlock
        {
            Text = "⟳  " + headline,
            FontFamily = new FontFamily(t.Font),
            FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Accent),
            Margin = new Thickness(0, 0, 0, 4),
        });
        panel.Children.Add(new TextBlock
        {
            Text = detail,
            FontFamily = new FontFamily(t.Font), FontSize = 12,
            Foreground = new SolidColorBrush(Fg), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Btn("Update now", filled: true, Accent, Surface, Fg, () => Act(onUpdateNow)));
        buttons.Children.Add(Btn("Tonight", filled: false, Accent, Surface, Dim, () => Act(onTonight)));
        buttons.Children.Add(Btn("Not now", filled: false, Accent, Surface, Dim, () => Act(onDismiss)));
        panel.Children.Add(buttons);

        if (windowsUpdates > 0)
        {
            var wu = Btn($"Open Windows Update ({windowsUpdates}) ›", filled: false, Accent, Surface, Dim,
                () => Act(onOpenWindowsUpdate));
            wu.Margin = new Thickness(0, 8, 0, 0);
            wu.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(wu);
        }

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, Surface.R, Surface.G, Surface.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, Accent.R, Accent.G, Accent.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            { Color = Accent, BlurRadius = 22, ShadowDepth = 0, Opacity = 0.35 },
            Child = panel,
        };

        // On close (a real user action elsewhere counts as "acted"), treat an un-acted close as a dismiss.
        Action dismiss = onDismiss;
        Closed += (_, _) => { if (!_acted) { try { dismiss(); } catch { } } };

        SourceInitialized += (_, _) => ApplyNoActivate();
        Loaded += (_, _) => { PositionBottomRight(); FadeIn(); };

        // Auto-fade after 30s if ignored (phone push + the next check still cover it).
        _autoClose = new DispatcherTimerLike(TimeSpan.FromSeconds(30), () => { if (!_acted) FadeOutAndClose(); });
    }

    private void Act(Action a)
    {
        if (_acted) return;
        _acted = true;
        _autoClose.Stop();
        try { a(); } catch { }
        FadeOutAndClose();
    }

    private static Button Btn(string text, bool filled, Color accent, Color surface, Color fg, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(11, 5, 11, 5),
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand,
            Foreground = new SolidColorBrush(filled ? surface : fg),
            Background = new SolidColorBrush(filled
                ? accent
                : Color.FromArgb(0x22, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(filled ? (byte)0xFF : (byte)0x55, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1),
        };
        // Rounded corners via a control template tweak is heavy in code; the flat button reads fine on the card.
        b.Click += (_, _) => onClick();
        return b;
    }

    private void PositionBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 18;
        Top = area.Bottom - ActualHeight - 18;
    }

    private void FadeIn()
    {
        Opacity = 0;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
    }

    private void FadeOutAndClose()
    {
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(220));
        fade.Completed += (_, _) => { try { Close(); } catch { } };
        BeginAnimation(OpacityProperty, fade);
    }

    private void ApplyNoActivate()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x8000000;
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hWnd, int index, int value);

    // Tiny DispatcherTimer wrapper so the field is readonly + self-starting.
    private sealed class DispatcherTimerLike
    {
        private readonly System.Windows.Threading.DispatcherTimer _t;
        public DispatcherTimerLike(TimeSpan interval, Action tick)
        {
            _t = new System.Windows.Threading.DispatcherTimer { Interval = interval };
            _t.Tick += (_, _) => { _t.Stop(); tick(); };
            _t.Start();
        }
        public void Stop() => _t.Stop();
    }
}
