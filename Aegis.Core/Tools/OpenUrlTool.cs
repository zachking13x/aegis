using System.Diagnostics;
using System.Text.Json;
using Aegis.Core.Memory;

namespace Aegis.Core.Tools;

/// <summary>
/// TASK-37: open a website. Resolves taught URL aliases ("my repo" → a GitHub URL,
/// "partner center" → the dashboard) from the memory store, bare domains, or a
/// best-guess https://name.com. The brain uses this for "open &lt;site&gt;" and for the
/// final step of "find X and open it".
/// </summary>
public sealed class OpenUrlTool(MemoryStore memory) : ITool
{
    public string Name => "open_url";
    public string Description =>
        "Open a website in the default browser. Pass a full URL when you have one (e.g. from a web_search " +
        "result), or a site name the user taught you ('my repo', 'partner center') which resolves from memory. " +
        "Use this for 'open <site>' / 'go to <site>' and to open the top result of a search.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { url = new { type = "string", description = "Full URL or a known site alias" } },
        required = new[] { "url" },
    };

    public Task<string> ExecuteAsync(JsonElement input) =>
        Task.FromResult(Open(input.GetProperty("url").GetString() ?? ""));

    public string Open(string urlOrAlias)
    {
        var url = Resolve(urlOrAlias.Trim());
        if (url is null) return $"I don't have a URL for '{urlOrAlias}' — give me the address or teach me the alias.";
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        // Name the browser so a follow-up "close it" targets the right app.
        return DefaultBrowser.Name() is { } browser and not "your browser" ? $"Opening {url} in {browser}." : $"Opening {url}.";
    }

    /// <summary>Returns a navigable URL, or null if it isn't safely resolvable.</summary>
    public string? Resolve(string input)
    {
        if (input.Length == 0) return null;

        // 1. Taught alias whose meaning is itself a URL.
        var aliased = memory.ResolveAlias(input);
        if (aliased is not null && LooksLikeUrl(aliased))
            return Normalize(aliased);

        // 2. Already a URL or a bare domain.
        if (LooksLikeUrl(input)) return Normalize(input);

        // 3. Single-word fallback -> https://word.com. Multi-word unknowns aren't
        //    guessable as a domain — let the brain search instead.
        var slug = input.Trim();
        return !slug.Contains(' ') ? $"https://{slug.ToLowerInvariant()}.com" : null;
    }

    private static bool LooksLikeUrl(string s) =>
        s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || (s.Contains('.') && !s.Contains(' '));

    private static string Normalize(string s) =>
        s.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? s : $"https://{s}";
}
