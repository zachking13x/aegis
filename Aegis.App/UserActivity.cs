using System.Runtime.InteropServices;

namespace Aegis.App;

/// <summary>How long since the last keyboard/mouse input — used to decide whether Zach is at the
/// desk (speak the briefing) or away/AFK (card only). TASK-R2.</summary>
internal static class UserActivity
{
    public static TimeSpan IdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        var idleMs = unchecked((uint)Environment.TickCount) - info.dwTime; // both 32-bit GetTickCount domain
        return TimeSpan.FromMilliseconds(idleMs);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
