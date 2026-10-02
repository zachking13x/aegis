using System.Windows;
using System.Windows.Controls;
using Aegis.Core;
using Aegis.Core.Audio;
using Aegis.Core.Secrets;
using Aegis.Core.Voice;

namespace Aegis.App.Views;

/// <summary>
/// TASK-V1: pick the TTS engine + voice, hear a sample, persist. The pipeline is already
/// engine-agnostic (ITtsEngine), so this swaps SwitchableTts's inner engine at runtime.
/// </summary>
public partial class VoiceView : UserControl
{
    private const string Sample = "Marvin online. This is how I'll sound.";
    private const string ElevenKeyName = "elevenlabs_api_key";

    private SwitchableTts? _tts;
    private ConversationController? _controller;
    private MicCapture? _mic;
    private Settings? _settings;
    private Action? _save;
    private bool _listenLoaded;
    private bool _micLoaded;

    public VoiceView()
    {
        InitializeComponent();
        DeckUi.TrackAll(TitleText, SubtitleText, DevicesTitle, VoiceTitle, ListenTitle, MicLabel, OutLabel,
            EngineLabel, PiperLabel, WindowsLabel, KeyLabel, VoiceIdLabel);
    }

    public void Bind(SwitchableTts tts, ConversationController controller, MicCapture mic, Settings settings, Action save)
    {
        _tts = tts; _controller = controller; _mic = mic; _settings = settings; _save = save;

        PopulateMics();
        PopulateOutputs();

        // VOICE-B: every installed Windows voice (WinRT), not just the two legacy desktop ones.
        var winVoices = Aegis.App.WinRtTts.AllVoiceNames();
        WindowsVoiceBox.ItemsSource = winVoices.Count > 0 ? winVoices : WindowsTts.InstalledVoices();
        WindowsVoiceBox.SelectedItem = settings.WindowsVoiceName;
        if (WindowsVoiceBox.SelectedItem is null && WindowsVoiceBox.Items.Count > 0)
            WindowsVoiceBox.SelectedIndex = 0;

        // VOICE-A: local neural (Piper) voices.
        var piper = Aegis.Core.Voice.PiperModels.Voices.Select(v => new PiperVoiceItem(v.Id, v.Label)).ToList();
        PiperVoiceBox.ItemsSource = piper;
        PiperVoiceBox.SelectedItem = piper.FirstOrDefault(v => v.Id == settings.PiperVoiceId) ?? piper.FirstOrDefault();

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

    // TASK-MIC1: list every input device (+ "system default"), select the saved one, switch live.
    private void PopulateMics()
    {
        _micLoaded = false;
        MicBox.Items.Clear();
        MicBox.Items.Add(new ComboBoxItem { Content = "System default (communications)", Tag = null });
        ComboBoxItem? toSelect = null;
        foreach (var (id, name) in MicCapture.ListDevices())
        {
            var item = new ComboBoxItem { Content = name, Tag = id };
            MicBox.Items.Add(item);
            if (id == _settings!.MicDeviceId) toSelect = item;
        }
        MicBox.SelectedItem = toSelect ?? MicBox.Items[0];
        _micLoaded = true;
    }

    private void OnMicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_micLoaded || _mic is null || _settings is null) return;
        var id = (MicBox.SelectedItem as ComboBoxItem)?.Tag as string;
        _settings.MicDeviceId = id;
        _save?.Invoke();
        _mic.SetDevice(id); // restarts capture if it was running — takes effect immediately
        MicHint.Text = "switched — wake word + commands now use this mic";
    }

    // Output/speaker picker: lists every render device (+ "system default"), select saved, apply live.
    private bool _outLoaded;
    private void PopulateOutputs()
    {
        _outLoaded = false;
        OutBox.Items.Clear();
        OutBox.Items.Add(new ComboBoxItem { Content = "System default", Tag = null });
        ComboBoxItem? toSelect = null;
        foreach (var (id, name) in Aegis.Core.Audio.AudioOutput.ListDevices())
        {
            var item = new ComboBoxItem { Content = name, Tag = id };
            OutBox.Items.Add(item);
            if (id == _settings!.OutputDeviceId) toSelect = item;
        }
        OutBox.SelectedItem = toSelect ?? OutBox.Items[0];
        _outLoaded = true;
    }

    private void OnOutputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_outLoaded || _settings is null) return;
        var id = (OutBox.SelectedItem as ComboBoxItem)?.Tag as string;
        _settings.OutputDeviceId = id;
        Aegis.Core.Audio.AudioOutput.DeviceId = id; // next spoken reply uses it
        _save?.Invoke();
        OutHint.Text = "switched — Marvin now speaks through this device";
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
        var e = SelectedEngine;
        PiperPanel.Visibility = e == "Piper" ? Visibility.Visible : Visibility.Collapsed;
        WindowsPanel.Visibility = e == "Windows" ? Visibility.Visible : Visibility.Collapsed;
        ElevenPanel.Visibility = e == "ElevenLabs" ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record PiperVoiceItem(string Id, string Label);

    // Build the selected engine (may download a Piper model on first use). null = couldn't (StatusText set).
    private async Task<ITtsEngine?> BuildSelectedAsync()
    {
        switch (SelectedEngine)
        {
            case "ElevenLabs":
                var key = ElevenKeyBox.Password;
                if (string.IsNullOrWhiteSpace(key)) key = SecretStore.Get(ElevenKeyName) ?? "";
                if (string.IsNullOrWhiteSpace(key)) { StatusText.Text = "Enter an ElevenLabs API key first."; return null; }
                return new ElevenLabsTts(key, ElevenVoiceBox.Text.Trim());
            case "Piper":
                return await BuildPiperAsync();
            default: // Windows (WinRT — all installed voices)
                return new Aegis.App.WinRtTts(WindowsVoiceBox.SelectedItem as string);
        }
    }

    private async Task<ITtsEngine?> BuildPiperAsync()
    {
        if (PiperVoiceBox.SelectedItem is not PiperVoiceItem item) { StatusText.Text = "Pick a neural voice."; return null; }
        try
        {
            if (!Aegis.Core.Voice.PiperModels.BinaryInstalled)
            { StatusText.Text = "downloading Piper (one time, ~20MB)…"; await Aegis.Core.Voice.PiperModels.EnsureBinaryAsync(); }
            if (!Aegis.Core.Voice.PiperModels.VoiceInstalled(item.Id))
            { StatusText.Text = $"downloading {item.Label} (~60MB)…"; await Aegis.Core.Voice.PiperModels.EnsureVoiceAsync(item.Id); }
            return new Aegis.Core.Voice.PiperTts(
                Aegis.Core.Voice.PiperModels.ExePath,
                Aegis.Core.Voice.PiperModels.ModelPath(item.Id),
                Aegis.Core.Voice.PiperModels.SampleRate(item.Id));
        }
        catch (Exception ex) { StatusText.Text = $"Piper download failed: {ex.Message}"; return null; }
    }

    private async void OnTest(object sender, RoutedEventArgs e)
    {
        var engine = await BuildSelectedAsync();
        if (engine is null) return; // StatusText already set
        StatusText.Text = "playing sample…";
        try
        {
            await engine.SpeakAsync(One(Sample), CancellationToken.None);
            StatusText.Text = "";
        }
        catch (Exception ex) { StatusText.Text = $"test failed: {ex.Message}"; }
        finally { (engine as IDisposable)?.Dispose(); }
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (_tts is null || _settings is null) return;

        switch (SelectedEngine)
        {
            case "ElevenLabs":
                var typedKey = ElevenKeyBox.Password;
                if (!string.IsNullOrWhiteSpace(typedKey)) SecretStore.Set(ElevenKeyName, typedKey);
                var key = string.IsNullOrWhiteSpace(typedKey) ? SecretStore.Get(ElevenKeyName) : typedKey;
                if (string.IsNullOrWhiteSpace(key)) { StatusText.Text = "Need an API key to use ElevenLabs."; return; }
                _settings.VoiceEngine = "ElevenLabs";
                _settings.ElevenLabsVoiceId = ElevenVoiceBox.Text.Trim();
                _settings.UsePremiumVoice = true;
                _tts.Use(new ElevenLabsTts(key!, _settings.ElevenLabsVoiceId));
                break;
            case "Piper":
                if (PiperVoiceBox.SelectedItem is not PiperVoiceItem pv) { StatusText.Text = "Pick a neural voice."; return; }
                var piper = await BuildPiperAsync();
                if (piper is null) return; // download failed, StatusText set
                _settings.VoiceEngine = "Piper";
                _settings.PiperVoiceId = pv.Id;
                _settings.UsePremiumVoice = false;
                _tts.Use(piper);
                break;
            default: // Windows
                var voice = WindowsVoiceBox.SelectedItem as string;
                _settings.VoiceEngine = "Windows";
                _settings.WindowsVoiceName = voice;
                _settings.UsePremiumVoice = false;
                _tts.Use(new Aegis.App.WinRtTts(voice));
                break;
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
