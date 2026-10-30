namespace Aegis.Core.Wall;

/// <summary>What the projector wall is FOR right now. Each scene is a different tool, not a different skin.</summary>
public enum WallScene { Home, Morning, Focus, Stream, Kitchen, Workout, Movie, Ambient, Business, Board, Scenery }

public static class WallScenes
{
    /// <summary>Spoken name → scene. Loose on purpose ("cooking", "recipe" and "kitchen" are one scene).</summary>
    public static WallScene? Parse(string? name) => name?.Trim().ToLowerInvariant().Replace(" mode", "").Replace(" scene", "") switch
    {
        "home" or "dashboard" or "default" or "normal" or "main" => WallScene.Home,
        "morning" or "good morning" or "briefing" or "morning brief" => WallScene.Morning,
        "focus" or "work" or "deep work" or "pomodoro" or "study" => WallScene.Focus,
        "stream" or "streaming" or "live" or "twitch" or "chat" or "stream chat" => WallScene.Stream,
        "kitchen" or "cooking" or "cook" or "recipe" => WallScene.Kitchen,
        "workout" or "exercise" or "gym" or "training" => WallScene.Workout,
        "movie" or "movies" or "cinema" or "theater" or "theatre" or "wind down" or "wind-down" or "dim" => WallScene.Movie,
        "ambient" or "art" or "screensaver" or "visualizer" or "music" or "idle" or "chill" => WallScene.Ambient,
        "business" or "command center" or "command centre" or "stats" or "apps" or "my apps" or "ops" => WallScene.Business,
        "scenery" or "scenic" or "nature" or "scene" or "landscape" => WallScene.Scenery,
        "board" or "kanban" or "whiteboard" or "tasks" or "task board" or "todo" or "to do" or "to-do" => WallScene.Board,
        _ => null,
    };

    public static string Label(WallScene s) => s switch
    {
        WallScene.Kitchen => "Kitchen",
        WallScene.Business => "Command Center",
        _ => s.ToString(),
    };
}

/// <summary>The live signals the wall picks its scene from when nobody has pinned one.</summary>
public sealed record WallSignals(DateTime Now, bool Streaming, bool FocusActive, WallScene? StepsScene, TimeSpan Idle);

/// <summary>
/// Auto scene choice. Ordered by how loudly the signal speaks: an active stream or focus session is something
/// Zach explicitly started, so it beats the clock; nobody-at-the-keyboard beats the morning layout because a
/// briefing to an empty room is noise. Movie / Business / Board are only ever chosen by asking.
/// </summary>
public static class WallAutoScene
{
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(20);

    public static WallScene Pick(WallSignals s)
    {
        if (s.Streaming) return WallScene.Stream;
        if (s.FocusActive) return WallScene.Focus;
        if (s.StepsScene is { } steps) return steps;
        if (s.Idle >= AwayAfter) return WallScene.Ambient;
        if (s.Now.Hour is >= 5 and < 10) return WallScene.Morning;
        return WallScene.Home;
    }
}
