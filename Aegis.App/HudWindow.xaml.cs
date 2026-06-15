using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Aegis.Core;

namespace Aegis.App;

/// <summary>
/// TASK-34/35: ambient overlay. A view of ConversationController state — never an
/// owner. Click-through + no-activate are non-negotiable (verify in a game).
/// </summary>
public partial class HudWindow : Window
{
    private readonly ConversationController _controller;
    private readonly Queue<float> _rmsHistory = new();
    private const int WavePoints = 32;

    public HudWindow(ConversationController controller, string corner)
    {
        _controller = controller;
        InitializeComponent();

        SourceInitialized += (_, _) => ApplyClickThroughStyles();
        Loaded += (_, _) =>
        {
            PositionAtCorner(corner);
            StartRingRotation();
        };

        // R5: controller events arrive on worker threads — marshal everything.
        controller.StateChanged += state => Dispatcher.InvokeAsync(() => OnState(state));
        controller.MicLevel += rms => Dispatcher.InvokeAsync(() => OnMicLevel(rms));
        controller.TtsAmplitude += amp => Dispatcher.InvokeAsync(() => OnAmplitude(amp));
        controller.Heard += text => Dispatcher.InvokeAsync(() => ShowTicker(text));
    }

    private void ApplyClickThroughStyles()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        // WS_EX_TRANSPARENT = click-through; WS_EX_NOACTIVATE = never steals focus mid-aim.
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    private void PositionAtCorner(string corner)
    {
        var area = SystemParameters.WorkArea;
        const double margin = 16;
        (Left, Top) = corner switch
        {
            "TopLeft" => (area.Left + margin, area.Top + margin),
            "TopRight" => (area.Right - Width - margin, area.Top + margin),
            "BottomLeft" => (area.Left + margin, area.Bottom - Height - margin),
            _ => (area.Right - Width - margin, area.Bottom - Height - margin), // BottomRight
        };
    }

    private void StartRingRotation()
    {
        // One continuous transform animation — composition-friendly, no layout (R7).
        RingRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(14)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    private void OnState(AssistantState state)
    {
        StopPulse();
        switch (state)
        {
            case AssistantState.Idle:
                Animate(Ring, OpacityProperty, 0.3);
                Animate(Wave, OpacityProperty, 0);
                Animate(Core, OpacityProperty, 0.5);
                OnAmplitude(0);
                break;
            case AssistantState.Listening:
                Animate(Ring, OpacityProperty, 0.95);
                Animate(Wave, OpacityProperty, 0.9);
                Animate(Core, OpacityProperty, 0.9);
                break;
            case AssistantState.Transcribing:
            case AssistantState.Thinking:
                Animate(Ring, OpacityProperty, 0.8);
                Animate(Wave, OpacityProperty, 0);
                StartPulse();
                break;
            case AssistantState.Speaking:
                Animate(Ring, OpacityProperty, 0.9);
                Animate(Wave, OpacityProperty, 0);
                break;
        }
    }

    private void OnMicLevel(float rms)
    {
        if (Wave.Opacity < 0.05) return;

        _rmsHistory.Enqueue(rms);
        while (_rmsHistory.Count > WavePoints) _rmsHistory.Dequeue();

        var points = new PointCollection();
        var values = _rmsHistory.ToArray();
        for (var i = 0; i < values.Length; i++)
        {
            var x = 20 + i * (90.0 / WavePoints);
            // alternate up/down around the midline for a waveform look
            var y = 65 + (i % 2 == 0 ? -1 : 1) * Math.Min(28, values[i] * 320);
            points.Add(new Point(x, y));
        }
        Wave.Points = points;
    }

    private void OnAmplitude(float amplitude)
    {
        Glow.Opacity = Math.Min(0.85, amplitude * 0.9);
        var scale = 1 + amplitude * 0.18;
        GlowScale.ScaleX = scale;
        GlowScale.ScaleY = scale;
    }

    private void ShowTicker(string text)
    {
        Ticker.Text = text;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.8))));
        TickerBorder.BeginAnimation(OpacityProperty, fade);
    }

    private void StartPulse()
    {
        var pulse = new DoubleAnimation(1, 1.07, TimeSpan.FromMilliseconds(550))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        RingScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        RingScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    private void StopPulse()
    {
        RingScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        RingScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        RingScale.ScaleX = 1;
        RingScale.ScaleY = 1;
    }

    private static void Animate(UIElement element, DependencyProperty property, double to) =>
        element.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(220)));

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x8000000;

    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hWnd, int index, int value);
}
