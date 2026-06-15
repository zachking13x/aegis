using System.Diagnostics;
using Microsoft.Win32;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-26 resolution chain: alias table -> App Paths registry -> Start Menu shortcuts
/// (catches Epic Games Launcher, Word) -> UWP apps via shell:AppsFolder (catches
/// Store installs with no exe path). Scoring lives in FuzzyMatcher (26b); the catalog
/// is the single source of truth consumed by the router (26d) and the brain's
/// context index (26c). Built once, refreshable on demand.
/// </summary>
public sealed class AppResolver
{
    private sealed record CatalogEntry(string Name, string LaunchSpec, bool IsUwp);

    private readonly object _lock = new();
    private List<CatalogEntry>? _catalog;

    /// <summary>26c: installed app names, sorted for byte-stable prompt injection.</summary>
    public IReadOnlyList<string> AppNames =>
        Catalog().Select(e => e.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Try to launch. Ambiguous = multiple comparable matches; Message then asks which,
    /// and Candidates carries the options.
    /// </summary>
    public (bool Launched, string Message, IReadOnlyList<FuzzyMatcher.Match> Candidates) Launch(string query)
    {
        query = query.Trim();

        // 0a. A launcher/protocol URI (from the games map, or a taught alias whose
        //     meaning is a URI) — launch the scheme directly.
        if (query.Contains("://", StringComparison.Ordinal))
        {
            StartShell(query, "");
            return (true, $"Launching {query}.", []);
        }

        // 0b. Known games -> launcher URI, BEFORE the generic app resolver. Booting
        //     the launcher exe only opens the store; this boots the actual game.
        if (KnownGames.TryResolve(query, out var gameName, out var gameUri))
        {
            StartShell(gameUri, "");
            return (true, $"Launching {gameName}.", []);
        }

        // 1. Curated alias table — exact, fastest, never wrong.
        if (LaunchAppTool.Aliases.TryGetValue(query, out var aliased))
        {
            StartShell(aliased, AliasArguments(aliased));
            return (true, $"Launched {query}.", []);
        }

        // 2. App Paths registry — single-word exe names ("code", "chrome").
        if (!query.Contains(' ') && AppPathsHas(query))
        {
            StartShell(query, "");
            return (true, $"Launched {query}.", []);
        }

        // 3 + 4. Fuzzy match over the Start Menu + UWP catalog (26b rules).
        var catalog = Catalog();
        var result = FuzzyMatcher.Resolve(query, catalog.Select(e => e.Name));

        if (result.Winner is not null)
        {
            var hit = catalog.First(e => e.Name == result.Winner.Name);
            if (hit.IsUwp)
                StartShell("explorer.exe", @"shell:AppsFolder\" + hit.LaunchSpec);
            else
                StartShell(hit.LaunchSpec, "");
            return (true, $"Launched {hit.Name}.", []);
        }

        if (result.IsAmbiguous)
            return (false,
                $"Multiple installed apps match '{query}': {string.Join(", ", result.Candidates.Select(c => c.Name))}. Ask which one.",
                result.Candidates);

        var message = result.Candidates.Count > 0
            ? $"No app called '{query}'. Closest installed matches: {string.Join(", ", result.Candidates.Select(c => c.Name))}."
            : $"No installed app matches '{query}'.";
        return (false, message, result.Candidates);
    }

    public void Refresh()
    {
        lock (_lock) _catalog = null;
    }

    private List<CatalogEntry> Catalog()
    {
        lock (_lock) return _catalog ??= BuildCatalog();
    }

    private static List<CatalogEntry> BuildCatalog()
    {
        var entries = new List<CatalogEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Start Menu .lnk files (user + all users). Launching the .lnk itself via the
        // shell preserves the shortcut's arguments/working dir — no COM target
        // resolution needed just to launch.
        string[] roots =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Start Menu\Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Microsoft\Windows\Start Menu\Programs"),
        ];
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    if (IsJunkShortcut(name)) continue;
                    if (seen.Add(name))
                        entries.Add(new CatalogEntry(name, lnk, IsUwp: false));
                }
            }
            catch (UnauthorizedAccessException) { /* partial catalog beats no catalog */ }
        }

        // UWP / Store apps: shell:AppsFolder items with an AppUserModelID (contains '!').
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is not null)
            {
                dynamic shell = Activator.CreateInstance(shellType)!;
                var folder = shell.NameSpace("shell:AppsFolder");
                foreach (var item in folder.Items())
                {
                    string name = item.Name;
                    string path = item.Path;
                    if (!path.Contains('!')) continue; // desktop apps already covered by .lnk scan
                    if (seen.Add(name))
                        entries.Add(new CatalogEntry(name, path, IsUwp: true));
                }
            }
        }
        catch { /* COM enumeration failure shouldn't kill the resolver */ }

        return entries;
    }

    private static bool IsJunkShortcut(string name) =>
        name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
        || name.Contains("website", StringComparison.OrdinalIgnoreCase)
        || name.Contains("read me", StringComparison.OrdinalIgnoreCase)
        || name.Contains("readme", StringComparison.OrdinalIgnoreCase)
        || name.Contains("help", StringComparison.OrdinalIgnoreCase);

    private static bool AppPathsHas(string name)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\App Paths\{name}.exe");
            if (key is not null) return true;
        }
        return false;
    }

    private static void StartShell(string target, string arguments) =>
        Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true });

    private static string AliasArguments(string target) =>
        target.EndsWith(@"Discord\Update.exe", StringComparison.OrdinalIgnoreCase)
            ? "--processStart Discord.exe"
            : "";
}
