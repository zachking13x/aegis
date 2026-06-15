using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Aegis.Core;

namespace Aegis.App.Views;

/// <summary>
/// TASK-C1: the chat conversation as a cockpit region (was a separate window). Binds to the
/// one ConversationController — same single state machine that drives the dashboard + HUD.
/// </summary>
public partial class ChatView : UserControl
{
    private readonly ObservableCollection<ChatMessage> _messages = [];
    private ConversationController? _controller;
    private ChatMessage? _streamingBubble;

    public ChatView()
    {
        InitializeComponent();
        LogList.ItemsSource = _messages;
    }

    public void Bind(ConversationController controller, decimal spendToday)
    {
        _controller = controller;
        controller.StateChanged += s => Dispatcher.InvokeAsync(() => OnState(s));
        controller.UserText += t => Dispatcher.InvokeAsync(() => AddMessage("user", t));
        controller.Heard += t => Dispatcher.InvokeAsync(() => AddMessage("user", $"🎤 {t}"));
        controller.AssistantDelta += d => Dispatcher.InvokeAsync(() => AppendDelta(d));
        controller.LocalReply += t => Dispatcher.InvokeAsync(() => AddMessage("local", t));
        controller.Error += t => Dispatcher.InvokeAsync(() => AddMessage("local", $"⚠ {t}"));
        controller.StatusLine += t => Dispatcher.InvokeAsync(() => StatusText.Text = t);
        controller.Proactive += t => Dispatcher.InvokeAsync(() => AddMessage("local", $"💡 {t}"));

        AddMessage("local", $"Online. Spend today ${spendToday:0.####}. Hold Ctrl+CapsLock to talk.");
    }

    public void FocusInput() => InputBox.Focus();

    private void OnState(AssistantState state)
    {
        StateText.Text = state.ToString().ToLowerInvariant();
        var idle = state == AssistantState.Idle;
        SendButton.IsEnabled = idle;
        if (idle) _streamingBubble = null;
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Submit(); }
    private void OnSendClick(object sender, RoutedEventArgs e) => Submit();
    private void OnStopClick(object sender, RoutedEventArgs e) => _controller?.CancelAll();
    private void OnSpeakToggled(object sender, RoutedEventArgs e)
    {
        if (_controller is not null) _controller.SpeakEnabled = SpeakToggle.IsChecked == true;
    }

    private void Submit()
    {
        if (_controller is null) return;
        var input = InputBox.Text.Trim();
        if (input.Length == 0 || _controller.State != AssistantState.Idle) return;
        InputBox.Clear();
        _ = _controller.SubmitTextAsync(input);
    }

    private void AppendDelta(string delta)
    {
        _streamingBubble ??= AddMessage("assistant", "");
        _streamingBubble.Text += delta;
        LogScroll.ScrollToEnd();
    }

    private ChatMessage AddMessage(string role, string text)
    {
        var message = new ChatMessage(role) { Text = text };
        _messages.Add(message);
        LogScroll.ScrollToEnd();
        return message;
    }
}
