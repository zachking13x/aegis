using System.Text.Json;
using Aegis.Core.Secrets;

namespace Aegis.Core.Tools;

/// <summary>
/// Show a floating 3D HOLOGRAM of a subject the user names — "show me a hologram of a dinosaur". Searches Poly
/// Pizza (free 3D model library) for a real .glb model of the subject; the App downloads it and renders it as a
/// glowing green hologram (three.js). Needs a free Poly Pizza API key in the SecretStore ("polypizza_token"),
/// set with "set poly pizza key &lt;key&gt;". Benign — it only shows a model — so it isn't gated.
/// </summary>
public sealed class HologramTool(Action<string, string, string?> showModel) : ITool
{
    public const string KeyName = "polypizza_token";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public string Name => "show_hologram";

    public string Description =>
        "Show a floating 3D hologram of a subject the user names (e.g. 'a hologram of a dinosaur', 'hologram of a " +
        "car'). Give 'query' = the subject (a plain noun works best — it searches a 3D-model library). It fills " +
        "the whole display. Set 'where' to 'wall' when he asks for it on the wall/projector. " +
        "\"dismiss hologram\" closes it.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "What to show a 3D hologram of (a plain noun works best)." },
            where = new { type = "string", @enum = new[] { "screen", "wall" }, description = "Which display: 'wall' = the projector/wall display, 'screen' (default) = the main screen." },
        },
        required = new[] { "query" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var query = input.TryGetProperty("query", out var q) ? q.GetString()?.Trim() ?? "" : "";
        if (query.Length == 0) return "A hologram of what?";
        // Never turn a "close it" request into a hologram OF "dismiss hologram".
        if (System.Text.RegularExpressions.Regex.IsMatch(query,
                @"\b(dismiss|close|hide|remove|get rid|take down|turn off)\b.*\b(hologram|holo)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "To close a hologram, use dismiss_hologram.";

        var key = SecretStore.Get(KeyName);
        if (string.IsNullOrWhiteSpace(key))
            return "I need a Poly Pizza API key first — grab a free one at poly.pizza, then say \"set poly pizza key <your key>\".";

        string? glb;
        try { glb = await FindModelAsync(query, key!); }
        catch (Exception ex) { return $"Couldn't reach the 3D model library: {ex.Message}"; }
        if (glb is null) return $"I couldn't find a 3D model of {query} — try a simpler noun.";

        var where = input.TryGetProperty("where", out var w) ? w.GetString()?.Trim() ?? "" : "";
        showModel(glb, query, where);
        var onWall = where.Equals("wall", StringComparison.OrdinalIgnoreCase);
        return $"Pulling up a 3D hologram of {query}{(onWall ? " on the wall" : "")} — say \"dismiss hologram\" to close it.";
    }

    // Poly Pizza search → the first result's downloadable .glb URL.
    private static async Task<string?> FindModelAsync(string query, string key)
    {
        var url = "https://api.poly.pizza/v1.1/search/" + Uri.EscapeDataString(query) + "?limit=12";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("x-auth-token", key);
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return null;
        foreach (var r in results.EnumerateArray())
        {
            // The API returns a "Download" glb URL per model (field name has varied; accept a few spellings).
            foreach (var field in new[] { "Download", "download", "downloadUrl", "url" })
                if (r.TryGetProperty(field, out var d) && d.ValueKind == JsonValueKind.String)
                {
                    var s = d.GetString();
                    if (!string.IsNullOrWhiteSpace(s) && s.Contains(".glb", StringComparison.OrdinalIgnoreCase)) return s;
                }
        }
        return null;
    }
}
