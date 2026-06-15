using System.Windows;
using System.Windows.Controls;
using Aegis.Core;
using Aegis.Core.Secrets;
using Aegis.Core.Voice;

namespace Aegis.App.Views;

/// <summary>
/// TASK-V1: pick the TTS engine + voice, hear a sample, persist. The pipeline is already
/// engine-agnostic (ITtsEngine), so this swaps SwitchableTts's inner engine at runtime.
/// </summary>
public partial class VoiceView : UserControl
{
    private const string Sample = "AEGIS online. This is how I'll sound.";
    private const string ElevenKeyName = "elevenlabs_api_key";

    private SwitchableTts? _tts;
    private ConversationController? _controller;
    private Settings? _settings;
    private Action? _save;
    private bool _listenLoaded;

    public VoiceView() => InitializeComponent();

    public void Bind(SwitchableTts tts, ConversationController controller, Settings settings, Action save)
    {
        _tts = tts; _controller = controller; _settings = settings; _save = save;

        WindowsVoiceBox.ItemsSource = WindowsTts.InstalledVoices();
        WindowsVoiceBox.SelectedItem = settings.WindowsVoiceName;
        if (WindowsVoiceBox.SelectedItem is null && WindowsVoiceBox.Items.Count > 0)
            WindowsVoiceBox.SelectedIndex = 0;

        ElevenVoiceBox.Text = settings.ElevenLabsVoiceId;
        ElevenKeyHint.Text = string.IsNullOrWhiteSpace(SecretStore.Get(ElevenKeyName))
            ? "No key saved yet." : "A key is saved — leave blank to keep it.";

        SelectEngine(settings.VoiceEngine);

        // TASK-L1/L2 sliders — set values before enabling the live handler.
        _listenLoaded = false;
        WakeSlider.Value = Math.Clamp(settings.WakeThreshold, WakeSlider.Minimum, WakeSlider.Maximum);
        SilenceSlider.Value = Math.Clamp(settings.ListenSilenceMs, SilenceSlider.Minimum, SilenceSlider.Maximum);
        MaxSlider.Value = Math.Clamp(settings.ListenMaxSeconds, MaxSlider.Minimum, MaxSlider.Maximum);
        UpdateListenLabels();
        _listenLoaded = true;
    }

    private void UpdateListenLabels()
    {
        WakeValText.Text = $"thr {WakeSlider.Value:0.00}";
        SilenceValText.Text = $"{SilenceSlider.Value:0} ms";
        MaxValText.Text = $"{MaxSlider.Value:0} s";
    }

    private void OnListenChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_listenLoaded || _controller is null || _settings is null) return;
        UpdateListenLabels();

        _controller.WakeThreshold = (float)WakeSlider.Value;
        _controller.SilenceTolerance = TimeSpan.FromMilliseconds(SilenceSlider.Value);
        _controller.MaxListen = TimeSpan.FromSeconds(MaxSlider.Value);

        _settings.WakeThreshold = WakeSlider.Value;
        _settings.ListenSilenceMs = (int)SilenceSlider.Value;
        _settings.ListenMaxSeconds = MaxSlider.Value;
        _save?.Invoke();
    }

    private void SelectEngine(string engine)
    {
        foreach (ComboBoxItem item in EngineBox.Items)
            if ((string)item.Tag == engine) { EngineBox.SelectedItem = item; break; }
        if (EngineBox.SelectedItem is null) EngineBox.SelectedIndex = 0;
        UpdatePanels();
    }

    private string SelectedEngine => (EngineBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Windows";

    private void OnEngineChanged(object sender, SelectionChangedEventArgs e) => UpdatePanels();

    private void UpdatePanels()
    {
        if (WindowsPanel is null) return; // during init
        var eleven = SelectedEngine == "ElevenLabs";
        WindowsPanel.Visibility = eleven ? Visibility.Collapsed : Visibility.Visible;
        ElevenPanel.Visibility = eleven ? Visibility.Visible : Visibility.Collapsed;
    }

    // Build the engine described by the current selection (without touching the live one).
    private ITtsEngine? BuildSelected(out string error)
    {
        error = "";
        if (SelectedEngine == "ElevenLabs")
        {
            var key = ElevenKeyBox.Password;
            if (string.IsNullOrWhiteSpace(key)) key = SecretStore.Get(ElevenKeyName) ?? "";
            if (string.IsNullOrWhiteSpace(key)) { error = "Enter an ElevenLabs API key first."; return null; }
            return new ElevenLabsTts(key, ElevenVoiceBox.Text.Trim());
        }
        return new WindowsTts(WindowsVoiceBox.SelectedItem as string);
    }

    private async void OnTest(object sender, RoutedEventArgs e)
    {
        var engine = BuildSelected(out var error);
        if (engine is null) { StatusText.Text = error; return; }
        StatusText.Text = "playing sample…";
        try
        {
            await engine.SpeakAsync(One(Sample), CancellationToken.None);
            StatusText.Text = "";
        }
        catch (Exception ex) { StatusText.Text = $"test failed: {ex.Message}"; }
        finally { (engine as IDisposable)?.Dispose(); }
    }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        if (_tts is null || _settings is null) return;

        if (SelectedEngine == "ElevenLabs")
        {
            var typedKey = ElevenKeyBox.Password;
            if (!string.IsNullOrWhiteSpace(typedKey)) SecretStore.Set(ElevenKeyName, typedKey);
            var key = string.IsNullOrWhiteSpace(typedKey) ? SecretStore.Get(ElevenKeyName) : typedKey;
            if (string.IsNullOrWhiteSpace(key)) { StatusText.Text = "Need an API key to use ElevenLabs."; return; }

            _settings.VoiceEngine = "ElevenLabs";
            _settings.ElevenLabsVoiceId = ElevenVoiceBox.Text.Trim();
            _settings.UsePremiumVoice = true;
            _tts.Use(new ElevenLabsTts(key!, _settings.ElevenLabsVoiceId));
        }
        else
        {
            var voice = WindowsVoiceBox.SelectedItem as string;
            _settings.VoiceEngine = "Windows";
            _settings.WindowsVoiceName = voice;
            _settings.UsePremiumVoice = false;
            _tts.Use(new WindowsTts(voice));
        }

        _save?.Invoke();
        ElevenKeyBox.Clear();
        ElevenKeyHint.Text = string.IsNullOrWhiteSpace(SecretStore.Get(ElevenKeyName))
            ? "No key saved yet." : "A key is saved — leave blank to keep it.";
        StatusText.Text = "saved ✓";
    }

    private static async IAsyncEnumerable<string> One(string s)
    {
        yield return s;
        await Task.CompletedTask;
    }
}
