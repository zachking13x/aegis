using System.Windows;
using System.Windows.Input;
using Aegis.Core.Confirm;

namespace Aegis.App;

/// <summary>TASK-43 desktop card: full payload, body editable in place, Approve/Cancel.</summary>
public partial class ConfirmWindow : Window
{
    private readonly ActionPayload _payload;

    public ConfirmOutcome Outcome { get; private set; }

    public ConfirmWindow(ActionPayload payload)
    {
        _payload = payload;
        Outcome = new ConfirmOutcome(ConfirmDecision.Cancelled, payload); // default if closed
        InitializeComponent();

        TitleText.Text = payload.Title;
        FieldList.ItemsSource = payload.Fields;
        if (payload.Body is null)
        {
            BodyBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            BodyText.Text = payload.Body;
            Loaded += (_, _) => BodyText.Focus();
        }
    }

    // Chromeless window has no OS title bar — let the header row drag it.
    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnApprove(object sender, RoutedEventArgs e)
    {
        // The body may have been edited — approve the EDITED payload.
        var edited = _payload.Body is null ? _payload : _payload with { Body = BodyText.Text };
        Outcome = new ConfirmOutcome(ConfirmDecision.Approved, edited);
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        Outcome = new ConfirmOutcome(ConfirmDecision.Cancelled, _payload);
        DialogResult = false;
    }
}
