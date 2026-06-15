using System.Text.Json;
using Aegis.Core.Confirm;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-T2: install an app by name via winget, through the confirmation gate. Resolves the
/// name to a winget package id (fuzzy), surfaces id + size, and installs ONLY on approval.
/// Never silent-elevates (winget raises its own UAC). Remote installs require the web-UI
/// confirm tap, and very large installs are refused remotely (no 40GB pull from a parking lot).
/// </summary>
public sealed class InstallAppTool(WingetUpdates winget, ConfirmationGate gate) : ITool
{
    private const double RemoteSizeLimitGb = 5.0;

    public string Name => "install_app";
    public string Description =>
        "Install a NEW desktop app or game by name via winget (e.g. 'install Spotify'). Resolves the name to a " +
        "winget package, then asks for confirmation (showing the package id and size) before installing. " +
        "This is for installing apps that aren't on the PC — not launching (launch_app) or updating (apply_update).";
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

        IReadOnlyList<(string Name, string Id)> matches;
        try { matches = await winget.SearchAsync(name); }
        catch (Exception ex) { return $"Couldn't search winget: {ex.Message}"; }

        if (matches.Count == 0)
            return $"Couldn't find '{name}' in winget. Try the app's exact name.";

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
            return $"Install of {chosen.Name} failed: {ex.Message}";
        }
    }
}
