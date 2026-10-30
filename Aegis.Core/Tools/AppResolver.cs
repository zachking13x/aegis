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

    // New Outlook's AUMID (Microsoft.OutlookForWindows). "outlook"/"email" resolve here rather than to the
    // classic Office shortcut, which is the variant Zach actually uses and the one that reliably launches.
    private const string NewOutlookAumid = "Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows";
    private static readonly Dictionary<string, (string Name, string Aumid)> PreferredUwp =
        new(StringComparer.OrdinalIgnoreCase)
    {
        ["outlook"] = ("Outlook", NewOutlookAumid),
        ["new outlook"] = ("Outlook", NewOutlookAumid),
        ["outlook new"] = ("Outlook", NewOutlookAumid),
        ["email"] = ("Outlook", NewOutlookAumid),
        ["my email"] = ("Outlook", NewOutlookAumid),
        ["mail"] = ("Outlook", NewOutlookAumid),
    };

    // Apps where Zach has several builds installed (Store vs dev): launch whichever one is pinned to the taskbar
    // RIGHT NOW (read fresh each launch), so re-pinning switches builds. Fallback = the Store AUMID if unpinned.
    private static readonly Dictionary<string, (string Name, string PinHint, string FallbackAumid)> PinnedPreferred =
        new(StringComparer.OrdinalIgnoreCase)
    {
        ["stream command"] = ("Stream Command", "streamcommand", StreamCommandStoreAumid),
        ["streamcommand"] = ("Stream Command", "streamcommand", StreamCommandStoreAumid),
    };
    private const string StreamCommandStoreAumid = "590453723.StreamCommand_gpwryr45emrqa!StreamCommand";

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
            return Issue(query, () => StartShell(query, ""));

        // 0b. Known games -> launcher URI, BEFORE the generic app resolver. Booting
        //     the launcher exe only opens the store; this boots the actual game.
        if (KnownGames.TryResolve(query, out var gameName, out var gameUri))
            return Issue(gameName, () => StartShell(gameUri, ""));

        // 0c. Generic browser category ("browser", "web browser", "my browser", "open a tab")
        //     → the SYSTEM DEFAULT browser. Resolve it from Windows, never fuzzy-match the words
        //     against the app list (that listed wrong apps and opened nothing).
        if (IsBrowserRequest(query))
        {
            string? browser = null;
            var confirmed = LaunchVerifier.Confirm(() => browser = DefaultBrowser.Launch());
            if (browser is null) return (false, "I couldn't find your default browser to open.", []);
            return (true, confirmed ? $"Opened {browser}." : $"Started {browser} — give it a moment.", []);
        }

        // 0d. Preferred target for a name that otherwise resolves to the WRONG variant. "outlook" would
        //     hit the classic-Outlook Start-Menu shortcut (which fails to launch, and the Start-Menu scan
        //     dedupes the real new-Outlook UWP entry out) — Zach uses NEW Outlook, so send it straight to
        //     its AUMID via the reliable activation path. No ambiguity question, launches the one he uses.
        if (PreferredUwp.TryGetValue(query, out var pref))
            return ActivateUwp(pref.Name, pref.Aumid);

        if (PinnedPreferred.TryGetValue(query, out var pinned))
            return TaskbarPins.Find(pinned.PinHint) switch
            {
                { IsUwp: true } p => ActivateUwp(pinned.Name, p.Spec),
                { } p => Issue(pinned.Name, () => StartShell(p.Spec, "")),
                null => ActivateUwp(pinned.Name, pinned.FallbackAumid),
            };

        // 1. Curated alias table — exact, fastest, never wrong.
        if (LaunchAppTool.Aliases.TryGetValue(query, out var aliased))
            return Issue(query, () => StartShell(aliased, AliasArguments(aliased)));

        // 2. App Paths registry — single-word exe names ("code", "chrome").
        if (!query.Contains(' ') && AppPathsHas(query))
            return Issue(query, () => StartShell(query, ""));

        // 3 + 4. Fuzzy match over the Start Menu + UWP catalog (26b rules).
        var catalog = Catalog();
        var result = FuzzyMatcher.Resolve(query, catalog.Select(e => e.Name));

        if (result.Winner is not null)
        {
            var hit = catalog.First(e => e.Name == result.Winner.Name);
            return hit.IsUwp
                ? ActivateUwp(hit.Name, hit.LaunchSpec)
                : Issue(hit.Name, () => StartShell(hit.LaunchSpec, ""));
        }

        // No confident installed-app match. Before failing, treat it as a WEBSITE — "open youtube / netflix /
        // gmail" means the site, not a missing app (the old dead-end that made Zach open Edge and type it
        // himself). A known service opens its real URL; any other bare single-word name opens as name.com. This
        // runs before the "did you mean" so flagship sites win over a stray fuzzy guess, but an app typo (which
        // won't be in KnownSites and leaves fuzzy candidates) still gets the suggestion below.
        if (KnownSites.TryResolve(query, out var siteName, out var siteUrl))
        {
            StartShell(siteUrl, "");
            return (true, $"Opening {siteName} ({siteUrl}).", []);
        }

        // Ambiguity: ask ONE clean question (ends with '?', so the F4 follow-up mic opens via the
        // router) — never dump a list and go silent.
        if (result.IsAmbiguous)
            return (false,
                $"A few apps match '{query}': {string.Join(", ", result.Candidates.Select(c => c.Name))}. Which one?",
                result.Candidates);

        // Nothing installed and no close app suggestion → a bare single word is almost always a website; open it.
        if (result.Candidates.Count == 0 && !query.Contains(' '))
        {
            var url = $"https://{query.ToLowerInvariant()}.com";
            StartShell(url, "");
            return (true, $"Opening {url}.", []);
        }

        var message = result.Candidates.Count switch
        {
            0 => $"No installed app matches '{query}'.",
            1 => $"I don't see '{query}' installed — did you mean {result.Candidates[0].Name}?",
            _ => $"I don't see '{query}' installed. Did you mean {string.Join(" or ", result.Candidates.Take(2).Select(c => c.Name))}?",
        };
        return (false, message, result.Candidates);
    }

    // UWP / Store / Game Pass: launch via the proper activation API (reliable for Game Pass
    // games the explorer-shell path silently dropped) and trust its real PID/HRESULT.
    private static (bool Launched, string Message, IReadOnlyList<FuzzyMatcher.Match> Candidates) ActivateUwp(
        string name, string aumid)
    {
        try
        {
            var pid = UwpLauncher.Activate(aumid);
            return pid != 0
                ? (true, $"{name} is up.", [])
                : (true, $"I started {name} but couldn't confirm it opened — if it's a Game Pass game it may need the Xbox app open first.", []);
        }
        catch (Exception ex)
        {
            return (true, $"I couldn't launch {name}: {ex.Message.Trim()}. If it's a Game Pass game, try opening the Xbox app first.", []);
        }
    }

    // Issue a launch and report HONESTLY: only claim it's up if a window actually appeared.
    // Never say "done" on the strength of Process.Start not throwing (shell/UWP launches no-op
    // silently — the Xbox/Game Pass game that "launched" but never came up).
    private static (bool Launched, string Message, IReadOnlyList<FuzzyMatcher.Match> Candidates) Issue(
        string name, Action start, bool uwp = false)
    {
        var confirmed = LaunchVerifier.Confirm(start);
        if (confirmed) return (true, $"{name} is up.", []);
        var hint = uwp
            ? " It may still be loading — or, if it's an Xbox/Game Pass game, it might need the Xbox app open first."
            : " It may still be loading, or already open.";
        return (true, $"I started {name} but couldn't confirm a window opened.{hint}", []);
    }

    // Generic browser/tab phrasing → default browser (strips filler like "a", "open", "web", "new").
    private static readonly HashSet<string> BrowserFiller =
        ["a", "an", "the", "my", "open", "please", "new", "internet", "web", "just", "up", "go", "to", "some"];

    internal static bool IsBrowserRequest(string query)
    {
        var tokens = FuzzyMatcher.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !BrowserFiller.Contains(t)).ToList();
        return tokens.Count > 0
            && tokens.All(t => t is "browser" or "browsers" or "tab" or "tabs")
            && tokens.Exists(t => t.StartsWith("browser", StringComparison.Ordinal) || t.StartsWith("tab", StringComparison.Ordinal));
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
