using System.Runtime.InteropServices;

namespace Aegis.App;

/// <summary>
/// Drives the real OS mouse from a normalized (0..1) gesture cursor — move + left click. Separate from
/// ScreenActor (which is UI-Automation for the screen agent); this is the raw pointer path for hand control.
/// Cursor moves/clicks are NOT destructive, so this stays out of the DestructiveActions gate/source-scan.
/// v1 maps to the primary screen; per-monitor / projector calibration comes later.
/// </summary>
internal static class GestureInput
{
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;

    public static void MoveCursorNormalized(double nx, double ny)
    {
        var b = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var x = b.Left + (int)(Math.Clamp(nx, 0, 1) * b.Width);
        var y = b.Top + (int)(Math.Clamp(ny, 0, 1) * b.Height);
        SetCursorPos(x, y);
    }

    public static void LeftClick()
    {
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
    }

    // Press-and-hold / release, so a pinch-and-move can DRAG windows and tabs (button stays down while moving).
    public static void LeftDown() => mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
    public static void LeftUp() => mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
}
