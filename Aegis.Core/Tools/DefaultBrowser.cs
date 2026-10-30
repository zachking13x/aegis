using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Aegis.Core.Tools;

/// <summary>
/// Resolves and launches the SYSTEM DEFAULT browser (the registered https handler), so a generic
/// "open a browser" opens whatever Zach actually uses — never a hardcoded one. Launching the exe
/// with no URL opens the browser to its normal new-tab/home page.
/// </summary>
public static class DefaultBrowser
{
    /// <summary>Launch the default browser. Returns a friendly name, or null if it couldn't.</summary>
    public static string? Launch()
    {
        var exe = ResolveExe();
        if (exe is null) return null;
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            return FriendlyName(exe);
        }
        catch { return null; }
    }

    /// <summary>The default browser's process name ("msedge", "chrome"…), for closing "the browser".</summary>
    public static string? ProcessName() => ResolveExe() is { } exe ? Path.GetFileNameWithoutExtension(exe) : null;

    /// <summary>Friendly name of the default browser ("Edge"), or null if unknown.</summary>
    public static string? Name() => ResolveExe() is { } exe ? FriendlyName(exe) : null;

    private static string? ResolveExe()
    {
        // The user's explicit choice for https → its ProgId → the shell "open" command.
        try
        {
            using var uc = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (uc?.GetValue("ProgId") is string progId && progId.Length > 0)
            {
                using var cmd = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command");
                if (ExtractExe(cmd?.GetValue(null) as string) is { } exe && File.Exists(exe)) return exe;
            }
        }
        catch { /* fall through to the generic handler */ }

        try
        {
            using var cmd = Registry.ClassesRoot.OpenSubKey(@"https\shell\open\command");
            if (ExtractExe(cmd?.GetValue(null) as string) is { } exe && File.Exists(exe)) return exe;
        }
        catch { }
        return null;
    }

    /// <summary>Pull the exe path out of a shell command like: "C:\...\chrome.exe" -- "%1".</summary>
    internal static string? ExtractExe(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 1) return command[1..end];
        }
        var idx = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? command[..(idx + 4)] : null;
    }

    private static string FriendlyName(string exe) =>
        Path.GetFileNameWithoutExtension(exe).ToLowerInvariant() switch
        {
            "chrome" => "Chrome",
            "msedge" => "Edge",
            "firefox" => "Firefox",
            "brave" => "Brave",
            "opera" or "opera_gx" or "launcher" => "Opera",
            "vivaldi" => "Vivaldi",
            "iexplore" => "Internet Explorer",
            _ => "your browser",
        };
}
