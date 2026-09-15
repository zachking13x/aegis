using System.Windows.Media;

namespace Aegis.App.Theming;

/// <summary>
/// TASK-THEME0: a theme is pure DATA — palette + glow + font + status flavor + which animated
/// background scene to run. The cockpit, overlay, and chat all read their colours/font/glow/animation
/// from the active theme (nothing hardcoded), so switching the active theme reskins everything at once.
/// Adding a future theme = adding one entry to <see cref="Themes.All"/>, not editing every view.
/// (A future per-theme video-loop background can hang off an extra field here — not built yet.)
/// </summary>
public sealed record Theme(
    string Id,
    string Name,
    string Status,            // status-line flavor ("THE WOOD IS QUIET.")
    Color BgBase,
    Color BgSurface,
    Color BgRaised,
    Color AccentPrimary,
    Color AccentSecondary,
    Color Warning,
    Color TextBright,
    Color TextDim,
    Color Glow,
    string Font,
    SceneKind Scene);

/// <summary>Which animated background composition a theme uses (drives ThemeBackground).</summary>
public enum SceneKind { Cyberpunk, DeepWild, Treeline, Canopy, Library, ArcaneStudy }

public static class Themes
{
    private static Color C(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromRgb(
            Convert.ToByte(hex.Substring(0, 2), 16),
            Convert.ToByte(hex.Substring(2, 2), 16),
            Convert.ToByte(hex.Substring(4, 2), 16));
    }

    public const string DefaultId = "commanddeck";

    public static readonly IReadOnlyList<Theme> All = new[]
    {
        // THEME-0 — Command Deck (the default): the green Command Deck palette, so the cockpit sub-views
        // (Chat/Calendar/Files/Knowledge/Settings), overlay, and chat all match the home deck.
        new Theme("commanddeck", "Command Deck", "ONLINE.",
            C("05090B"), C("0A100D"), C("12241A"),
            C("43E07A"), C("7FE6A0"), C("E8A54B"), C("DCF1E1"), C("6E8B77"), C("43E07A"),
            "Segoe UI", SceneKind.Cyberpunk),

        // THEME-1 — Cyberpunk (the original look; preserved exactly).
        new Theme("cyberpunk", "Cyberpunk", "ONLINE.",
            C("07090C"), C("0D1117"), C("161B22"),
            C("00D4FF"), C("33DDFF"), C("FFB020"), C("E6EDF3"), C("8B949E"), C("00D4FF"),
            "Consolas", SceneKind.Cyberpunk),

        // THEME-2 — Deep Wild (abstract forest): VIVID luminous emerald on near-black, serif.
        new Theme("deepwild", "Deep Wild", "THE WOOD IS QUIET.",
            C("050805"), C("0B140D"), C("10261A"),
            C("5BBF7E"), C("7FE6A0"), C("C2803E"), C("E6F3EA"), C("7C9C86"), C("7FE6A0"),
            "Georgia", SceneKind.DeepWild),

        // THEME-3 — Treeline (forest depth): MISTIER, cooler/greyer pine-teal — desaturated vs Deep Wild.
        new Theme("treeline", "Treeline", "THE TREELINE WATCHES.",
            C("070D0C"), C("0E1A18"), C("16302B"),
            C("4FA88C"), C("9FCFC0"), C("B8924A"), C("DCEAE6"), C("7E9A93"), C("9FCFC0"),
            "Georgia", SceneKind.Treeline),

        // THEME-4 — Canopy (overhead forest): LIGHTER, dappled leaf-green + gold (sun through leaves).
        new Theme("canopy", "Canopy", "LIGHT THROUGH THE LEAVES.",
            C("09110A"), C("121C10"), C("24341A"),
            C("9AD158"), C("E6D173"), C("E0A33E"), C("EEF4DC"), C("9CA87E"), C("C8E486"),
            "Georgia", SceneKind.Canopy),

        // THEME-5 — Candlelit Library (warm arcane): amber/gold on warm dark, serif.
        new Theme("library", "Candlelit Library", "THE LIBRARY IS STILL.",
            C("0A0604"), C("14100A"), C("1D160D"),
            C("D4A24E"), C("F0C869"), C("D2691E"), C("F0E6D2"), C("B09A78"), C("F0C869"),
            "Georgia", SceneKind.Library),

        // THEME-6 — Arcane Study (violet magic): purple + gold on violet-black, serif.
        new Theme("arcanestudy", "Arcane Study", "THE STUDY IS STILL.",
            C("070510"), C("110A1F"), C("1A1230"),
            C("B08CE0"), C("E8C869"), C("C2803E"), C("ECE4F5"), C("9A86B0"), C("B08CE0"),
            "Georgia", SceneKind.ArcaneStudy),

        // THEME-7 — Foxfire (autumn pines): warm amber/orange glow over a dark green wood, serif.
        new Theme("foxfire", "Foxfire", "EMBERS IN THE PINES.",
            C("07100A"), C("141C12"), C("2A2416"),
            C("E0892E"), C("F4C152"), C("C2402E"), C("F2E9D8"), C("A09472"), C("F0A040"),
            "Georgia", SceneKind.Treeline),

        // THEME-8 — Emberfall (glowing embers): deep red/orange embers on warm near-black, serif.
        new Theme("emberfall", "Emberfall", "THE EMBERS BREATHE.",
            C("0A0604"), C("160B07"), C("2A130C"),
            C("FF5E3A"), C("FF9D4D"), C("FF3B2E"), C("F5E4D8"), C("A8826E"), C("FF7A45"),
            "Georgia", SceneKind.DeepWild),

        // THEME-9 — Wildfire Grove (green + ember): forest green lit by glowing orange/red, serif.
        new Theme("wildfiregrove", "Wildfire Grove", "THE GROVE GLOWS.",
            C("060D08"), C("0E1A10"), C("1C2E16"),
            C("6FBF4E"), C("FF7A2E"), C("E0432E"), C("E8F0DC"), C("8A9C7E"), C("FF8A3D"),
            "Georgia", SceneKind.Treeline),

        // THEME-10 — Emberwood (Wildfire Grove × Emberfall): a smouldering DEEP-forest-green grove on warm
        // near-black, with a deep orange glow and bold red embers standing out, serif.
        new Theme("emberwood", "Emberwood", "THE GROVE SMOULDERS.",
            C("080A06"), C("12150A"), C("203010"),
            C("3C8A45"), C("E8590C"), C("FF2A14"), C("E8EFD6"), C("8A9476"), C("FF4E0C"),
            "Georgia", SceneKind.Treeline),
    };

    public static Theme ById(string? id) =>
        All.FirstOrDefault(t => t.Id == id) ?? All[0];
}
