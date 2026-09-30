using System.Text.Json;

namespace Aegis.Core.Tools;

public sealed class LaunchAppTool(AppResolver resolver) : ITool
{
    // Curated exact aliases — checked before any dynamic resolution (TASK-26 step 1).
    // Values are absolute paths or names resolvable by the shell.
    public static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["visual studio"] = @"C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\devenv.exe",
        ["vs"] = @"C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\devenv.exe",
        ["vs code"] = "code",
        ["vscode"] = "code",
        ["notepad"] = "notepad",
        ["calculator"] = "calc",
        ["calc"] = "calc",
        ["explorer"] = "explorer",
        ["files"] = "explorer",
        ["terminal"] = "wt",
        ["chrome"] = "chrome",
        ["edge"] = "msedge",
        // NOTE: no generic "browser" alias — that resolves to the system DEFAULT browser
        // in AppResolver (IsBrowserRequest), so it opens whatever Zach actually uses.
        ["spotify"] = "spotify",
        ["steam"] = @"C:\Program Files (x86)\Steam\steam.exe",
        ["discord"] = Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Discord\Update.exe"),
        ["task manager"] = "taskmgr",
        ["settings"] = "ms-settings:",
    };

    public string Name => "launch_app";

    public string Description =>
        "Launch an installed application by name. Call this when the user asks to open, start, or " +
        "launch a program. The 'app' argument must be one of the installed apps in the INSTALLED APPS " +
        "list in your system context — pick the closest name from that list; never invent one. " +
        "For a WEBSITE or online service (YouTube, Netflix, Gmail, a store, any site) use open_url instead — " +
        "though if you do call this with a site name, it will open the site in the browser rather than fail. " +
        "If the result lists multiple matches, ask the user which one. If it lists closest matches, " +
        "offer those as 'did you mean'.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            app = new { type = "string", description = "An app name from the INSTALLED APPS list" },
        },
        required = new[] { "app" },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var app = input.GetProperty("app").GetString() ?? "";
        var (_, message, _) = resolver.Launch(app);
        return Task.FromResult(message);
    }
}
