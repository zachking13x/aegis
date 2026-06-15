using System.Runtime.InteropServices;
using System.Text.Json;

namespace Aegis.Core.Tools;

public sealed class MediaControlTool : ITool
{
    public string Name => "media_control";

    public string Description =>
        "Send a media key to the system (works with Spotify, YouTube, any media player). " +
        "Call this when the user asks to play, pause, resume, skip, or go back a track.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            action = new
            {
                type = "string",
                @enum = new[] { "play_pause", "next", "previous", "stop" },
            },
        },
        required = new[] { "action" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var action = input.GetProperty("action").GetString() ?? "";
        return Task.FromResult(Send(action));
    }

    public string Send(string action)
    {
        ushort vk = action switch
        {
            "play_pause" => VK_MEDIA_PLAY_PAUSE,
            "next" => VK_MEDIA_NEXT_TRACK,
            "previous" => VK_MEDIA_PREV_TRACK,
            "stop" => VK_MEDIA_STOP,
            _ => 0,
        };
        if (vk == 0) return $"Unknown media action '{action}'.";

        SendKey(vk);
        return $"Sent {action}.";
    }

    private const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    private const ushort VK_MEDIA_PREV_TRACK = 0xB1;
    private const ushort VK_MEDIA_STOP = 0xB2;
    private const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private static void SendKey(ushort vk)
    {
        var inputs = new INPUT[]
        {
            new() { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk } } },
            new() { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } } },
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    // MOUSEINPUT shares the union so INPUT marshals at the size user32 expects on x64.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }
}
