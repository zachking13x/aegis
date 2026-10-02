using System.Diagnostics;
using System.Text.Json;
using Aegis.Core.Confirm;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-T2 + TASK-ST1: install an app by name. Real CLI installs go through winget (gated,
/// TASK-43). For Store-only / MSIX-licensed apps winget structurally can't install (e.g. Apple
/// Music), it falls back to opening the Microsoft Store straight to the app's page — "one tap
/// from done" — instead of dead-ending. It is upfront that it can't press the Store's Install
/// button (that's the parked computer-use tier). Opening the Store is just navigation → no gate.
/// </summary>
public sealed class InstallAppTool(WingetUpdates winget, ConfirmationGate gate) : ITool
{
    private const double RemoteSizeLimitGb = 5.0;

    // High-confidence Store product IDs → deep-link straight to the product page. Anything not
    // here falls back to a Store *search* (always correct, just one extra tap). Extend freely.
    private static readonly Dictionary<string, string> StoreOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        ["apple music"] = "9PFHDD62MXS1",
    };

    public string Name => "install_app";
    public string Description =>
        "Install a NEW app or game by name. Real installs go via winget (gated, shows id + size). " +
        "For Store-only apps winget can't install (e.g. Apple Music, many MSIX apps), it instead opens the " +
        "Microsoft Store directly to that app so the user is one tap from Install. Use for installing apps " +
        "not on the PC — not launching (launch_app) or updating (apply_update).";
    public object InputSchema => new
    {
        type = "object",
        properties = new { name = new { type = "string", description = "App name to install" } },
        required = new[] { "name" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var name = (input.TryGetProperty("name", out var n) ? n.GetString() : null)?.Trim() ?? "";
        if (name.Length == 0) return "Tell me which app to install.";

        // Known Store-only app → straight to its Store page (winget can't install these). No gate: nav only.
        if (StoreOnly.ContainsKey(name))
            return OpenStore(StoreUri(name),
                $"{name} can't be installed from the command line — it's a Microsoft Store app. I've opened it in " +
                $"the Store; just hit Install. (I can't press Install for you.)");

        IReadOnlyList<(string Name, string Id)> matches;
        try { matches = await winget.SearchAsync(name); }
        catch (Exception ex) { return $"Couldn't search winget: {ex.Message}"; }

        // winget has nothing installable → open a Store search rather than dead-ending.
        if (matches.Count == 0)
            return OpenStore(StoreUri(name),
                $"'{name}' isn't installable from the command line — I've opened a Microsoft Store search for it. " +
                $"Pick it and hit Install. (I can't press Install for you.)");

        // Prefer an exact name/id hit; else if a single result, take it; else ask which.
        var strong = matches.FirstOrDefault(m =>
            m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            || m.Id.Equals(name, StringComparison.OrdinalIgnoreCase));
        (string Name, string Id) chosen;
        if (strong != default) chosen = strong;
        else if (matches.Count == 1) chosen = matches[0];
        else
        {
            var list = string.Join("\n", matches.Take(6).Select(m => $"- {m.Name} ({m.Id})"));
            return $"Several matches for '{name}':\n{list}\nWhich one? Give me the exact name or the package id.";
        }

        var sizeGb = await winget.SizeGbAsync(chosen.Id);
        var sizeText = sizeGb is { } gb ? $"~{gb:0.#} GB" : "size unknown";
        var remote = RemoteGuard.Current is not null;

        // Don't fire a huge download from the phone — refuse before even asking.
        if (remote && sizeGb is { } g && g >= RemoteSizeLimitGb)
            return $"{chosen.Name} is {sizeText} — too large to install remotely. Do it at the desk.";

        var (approved, message, token) = await gate.RequireAsync(new ActionPayload(
            Kind: "install_app",
            Title: $"Install {chosen.Name} ({sizeText})",
            Fields:
            [
                new ActionField("App", chosen.Name),
                new ActionField("Package", chosen.Id),
                new ActionField("Size", sizeText),
            ],
            Body: remote ? "Remote install — confirm here, on your device." : null));
        if (!approved) return message;

        try
        {
            var result = await winget.InstallAsync(token!, chosen.Id);
            return $"Installing {chosen.Name} ({chosen.Id})…\n{result}";
        }
        catch (Exception ex)
        {
            // winget can list but fail to install some Store-licensed packages — fall back to the Store.
            return OpenStore(StoreUri(chosen.Name),
                $"winget couldn't install {chosen.Name} ({ex.Message}). I've opened the Microsoft Store for it — " +
                $"install it there. (I can't press Install for you.)");
        }
    }

    /// <summary>Deep link: product page if we know the id, else a Store search. Pure + testable.</summary>
    internal static string StoreUri(string name) =>
        StoreOnly.TryGetValue(name.Trim(), out var id)
            ? $"ms-windows-store://pdp/?productid={id}"
            : $"ms-windows-store://search/?query={Uri.EscapeDataString(name.Trim())}";

    private static string OpenStore(string uri, string message)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { return $"Couldn't open the Microsoft Store ({ex.Message}). Open it manually: {uri}"; }
        return message;
    }
}

/// <summary>
/// Uninstall an installed app by name — "delete/remove/uninstall &lt;app&gt;". Resolves the name against what's
/// ACTUALLY installed (winget list) so it targets a real package by exact id, never a guess; then removes it
/// through the TASK-43 gate (removing software is a state change → shown for approval every time). Reversible
/// in practice (it can be reinstalled), but confirmed regardless. Never touches Marvin itself or the OS.
/// </summary>
public sealed class UninstallAppTool(WingetUpdates winget, ConfirmationGate gate) : ITool
{
    // Never let an uninstall target Marvin, the shell, or core Windows components by name.
    private static readonly string[] Protected = ["aegis", "windows", "explorer", "microsoft windows"];

    public string Name => "uninstall_app";
    public string Description =>
        "Uninstall / remove / delete an installed app by name (via winget). Finds the matching installed " +
        "package and removes it — GATED (shows exactly what will be removed; you confirm). Use for 'uninstall X', " +
        "'remove X', 'delete the X app'. It won't remove Marvin itself or Windows components, and it can't remove " +
        "something that isn't installed (say so). Reinstallable later with install_app.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { name = new { type = "string", description = "App name to uninstall" } },
        required = new[] { "name" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var name = (input.TryGetProperty("name", out var n) ? n.GetString() : null)?.Trim() ?? "";
        if (name.Length == 0) return "Which app should I uninstall?";
        if (Protected.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase)))
            return $"I won't uninstall '{name}' — that's Marvin itself or a Windows component.";

        IReadOnlyList<(string Name, string Id)> installed;
        try { installed = await winget.ListInstalledAsync(name); }
        catch (Exception ex) { return $"Couldn't check installed apps: {ex.Message}"; }

        installed = installed
            .Where(m => !Protected.Any(p => m.Name.Contains(p, StringComparison.OrdinalIgnoreCase)
                                         || m.Id.Contains(p, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (installed.Count == 0)
            return $"I don't see '{name}' among your installed apps, so there's nothing to uninstall.";

        var strong = installed.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        (string Name, string Id) chosen;
        if (strong != default) chosen = strong;
        else if (installed.Count == 1) chosen = installed[0];
        else
        {
            var list = string.Join("\n", installed.Take(6).Select(m => $"- {m.Name} ({m.Id})"));
            return $"Several installed apps match '{name}':\n{list}\nWhich one? Give me the exact name or id.";
        }

        var (approved, message, token) = await gate.RequireAsync(new ActionPayload(
            Kind: "uninstall_app",
            Title: $"Uninstall {chosen.Name}",
            Fields:
            [
                new ActionField("App", chosen.Name),
                new ActionField("Package", chosen.Id),
                new ActionField("Reversible", "yes — reinstallable later"),
            ],
            Body: RemoteGuard.Current is not null ? "Remote uninstall — confirm here, on your device." : null));
        if (!approved) return message;

        try
        {
            var result = await winget.UninstallAsync(token!, chosen.Id);
            return $"Uninstalling {chosen.Name} ({chosen.Id})…\n{result}";
        }
        catch (Exception ex) { return $"Couldn't uninstall {chosen.Name}: {ex.Message}"; }
    }
}
