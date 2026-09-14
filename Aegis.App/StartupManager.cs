using System.IO;
using Microsoft.Win32;

namespace Aegis.App;

/// <summary>
/// TASK-25 (revised): launch AEGIS at logon via a shortcut in the user's Startup folder.
/// The HKCU Run key proved unreliable here, and a Task Scheduler logon task needs admin on
/// this machine — the Startup folder needs neither, fires at logon, and is transparent (the
/// user can see/manage it in shell:startup). --minimized only when the user wants the tray.
/// Auto-migrates off the old Run key.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Aegis";

    private static string LinkPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), "AEGIS.lnk");

    public static bool IsEnabled => File.Exists(LinkPath) || LegacyRunKeyExists();

    public static void SetEnabled(bool enabled, bool startMinimized)
    {
        TryRemoveLegacyRunKey(); // migrate away from the old mechanism either way

        if (!enabled)
        {
            try { if (File.Exists(LinkPath)) File.Delete(LinkPath); } catch { /* best-effort */ }
            return;
        }

        var exe = Environment.ProcessPath;
        if (exe is null) return;

        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic link = shell.CreateShortcut(LinkPath);
            link.TargetPath = exe;
            // --autostart marks a logon launch so boot-routine learning records it. Crucially this does NOT
            // rely on system uptime (Windows Fast Startup keeps the uptime clock high across a "shutdown",
            // so the old uptime-only check silently skipped learning on most boots).
            link.Arguments = "--autostart" + (startMinimized ? " --minimized" : "");
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.Description = "AEGIS assistant";
            link.Save();
        }
        catch { /* best-effort — autostart is a convenience, not load-bearing */ }
    }

    private static bool LegacyRunKeyExists()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        catch { return false; }
    }

    private static void TryRemoveLegacyRunKey()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { /* best-effort */ }
    }
}
