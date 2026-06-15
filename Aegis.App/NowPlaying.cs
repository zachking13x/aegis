using Windows.Media.Control;

namespace Aegis.App;

/// <summary>
/// TASK-41 live now-playing via the Windows global media session (GSMTC) — the same
/// source the volume flyout uses. Works with Spotify, browsers, any media app.
/// </summary>
public static class NowPlaying
{
    public static async Task<string?> GetAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager.GetCurrentSession();
            if (session is null) return null;

            var props = await session.TryGetMediaPropertiesAsync();
            var title = props.Title;
            if (string.IsNullOrWhiteSpace(title)) return null;

            var artist = props.Artist;
            return string.IsNullOrWhiteSpace(artist) ? title : $"{artist} — {title}";
        }
        catch
        {
            return null; // no session / no permission — panel shows "—"
        }
    }
}
