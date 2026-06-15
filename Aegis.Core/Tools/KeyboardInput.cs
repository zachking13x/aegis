using System.Runtime.InteropServices;

namespace Aegis.Core.Tools;

/// <summary>Shared SendInput helper for synthesizing key combos (Win+Arrow, etc.).</summary>
internal static class KeyboardInput
{
    public const ushort VK_LWIN = 0x5B;
    public const ushort VK_LEFT = 0x25;
    public const ushort VK_UP = 0x26;
    public const ushort VK_RIGHT = 0x27;
    public const ushort VK_DOWN = 0x28;

    private const uint KEYEVENTF_KEYUP = 0x0002;

    /// <summary>Press all keys in order, then release in reverse — a chord.</summary>
    public static void SendCombo(params ushort[] vks)
    {
        var inputs = new INPUT[vks.Length * 2];
        for (var i = 0; i < vks.Length; i++)
            inputs[i] = Key(vks[i], false);
        for (var i = 0; i < vks.Length; i++)
            inputs[vks.Length + i] = Key(vks[vks.Length - 1 - i], true);
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = 1,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } },
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public nint dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public nint dwExtraInfo; }
}
