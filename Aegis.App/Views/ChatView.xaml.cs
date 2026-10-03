using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Aegis.Core;
using Aegis.Core.Api;
using Aegis.Core.Diag;
using Aegis.Core.Memory;

namespace Aegis.App.Views;

/// <summary>
/// TASK-C1: the chat conversation as a cockpit region (was a separate window). Binds to the
/// one ConversationController — same single state machine that drives the dashboard + HUD.
/// Styled to match the Command Deck: framed conversation panel + a session rail. Each reply is one
/// "turn" row; receipts for tool calls that changed something attach under the reply they belong to.
/// </summary>
public partial class ChatView : UserControl
{
    private static readonly Brush Green = Frozen("#45D483");
    private static readonly Brush GreenBright = Frozen("#6FE39A");
    private static readonly Brush Amber = Frozen("#F0A042");
    private static readonly Brush Text = Frozen("#E4EEE7");
    private static readonly Brush UserText = Frozen("#EEF6F0");
    private static readonly Brush Dim = Frozen("#93A89A");
    private static readonly Brush Panel = Frozen("#070D09");
    private static readonly Brush Line = Frozen("#14231A");
    private static readonly FontFamily LabelFont = new("Bahnschrift");
    private static readonly FontFamily Icons = new("Segoe MDL2 Assets");

    private static SolidColorBrush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    private static string Track(string s) => string.Join('\u2009', s.ToCharArray()); // spaced caps (no WPF letter-spacing)
    private static TextBlock Label(string text, Brush fg, double size = 11) => new() { Text = Track(text), Foreground = fg, FontFamily = LabelFont, FontSize = size };

    private ConversationController? _controller;
    private UsageLogger? _usage;
    private DiagnosticsStore? _diag;

    // The reply being built. A turn is CLOSED by the next user message as well as by going Idle — the phone
    // path never changes state, so closing only on Idle glued the next reply onto the previous bubble.
    private Turn? _turn;
    private sealed record Turn(StackPanel Column, Border Bubble, TextBlock Body);

    private static readonly string[] Suggestions =
    {
        "What's on my calendar this weekend?",
        "What's taking up space on my C: drive?",
        "What's the weather tomorrow?",
    };

    public ChatView()
    {
        InitializeComponent();
        WakePhraseText.Text = $"“{Aegis.Core.Activation.OpenWakeWordModels.Phrase}”"; // custom model when trained
        // A screenshot of a rota/itinerary can be pasted or dropped straight in: it's saved locally and handed
        // to the same turn a typed command would run, so the events come back for approval before anything is
        // written to the schedule.
        InputBox.PreviewKeyDown += OnInputPreviewKey;
        AllowDrop = true;
        Drop += OnDropFiles;
        DragOver += (_, e) => { e.Effects = HasImage(e.Data) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        foreach (var tb in new[] { TitleText, StateText, TodayTitle, VoiceTitle, TryTitle }) tb.Text = Track(tb.Text);
        DateText.Text = Track($"// {DateTime.Now:dddd · MMM d}".ToUpperInvariant());
        foreach (var s in Suggestions) SuggestionList.Children.Add(SuggestionButton(s));
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshStats(); };
    }

    public void Bind(ConversationController controller, UsageLogger usage, DiagnosticsStore diag, ConversationStore conversation)
    {
        _controller = controller; _usage = usage; _diag = diag;
        // Open on the recent conversation (it persists across restarts) instead of an empty panel.
        foreach (var e in conversation.LoadRecent(12))
        {
            if (e.Role == "user") AddUser(e.Text, null);
            else { AppendDelta(e.Text); _turn = null; }
        }
        controller.StateChanged += s => Dispatcher.InvokeAsync(() => OnState(s));
        controller.UserText += t => Dispatcher.InvokeAsync(() =>
        {
            // remote (phone) turns are tagged with a 📱 prefix by the controller
            if (t == _echoOnce) { _echoOnce = null; return; } // an image import already showed its own line
            if (t.StartsWith("📱 ")) AddUser(t[3..], "PHONE"); else AddUser(t, "TYPED");
        });
        controller.Heard += t => Dispatcher.InvokeAsync(() => AddUser(t, "VOICE"));
        controller.AssistantDelta += d => Dispatcher.InvokeAsync(() => AppendDelta(d));
        controller.Receipt += r => Dispatcher.InvokeAsync(() => AddReceipt(r));
        controller.LocalReply += t => Dispatcher.InvokeAsync(() => AddNote(t, Dim));
        controller.Error += t => Dispatcher.InvokeAsync(() => AddNote(t, Amber, "\uE7BA"));
        controller.StatusLine += t => Dispatcher.InvokeAsync(() => StatusText.Text = Track("LAST TURN") + "   " + t);
        controller.Proactive += t => Dispatcher.InvokeAsync(() => AddNote(t, Dim, "\uE82F"));
        RefreshStats();
    }

    public void FocusInput() => InputBox.Focus();

    private void OnState(AssistantState state)
    {
        StateText.Text = Track(state.ToString().ToUpperInvariant());
        StateDot.Fill = state == AssistantState.Idle ? Green : Amber;
        var idle = state == AssistantState.Idle;
        SendButton.IsEnabled = idle;
        if (idle) { _turn = null; RefreshStats(); }
    }

    // ================= messages =================

    private void AddUser(string text, string? source) // source null = from history (origin not stored)
    {
        _turn = null; // a new question always starts a new reply
        var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(80, 8, 0, 8) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 2, 6) };
        if (source is not null) head.Children.Add(new TextBlock { Text = source switch { "VOICE" => "\uE720", "PHONE" => "\uE8EA", _ => "\uE765" }, FontFamily = Icons, FontSize = 11, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
        head.Children.Add(Label(source is null ? "YOU" : $"YOU · {source}", Dim));
        col.Children.Add(head);
        col.Children.Add(new Border
        {
            Background = Frozen("#0F2418"), BorderBrush = Frozen("#24573A"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 4, 14, 14), Padding = new Thickness(16, 11, 16, 12), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Right,
            Child = new TextBlock { Text = text, Foreground = UserText, FontSize = 16, LineHeight = 23, TextWrapping = TextWrapping.Wrap },
        });
        Append(col);
    }

    // The reply row: avatar + "Marvin" + bubble (hidden until text arrives, because tools often run — and
    // their receipts land — before the first word of the answer).
    private Turn EnsureTurn()
    {
        if (_turn is not null) return _turn;
        var row = new Grid { Margin = new Thickness(0, 8, 80, 8), HorizontalAlignment = HorizontalAlignment.Left };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(Avatar());
        var col = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        var name = Label("Marvin", GreenBright); name.Margin = new Thickness(0, 0, 0, 6);
        col.Children.Add(name);
        var body = new TextBlock { Foreground = Text, FontSize = 16, LineHeight = 24, TextWrapping = TextWrapping.Wrap };
        var bubble = new Border
        {
            Background = Frozen("#0B1510"), BorderBrush = Frozen("#1A3324"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4, 14, 14, 14), Padding = new Thickness(16, 11, 16, 12), MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Left, Child = body, Visibility = Visibility.Collapsed,
        };
        col.Children.Add(bubble);
        Grid.SetColumn(col, 1);
        row.Children.Add(col);
        Append(row);
        return _turn = new Turn(col, bubble, body);
    }

    private void AppendDelta(string delta)
    {
        var t = EnsureTurn();
        t.Body.Text += delta;
        t.Bubble.Visibility = Visibility.Visible;
        LogScroll.ScrollToEnd();
    }

    private void AddReceipt(ToolReceipt r)
    {
        var t = EnsureTurn();
        var accent = r.Failed ? Amber : Green;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = AreaIcon(r.Area), FontFamily = Icons, FontSize = 16, Foreground = accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        txt.Children.Add(Label($"{r.Area} · {r.Verb}", r.Failed ? Amber : GreenBright, 10));
        if (r.Detail is { } d) txt.Children.Add(new TextBlock { Text = d, Foreground = Frozen("#DFE9E2"), FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(txt, 1);
        g.Children.Add(txt);
        var mark = new TextBlock { Text = r.Failed ? "\uE7BA" : "\uE73E", FontFamily = Icons, FontSize = 13, Foreground = accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        Grid.SetColumn(mark, 2);
        g.Children.Add(mark);
        t.Column.Children.Add(new Border
        {
            Background = Frozen(r.Failed ? "#140F08" : "#09130D"), BorderBrush = Frozen(r.Failed ? "#3A2A12" : "#1F4630"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 520, Child = g,
        });
        LogScroll.ScrollToEnd();
    }

    private static string AreaIcon(string area) => area switch
    {
        "CALENDAR" => "\uE787", "REMINDER" or "TIMER" => "\uE916", "LIST" or "NOTES" => "\uE70B",
        "FILE" or "DOCUMENT" => "\uE8A5", "APP" or "WINDOW" or "GAME MODE" => "\uE737", "BROWSER" => "\uE774",
        "PHONE" => "\uE8EA", "INTERCOM" or "VOLUME" or "MEDIA" => "\uE767", "TV" => "\uE7F4",
        "MEMORY" or "SKILL" => "\uE8F1", "BACKUP" or "LAST CHANGE" => "\uE7A7", _ => "\uE73E",
    };

    // system notes (router acks, errors, proactive tips): a quiet line, not a chat bubble
    private void AddNote(string text, Brush fg, string? icon = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(46, 4, 0, 4) };
        if (icon is not null) sp.Children.Add(new TextBlock { Text = icon, FontFamily = Icons, FontSize = 12, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        sp.Children.Add(new TextBlock { Text = text, Foreground = fg, FontSize = 14, FontStyle = FontStyles.Italic, TextWrapping = TextWrapping.Wrap, MaxWidth = 640 });
        Append(sp);
    }

    private static Grid Avatar()
    {
        var g = new Grid { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Top };
        g.Children.Add(new Ellipse { Fill = Frozen("#0B1A11"), Stroke = Frozen("#1F4630"), StrokeThickness = 1 });
        g.Children.Add(new Path { Data = Geometry.Parse("M 7,0 L 14,12.5 L 0,12.5 Z"), Stroke = Frozen("#45D483"), StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, Width = 14, Height = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0) });
        return g;
    }

    private void Append(UIElement e) { MessageList.Children.Add(e); LogScroll.ScrollToEnd(); }

    // ================= session rail =================

    private void RefreshStats()
    {
        if (_diag is null || _usage is null) return;
        DiagSummary d;
        try { d = _diag.Summarize(DateTime.UtcNow.Date); }
        catch { return; } // telemetry is best-effort; never let it break the chat
        StatsGrid.Children.Clear();
        StatsGrid.Children.Add(Stat("COMMANDS", $"{d.Turns}", null));
        StatsGrid.Children.Add(Stat("FAILURES", $"{d.Failures}", null, d.Failures > 0));
        StatsGrid.Children.Add(Stat("AVG REPLY", d.Turns > 0 ? $"{d.AvgTotalMs / 1000:0.0}" : "—", d.Turns > 0 ? " s" : null));
        StatsGrid.Children.Add(Stat("SPEND", $"${_usage.CostToday():0.00}", null));
    }

    private static Border Stat(string label, string value, string? unit, bool warn = false)
    {
        var sp = new StackPanel();
        sp.Children.Add(Label(label, Dim, 10));
        var v = new TextBlock { FontSize = 28, Foreground = warn ? Amber : Frozen("#EEF6F0"), Margin = new Thickness(0, 2, 0, 0) };
        v.Inlines.Add(value);
        if (unit is not null) v.Inlines.Add(new System.Windows.Documents.Run(unit) { FontSize = 16, Foreground = Frozen("#B7C9BC") });
        sp.Children.Add(v);
        return new Border { Background = Panel, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 6, 12), Child = sp };
    }

    private Button SuggestionButton(string text)
    {
        var bd = new Border
        {
            Background = Panel, BorderBrush = Frozen("#1A3324"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10), MinHeight = 44,
            Child = new TextBlock { Text = text, Foreground = Frozen("#DFE9E2"), FontSize = 15, TextWrapping = TextWrapping.Wrap },
        };
        var tpl = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        var b = new Button { Content = bd, Template = tpl, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 10), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        b.MouseEnter += (_, _) => bd.BorderBrush = Green;
        b.MouseLeave += (_, _) => bd.BorderBrush = Frozen("#1A3324");
        b.Click += (_, _) => Submit(text);
        return b;
    }

    // ================= input =================

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Submit(InputBox.Text);
    }

    // Ctrl+V with a picture on the clipboard (Win+Shift+S, then paste) imports it; a text paste is left alone.
    // Handled on the PREVIEW pass because the TextBox's own paste command runs before a bubbling KeyDown would.
    private void OnInputPreviewKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) == 0 || !Clipboard.ContainsImage()) return;
        e.Handled = true;
        try { ImportImage(SaveClipboardImage()); }
        catch (Exception ex) { AddNote($"Couldn't read that picture: {ex.Message}", Amber); }
    }

    private static bool HasImage(IDataObject data) =>
        data.GetDataPresent(DataFormats.Bitmap) ||
        (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f
         && Aegis.Core.Schedule.ImportItineraryTool.MediaType(f[0]) is not null);

    private void OnDropFiles(object sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
                && Aegis.Core.Schedule.ImportItineraryTool.MediaType(files[0]) is not null)
            { ImportImage(files[0]); return; }
            if (e.Data.GetDataPresent(DataFormats.Bitmap)) ImportImage(SaveClipboardImage(e.Data));
        }
        catch (Exception ex) { AddNote($"Couldn't read that picture: {ex.Message}", Amber); }
    }

    /// <summary>Save a clipboard/dropped bitmap into AegisData/uploads as a PNG and return its path.</summary>
    private static string SaveClipboardImage(IDataObject? data = null)
    {
        var source = (data is null ? Clipboard.GetImage() : data.GetData(DataFormats.Bitmap) as System.Windows.Media.Imaging.BitmapSource)
            ?? throw new InvalidOperationException("no picture on the clipboard");
        var dir = System.IO.Path.Combine(Aegis.Core.AegisPaths.DataDir, "uploads");
        System.IO.Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-paste.png");
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using var file = System.IO.File.Create(path);
        encoder.Save(file);
        return path;
    }

    /// <summary>Hand the saved image to the brain — it reads it, then asks before writing anything.</summary>
    private string? _echoOnce; // the instruction we send for an image — shown as the picture line instead

    private void ImportImage(string path)
    {
        if (_controller is null) return;
        AddUser($"📷 {System.IO.Path.GetFileName(path)} — read this into my schedule", "TYPED");
        _echoOnce = $"Import the schedule from the image at {path}";
        Submit(_echoOnce);
    }
    private void OnSendClick(object sender, RoutedEventArgs e) => Submit(InputBox.Text);
    private void OnStopClick(object sender, RoutedEventArgs e) => _controller?.CancelAll();
    private void OnInputChanged(object sender, TextChangedEventArgs e) =>
        InputPlaceholder.Visibility = string.IsNullOrEmpty(InputBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void OnSpeakToggled(object sender, RoutedEventArgs e)
    {
        if (_controller is not null) _controller.SpeakEnabled = SpeakToggle.IsChecked == true;
    }

    // Hold-to-talk on the mic button mirrors the Ctrl+CapsLock push-to-talk key.
    private bool _micHeld;
    private void OnMicDown(object sender, MouseButtonEventArgs e) { if (_controller is null) return; _micHeld = true; _controller.BeginPushToTalk(); }
    private void OnMicUp(object sender, MouseButtonEventArgs e) => ReleaseMic();
    private void OnMicLeave(object sender, MouseEventArgs e) { if (_micHeld && e.LeftButton != MouseButtonState.Pressed) ReleaseMic(); }
    private void ReleaseMic() { if (!_micHeld) return; _micHeld = false; _controller?.EndPushToTalk(); }

    private void Submit(string raw)
    {
        if (_controller is null) return;
        var input = raw.Trim();
        if (input.Length == 0 || _controller.State != AssistantState.Idle) return;
        InputBox.Clear();
        _ = _controller.SubmitTextAsync(input);
    }
}
