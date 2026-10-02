using System.IO;
using System.Text.Json;
using Aegis.Core.Tools;

namespace Aegis.App;

/// <summary>"take a screenshot", "grab a screenshot of screen 2" — SAVES a full-res PNG to Pictures\Screenshots
/// and reports the path. Distinct from look_at_screen (which only describes). Benign (a local save), so ungated.</summary>
public sealed class ScreenshotTool : ITool
{
    public string Name => "take_screenshot";

    public string Description =>
        "Take a screenshot and SAVE it as a PNG to the user's Pictures\\Screenshots folder, then report the path. " +
        "'screen' = a 1-based monitor number; omit it for the active screen. Unlike look_at_screen (which only " +
        "describes what's on screen), this saves an image the user can keep and open.";

    public object InputSchema => new
    {
        type = "object",
        properties = new { screen = new { type = "integer", description = "1-based monitor number; omit for the active screen" } },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        int? screen = input.TryGetProperty("screen", out var s) && s.TryGetInt32(out var n) && n >= 1 ? n : null;
        var png = ScreenCapture.CaptureFullPng(screen);
        if (png is null) return Task.FromResult("Couldn't capture the screen.");

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png");
        try { File.WriteAllBytes(path, png); }
        catch (Exception ex) { return Task.FromResult($"Captured the screen but couldn't save it: {ex.Message}"); }
        return Task.FromResult($"Screenshot saved to {path}");
    }
}
