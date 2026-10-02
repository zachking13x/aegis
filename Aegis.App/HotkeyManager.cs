using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Aegis.App;

/// <summary>
/// TASK-30/32: global hotkeys via RegisterHotKey (FocusLens pattern).
/// PTT = Ctrl+CapsLock, hold-to-talk — WM_HOTKEY fires the press, a poll on
/// GetAsyncKeyState detects release (RegisterHotKey has no key-up event).
/// Kill = Ctrl+Shift+CapsLock. Panic-clear (holograms/panels/hand overlay) = Ctrl+Alt+H.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    public event Action? PttPressed;
    public event Action? PttReleased;
    public event Action? KillPressed;
    public event Action? CockpitPressed;
    public event Action? OverlayPressed;   // TASK-M2: flick the game overlay on/off
    public event Action? PanicClearPressed; // Ctrl+Alt+H — force-clear stuck holograms/panels/hand overlay

    private const int WM_HOTKEY = 0x0312;
    private const int PttId = 1;
    private const int KillId = 2;
    private const int CockpitId = 3;
    private const int OverlayId = 4;
    private const int PanicId = 5;
    private const uint MOD_CONTROL = 0x2;
    private const uint MOD_ALT = 0x1;
    private const uint MOD_SHIFT = 0x4;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_CAPITAL = 0x14;
    private const uint VK_O = 0x4F;
    private const uint VK_H = 0x48;

    private readonly HwndSource _source;
    private bool _holding;

    public HotkeyManager()
    {
        // Message-only window — hotkeys work regardless of which Marvin window is open.
        _source = new HwndSource(new HwndSourceParameters("AegisHotkeys")
        {
            Width = 0, Height = 0, WindowStyle = 0,
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
        });
        _source.AddHook(WndProc);

        RegisterHotKey(_source.Handle, PttId, MOD_CONTROL | MOD_NOREPEAT, VK_CAPITAL);
        RegisterHotKey(_source.Handle, KillId, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, VK_CAPITAL);
        RegisterHotKey(_source.Handle, CockpitId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_CAPITAL);
        RegisterHotKey(_source.Handle, OverlayId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_O); // Ctrl+Alt+O
        RegisterHotKey(_source.Handle, PanicId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_H);   // Ctrl+Alt+H
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY) return 0;

        switch (wParam.ToInt32())
        {
            case PttId when !_holding:
                _holding = true;
                PttPressed?.Invoke();
                _ = PollForReleaseAsync();
                handled = true;
                break;
            case KillId:
                KillPressed?.Invoke();
                handled = true;
                break;
            case CockpitId:
                CockpitPressed?.Invoke();
                handled = true;
                break;
            case OverlayId:
                OverlayPressed?.Invoke();
                handled = true;
                break;
            case PanicId:
                PanicClearPressed?.Invoke();
                handled = true;
                break;
        }
        return 0;
    }

    private async Task PollForReleaseAsync()
    {
        // Hold-to-talk: key release is the utterance boundary (TASK-30).
        while ((GetAsyncKeyState((int)VK_CAPITAL) & 0x8000) != 0)
            await Task.Delay(25);
        _holding = false;
        PttReleased?.Invoke();
    }

    public void Dispose()
    {
        UnregisterHotKey(_source.Handle, PttId);
        UnregisterHotKey(_source.Handle, KillId);
        UnregisterHotKey(_source.Handle, CockpitId);
        UnregisterHotKey(_source.Handle, OverlayId);
        UnregisterHotKey(_source.Handle, PanicId);
        _source.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hWnd, int id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
}
