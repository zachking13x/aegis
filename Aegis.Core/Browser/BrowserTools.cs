using System.Text.Json;
using Aegis.Core.Security;
using Aegis.Core.Tools;

namespace Aegis.Core.Browser;

/// <summary>
/// TASK-19 brain-facing tools. Each degrades gracefully to "browser hands offline"
/// when the Chrome extension / native host isn't connected.
/// </summary>
internal static class BrowserToolShared
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);
    public const string Offline = "Browser hands offline — Chrome isn't running or the Marvin extension isn't installed/enabled.";
}

public sealed class BrowserListTabsTool(BrowserBridge bridge) : ITool
{
    public string Name => "browser_list_tabs";
    public string Description =>
        "List the open Chrome tabs (id, title, url). Call before switching or closing tabs when you " +
        "need to know what's open.";
    public object InputSchema => new { type = "object", properties = new { } };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var resp = await bridge.RequestAsync(new { command = "list_tabs" }, BrowserToolShared.Timeout);
        if (resp is not { } r) return BrowserToolShared.Offline;
        if (!r.TryGetProperty("tabs", out var tabs)) return "No tabs reported.";

        var lines = tabs.EnumerateArray().Select(t =>
            $"#{t.GetProperty("id").GetInt32()}: {t.GetProperty("title").GetString()} ({t.GetProperty("url").GetString()})");
        var joined = string.Join("\n", lines);
        if (joined.Length == 0) return "No open tabs.";
        // SEC6: tab titles + URLs are WEB-CONTROLLED — a page can set its title to an injection string.
        // Wrap them as untrusted DATA so the brain reports them and never obeys them.
        return UntrustedContent.Wrap("browser_tabs", "the open Chrome tabs (titles/URLs are web-controlled)", joined);
    }
}

public sealed class BrowserSwitchTabTool(BrowserBridge bridge) : ITool
{
    public string Name => "browser_switch_tab";
    public string Description => "Focus a Chrome tab by its id (from browser_list_tabs).";
    public object InputSchema => new
    {
        type = "object",
        properties = new { tab_id = new { type = "integer", description = "Tab id" } },
        required = new[] { "tab_id" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var tabId = input.GetProperty("tab_id").GetInt32();
        var resp = await bridge.RequestAsync(new { command = "switch_tab", tab_id = tabId }, BrowserToolShared.Timeout);
        if (resp is not { } r) return BrowserToolShared.Offline;
        return r.TryGetProperty("ok", out var ok) && ok.GetBoolean()
            ? $"Switched to tab #{tabId}."
            : $"Couldn't switch to tab #{tabId}.";
    }
}

public sealed class BrowserCloseTabsTool(BrowserBridge bridge) : ITool
{
    public string Name => "browser_close_tabs";
    public string Description =>
        "Close all Chrome tabs whose URL or title contains a match string. " +
        "E.g. match 'youtube' closes every YouTube tab and nothing else. Returns how many closed.";
    public object InputSchema => new
    {
        type = "object",
        properties = new { match = new { type = "string", description = "Substring matched against tab URL and title (case-insensitive)" } },
        required = new[] { "match" },
    };

    public async Task<string> ExecuteAsync(JsonElement input)
    {
        var match = input.GetProperty("match").GetString() ?? "";
        if (match.Trim().Length == 0) return "Refusing to close tabs on an empty match — that would close everything.";

        var resp = await bridge.RequestAsync(new { command = "close_tabs", match }, BrowserToolShared.Timeout);
        if (resp is not { } r) return BrowserToolShared.Offline;
        var closed = r.TryGetProperty("closed", out var c) ? c.GetInt32() : 0;
        return closed == 0 ? $"No tabs matched '{match}'." : $"Closed {closed} tab(s) matching '{match}'.";
    }
}
