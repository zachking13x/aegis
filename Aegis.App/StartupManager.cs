using System.IO;
using Microsoft.Win32;

namespace Aegis.App;

/// <summary>
/// Launch AEGIS at logon via TWO independent, non-admin mechanisms, belt-and-suspenders:
///   1. a shortcut in the user's Startup folder (transparent — visible in shell:startup), and
///   2. the HKCU Run key.
/// Each fires at sign-in on its own; if one is skipped for any reason — a Startup item disabled in Task
/// Manager's Startup tab, a folder-item hiccup, an AV stripping the .lnk — the other still launches AEGIS.
/// The single-instance mutex makes a double-launch a silent no-op. (A Task Scheduler logon task would be more
/// robust still, but ONLOGON tasks require elevation on this machine — "Access is denied" — so it's out.)
/// Both are rewritten on every startup so they always point at the current exe with the right minimized flag.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Aegis";

    private static string LinkPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), "AEGIS.lnk");

    public static bool IsEnabled => File.Exists(LinkPath) || RunKeyExists();

    public static void SetEnabled(bool enabled, bool startMinimized)
    {
        if (!enabled)
        {
            try { if (File.Exists(LinkPath)) File.Delete(LinkPath); } catch { /* best-effort */ }
            RemoveRunKey();
            return;
        }

        var exe = Environment.ProcessPath;
        if (exe is null) return;

        WriteShortcut(exe, startMinimized);
        WriteRunKey(exe, startMinimized);
    }

    private static string LaunchArgs(bool startMinimized) => "--autostart" + (startMinimized ? " --minimized" : "");

    private static void WriteShortcut(string exe, bool startMinimized)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic link = shell.CreateShortcut(LinkPath);
            link.TargetPath = exe;
            // --autostart marks a logon launch so boot-routine learning records it. Crucially this does NOT
            // rely on system uptime (Windows Fast Startup keeps the uptime clock high across a "shutdown",
            // so the old uptime-only check silently skipped learning on most boots).
            link.Arguments = LaunchArgs(startMinimized);
            link.WorkingDirectory = Path.GetDirectoryName(exe);
            link.Description = "AEGIS assistant";
            link.Save();
        }
        catch { /* best-effort — autostart is a convenience, not load-bearing */ }
    }

    // HKCU Run needs no elevation. Value = "<exe>" --autostart [--minimized].
    private static void WriteRunKey(string exe, bool startMinimized)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key?.SetValue(ValueName, $"\"{exe}\" {LaunchArgs(startMinimized)}");
        }
        catch { /* best-effort */ }
    }

    private static bool RunKeyExists()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        catch { return false; }
    }

    private static void RemoveRunKey()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { /* best-effort */ }
    }
}
