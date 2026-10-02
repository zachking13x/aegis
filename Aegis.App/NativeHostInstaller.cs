using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Aegis.App;

/// <summary>
/// TASK-19: registers the native messaging host so a Chromium browser can launch the relay.
/// Writes com.aegis.host.json next to the app and points the per-browser HKCU registry keys at it.
/// Registered for BOTH Chrome and Edge — Edge is Chromium and loads the same extension with the same
/// pinned ID, but it reads native hosts from its OWN registry path, so a Chrome-only registration left
/// Edge's browser hands silently dead. Idempotent — safe to run every startup.
/// </summary>
public static class NativeHostInstaller
{
    private const string HostName = "com.aegis.host";
    private const string ExtensionId = "nahjfnnggkallpcnppfonfochodojgni"; // derived from the manifest "key"

    // Each Chromium browser reads NativeMessagingHosts from its own HKCU key; the extension ID + manifest are shared.
    private static readonly string[] BrowserHostKeys =
    {
        @"Software\Google\Chrome\NativeMessagingHosts",
        @"Software\Microsoft\Edge\NativeMessagingHosts",
    };

    public static void EnsureRegistered()
    {
        var appDir = AppContext.BaseDirectory;

        // Prefer the apphost exe if it was copied next to us; otherwise a .cmd that
        // runs the relay dll via the shared dotnet runtime (always present here).
        var hostExe = Path.Combine(appDir, "Aegis.BrowserHost.exe");
        string hostPath;
        if (File.Exists(hostExe))
        {
            hostPath = hostExe;
        }
        else
        {
            var dll = Path.Combine(appDir, "Aegis.BrowserHost.dll");
            hostPath = Path.Combine(appDir, "aegis-host.cmd");
            File.WriteAllText(hostPath, $"@echo off\r\ndotnet \"{dll}\" %*\r\n");
        }

        var manifest = new
        {
            name = HostName,
            description = "Marvin browser bridge",
            path = hostPath,
            type = "stdio",
            allowed_origins = new[] { $"chrome-extension://{ExtensionId}/" },
        };
        var manifestPath = Path.Combine(appDir, "com.aegis.host.json");
        File.WriteAllText(manifestPath,
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

        foreach (var root in BrowserHostKeys)
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"{root}\{HostName}");
            key.SetValue(null, manifestPath);
        }
    }

    /// <summary>Path to the unpacked extension folder, for the "Load unpacked" step.</summary>
    public static string ExtensionFolder => Path.Combine(AppContext.BaseDirectory, "chrome-extension");
}
