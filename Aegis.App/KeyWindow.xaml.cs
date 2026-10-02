using System.Windows;

namespace Aegis.App;

public partial class KeyWindow : Window
{
    public string? ApiKey { get; private set; }

    public KeyWindow(string title, string hint)
    {
        InitializeComponent();
        Title = $"Marvin — {title}";
        TitleText.Text = title;
        HintText.Text = hint;
        Loaded += (_, _) => KeyBox.Focus();
    }

    public KeyWindow() : this(
        "Anthropic API key",
        "Stored DPAPI-encrypted under %APPDATA%\\Aegis. Never shown again.")
    {
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length == 0) return;
        ApiKey = key;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
