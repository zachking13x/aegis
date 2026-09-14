using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Aegis.App.Theming;
using Aegis.Core;

namespace Aegis.App;

/// <summary>
/// Always-on status pill: a tiny, draggable, always-on-top badge that shows AEGIS's state
/// (idle / listening / thinking / speaking) so you know whether it's hearing or talking WITHOUT the
/// full cockpit open. Independent of the game overlay (that one only shows over fullscreen games) — this
/// floats over your normal desktop on any monitor. Never steals focus (WS_EX_NOACTIVATE); drag to move,
/// right-click to hide. A pure VIEW of ConversationController state — never an owner.
/// </summary>
public partial class StatusOverlayWindow : Window
{
    private readonly Settings _settings;
    private readonly Action _save;
    private readonly Action _onUserHide;

    // State colours, refreshed from the active theme.
    private Color _listening = Color.FromRgb(0x00, 0xD4, 0xFF);
    private Color _thinking = Color.FromRgb(0x00, 0xD4, 0xFF);
    private Color _speaking = Color.FromRgb(0x00, 0xD4, 0xFF);
    private Color _idle = Color.FromRgb(0x6A, 0x73, 0x7D);
    private AssistantState _state = AssistantState.Idle;

    public StatusOverlayWindow(ConversationController controller, Settings settings, Action save, Action onUserHide)
    {
        _settings = settings;
        _save = save;
        _onUserHide = onUserHide;
        InitializeComponent();

        SourceInitialized += (_, _) => ApplyNoActivate();
        Loaded += (_, _) => RestorePosition();

        // Controller events arrive on worker threads — marshal to the UI thread.
        controller.StateChanged += s => Dispatcher.InvokeAsync(() => OnState(s));
        controller.MicLevel += rms => Dispatcher.InvokeAsync(() => OnMicLevel(rms));
        controller.TtsAmplitude += amp => Dispatcher.InvokeAsync(() => OnAmplitude(amp));

        OnState(AssistantState.Idle);
    }

    // Recolour the pill to the active theme. Listening = accent, thinking = secondary, speaking = glow.
    public void ApplyTheme(Theme t)
    {
        _listening = t.AccentPrimary;
        _thinking = t.AccentSecondary;
        _speaking = t.Glow;
        _idle = t.TextDim;
        Pill.Background = new SolidColorBrush(Color.FromArgb(0xE6, t.BgSurface.R, t.BgSurface.G, t.BgSurface.B));
        Pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, t.AccentPrimary.R, t.AccentPrimary.G, t.AccentPrimary.B));
        OnState(_state); // re-apply current state with the new palette
    }

    private void OnState(AssistantState state)
    {
        _state = state;
        StopPulse();
        DotGlow.BeginAnimation(OpacityProperty, null);
        switch (state)
        {
            case AssistantState.Idle:
                SetDot(_idle, glow: 0);
                Label.Text = "Idle";
                Pill.Opacity = 0.6;
                break;
            case AssistantState.Listening:
                SetDot(_listening, glow: 0.25);
                Label.Text = "Listening";
                Pill.Opacity = 1.0;
                break;
            case AssistantState.Transcribing:
                SetDot(_listening, glow: 0.2);
                Label.Text = "Hearing…";
                Pill.Opacity = 1.0;
                break;
            case AssistantState.Thinking:
                SetDot(_thinking, glow: 0.2);
                Label.Text = "Thinking…";
                Pill.Opacity = 1.0;
                StartPulse();
                break;
            case AssistantState.Speaking:
                SetDot(_speaking, glow: 0.4);
                Label.Text = "Speaking";
                Pill.Opacity = 1.0;
                break;
        }
    }

    private void SetDot(Color c, double glow)
    {
        Dot.Fill = new SolidColorBrush(c);
        DotGlow.Fill = new SolidColorBrush(c);
        DotGlow.Opacity = glow;
        PillShadow.Color = c;
        PillShadow.Opacity = _state == AssistantState.Idle ? 0 : 0.45;
        DotScale.ScaleX = DotScale.ScaleY = 1;
    }

    // Listening: the dot breathes with mic level so you can see it's actually hearing you.
    private void OnMicLevel(float rms)
    {
        if (_state is not (AssistantState.Listening or AssistantState.Transcribing)) return;
        var scale = 1 + Math.Min(0.6, rms * 6);
        DotScale.ScaleX = DotScale.ScaleY = scale;
        DotGlow.Opacity = Math.Min(0.6, 0.2 + rms * 4);
        DotGlowScale.ScaleX = DotGlowScale.ScaleY = 1 + Math.Min(1.0, rms * 8);
    }

    // Speaking: the glow halo pulses with TTS amplitude.
    private void OnAmplitude(float amplitude)
    {
        if (_state != AssistantState.Speaking) return;
        DotGlow.Opacity = Math.Min(0.8, 0.3 + amplitude * 0.9);
        var scale = 1 + amplitude * 1.2;
        DotGlowScale.ScaleX = DotGlowScale.ScaleY = scale;
    }

    private void StartPulse()
    {
        var pulse = new DoubleAnimation(0.15, 0.5, TimeSpan.FromMilliseconds(650))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        DotGlow.BeginAnimation(OpacityProperty, pulse);
    }

    private void StopPulse()
    {
        DotGlow.BeginAnimation(OpacityProperty, null);
        DotScale.ScaleX = DotScale.ScaleY = 1;
        DotGlowScale.ScaleX = DotGlowScale.ScaleY = 1;
    }

    // ---- positioning ----

    private void RestorePosition()
    {
        var area = SystemParameters.WorkArea;
        if (_settings.StatusOverlayX is double x && _settings.StatusOverlayY is double y
            && IsOnScreen(x, y))
        {
            Left = x;
            Top = y;
        }
        else
        {
            // Default: top-centre of the primary work area.
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Top + 12;
        }
    }

    // Only restore a saved spot if it's still within a connected display (monitors can change).
    private static bool IsOnScreen(double x, double y)
    {
        foreach (var s in System.Windows.Forms.Screen.AllScreens)
        {
            var b = s.Bounds;
            if (x >= b.Left - 50 && x <= b.Right - 20 && y >= b.Top - 10 && y <= b.Bottom - 20)
                return true;
        }
        return false;
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        try { DragMove(); } catch { /* not a real drag (already released) */ }
        _settings.StatusOverlayX = Left;
        _settings.StatusOverlayY = Top;
        _save();
    }

    private void OnHideRequested(object sender, MouseButtonEventArgs e) => _onUserHide();

    // Never take foreground focus — clicking/dragging the pill must not pull focus out of a game or editor.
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
}
