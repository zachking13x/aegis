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

        ModelPick.Candidate? pick;
        try { pick = ModelPick.Best(query, await SearchAsync(query, key!)); }
        catch (Exception ex) { return $"Couldn't reach the 3D model library: {ex.Message}"; }
        if (pick is null) return $"I couldn't find a 3D model of {query} — try a simpler noun.";

        var where = input.TryGetProperty("where", out var w) ? w.GetString()?.Trim() ?? "" : "";
        showModel(pick.Url, pick.Title, where);                 // the caption names what actually arrived
        var onWall = where.Equals("wall", StringComparison.OrdinalIgnoreCase);
        var by = string.IsNullOrWhiteSpace(pick.Author) ? "" : $" by {pick.Author}";
        return $"Pulling up \"{pick.Title}\"{by} as a hologram{(onWall ? " on the wall" : "")} — if that's not the " +
               $"{query} you meant, ask for a different one. \"dismiss hologram\" closes it.";
    }

    // Poly Pizza search → every result that has a downloadable .glb, for ModelPick to choose between.
    private static async Task<IReadOnlyList<ModelPick.Candidate>> SearchAsync(string query, string key)
    {
        var url = "https://api.poly.pizza/v1.1/search/" + Uri.EscapeDataString(query) + "?limit=12";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("x-auth-token", key);
        using var resp = await Http.SendAsync(req);
        var found = new List<ModelPick.Candidate>();
        if (!resp.IsSuccessStatusCode) return found;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return found;
        foreach (var r in results.EnumerateArray())
        {
            var glb = Field(r, "Download", "download", "downloadUrl", "url");
            if (glb is null || !glb.Contains(".glb", StringComparison.OrdinalIgnoreCase)) continue;
            found.Add(new ModelPick.Candidate(
                Field(r, "Title", "title", "name") ?? query,
                Field(r, "Creator", "creator", "Attribution", "author") ?? "", glb));
        }
        return found;
    }

    // Field spellings have varied across API versions; take the first one that's there.
    private static string? Field(JsonElement el, params string[] names)
    {
        foreach (var n in names)
            if (el.TryGetProperty(n, out var v))
            {
                if (v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())) return v.GetString();
                // "Creator" has also come back as an object with a name on it.
                if (v.ValueKind == JsonValueKind.Object && Field(v, "Username", "username", "name", "Name") is { } inner) return inner;
            }
        return null;
    }
}
