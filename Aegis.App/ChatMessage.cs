using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Aegis.App;

public sealed class ChatMessage(string role) : INotifyPropertyChanged
{
    private string _text = "";

    public string Role { get; } = role; // "user" | "assistant" | "local"

    public string Text
    {
        get => _text;
        set
        {
            _text = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
