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
