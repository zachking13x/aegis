using Aegis.Core.Memory;
using Aegis.Core.Wall;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The wall remembers taste: "mute the scene" sticks, ambient styles switch and rotate (never to a disliked one,
/// mostly to liked ones), and "I like / don't like this one" lands on whatever is actually showing.
/// </summary>
public class WallTasteTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-taste-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _mem;
    private readonly WallDeck _deck = new();
    private readonly List<string> _searched = [];
    private readonly WallCommands _cmds;

    public WallTasteTests()
    {
        _mem = new MemoryStore(_db);
        _cmds = new WallCommands(_deck, () => { }, memory: _mem, findScenery: q => { _searched.Add(q); return "ok"; });
    }

    public void Dispose() { _mem.Dispose(); try { File.Delete(_db); } catch { } }

    [Theory]
    [InlineData("mute the scene")] [InlineData("mute the scenery")] [InlineData("turn off the scene sound")] [InlineData("scene sound off")]
    public void Mute_sticks_and_is_remembered(string phrase)
    {
        Assert.NotNull(_cmds.TryHandle(phrase));
        Assert.True(_deck.SceneryMuted);
        Assert.Equal("true", _mem.GetPreferenceValue(WallCommands.SceneryMutedPref));
        Assert.NotNull(_cmds.TryHandle("unmute the scene"));
        Assert.False(_deck.SceneryMuted);
    }

    [Fact]
    public void Brighter_and_darker_adjust_the_scene_and_are_remembered()
    {
        _deck.SetScenery("fall", ["aaaaaaaaaaa"]);
        var start = _deck.SceneryBrightness;
        Assert.NotNull(_cmds.TryHandle("make it brighter"));
        Assert.Equal(start + 0.15, _deck.SceneryBrightness, 3);
        Assert.NotNull(_cmds.TryHandle("a lot darker"));
        Assert.Equal(start - 0.15, _deck.SceneryBrightness, 3);
        Assert.Equal(_deck.SceneryBrightness.ToString(System.Globalization.CultureInfo.InvariantCulture), _mem.GetPreferenceValue(WallCommands.SceneryBrightnessPref));
        Assert.NotNull(_cmds.TryHandle("reset brightness"));
        Assert.Equal(WallDeck.DefaultBrightness, _deck.SceneryBrightness);
    }

    [Fact]
    public void Bare_brighter_is_not_the_walls_unless_scenery_is_up()
    {
        Assert.Null(_cmds.TryHandle("brighter"));                  // the screen / the TV / someone else's
        Assert.NotNull(_cmds.TryHandle("brighten the scene"));     // explicitly the wall
    }

    [Fact]
    public void Brightness_is_clamped()
    {
        for (var i = 0; i < 20; i++) _cmds.TryHandle("make the scene a lot brighter");
        Assert.Equal(WallDeck.MaxBrightness, _deck.SceneryBrightness);
    }

    [Fact]
    public void Plain_mute_is_left_for_the_volume_route() => Assert.Null(_cmds.TryHandle("mute"));

    [Theory]
    [InlineData("aurora ambient", "aurora")] [InlineData("switch to the northern lights art", "aurora")]
    [InlineData("show me the space visuals", "stars")] [InlineData("put on the fireplace ambient", "embers")]
    public void Ambient_styles_by_name(string phrase, string style)
    {
        Assert.NotNull(_cmds.TryHandle(phrase));
        Assert.Equal(WallScene.Ambient, _deck.Scene);
        Assert.Equal(style, _deck.AmbientStyle);
    }

    [Fact]
    public void Change_the_ambient_picks_a_different_style()
    {
        var before = _deck.AmbientStyle;
        Assert.NotNull(_cmds.TryHandle("change the ambient"));
        Assert.NotEqual(before, _deck.AmbientStyle);
    }

    [Fact]
    public void Rotation_never_lands_on_a_disliked_style_and_favors_liked_ones()
    {
        _deck.AmbientDisliked.UnionWith(["flow", "stars", "waves"]);
        _deck.AmbientLiked.Add("aurora");
        var rng = new Random(7);
        var seen = new Dictionary<string, int>();
        for (var i = 0; i < 200; i++) { var s = _deck.NextAmbient(rng: rng); seen[s] = seen.GetValueOrDefault(s) + 1; }
        Assert.DoesNotContain("flow", seen.Keys);
        Assert.DoesNotContain("stars", seen.Keys);
        Assert.Equal(["aurora", "embers"], seen.Keys.Order().ToArray());
    }

    [Fact]
    public void Ambient_rotates_by_itself_after_a_while_on_screen()
    {
        var t0 = new DateTime(2026, 10, 16, 20, 0, 0, DateTimeKind.Utc);
        _deck.SetScene(WallScene.Ambient, t0);
        _deck.Tick(t0, TimeSpan.FromSeconds(1), null, TimeSpan.Zero, DateTime.Now, null, null);
        var first = _deck.AmbientStyle;
        _deck.Tick(t0.AddMinutes(5), TimeSpan.FromSeconds(1), null, TimeSpan.Zero, DateTime.Now, null, null);
        Assert.Equal(first, _deck.AmbientStyle);
        _deck.Tick(t0.AddMinutes(16), TimeSpan.FromSeconds(1), null, TimeSpan.Zero, DateTime.Now, null, null);
        Assert.NotEqual(first, _deck.AmbientStyle);
    }

    [Fact]
    public void Liking_a_scene_saves_it_and_favorites_play_it_back()
    {
        _deck.SetScenery("fall", ["aaaaaaaaaaa", "bbbbbbbbbbb"]);
        Assert.Contains("favorite", _cmds.TryHandle("I like this one"));
        _deck.StopScenery();
        Assert.NotNull(_cmds.TryHandle("put on one of my favorite scenes"));
        Assert.Equal("aaaaaaaaaaa", _deck.Scenery!.Current);
        Assert.Contains("fall", _cmds.TryHandle("what are my favorite scenes"));
    }

    [Fact]
    public void A_favorite_of_a_kind_with_none_saved_searches_instead()
    {
        Assert.NotNull(_cmds.TryHandle("show me my favorite beach scenes"));
        Assert.Equal(["beach"], _searched);
    }

    [Fact]
    public void Disliking_a_scene_bans_it_and_skips_to_the_next()
    {
        _deck.SetScenery("fall", ["aaaaaaaaaaa", "bbbbbbbbbbb"]);
        Assert.Contains("won't show that one again", _cmds.TryHandle("never show this one again"));
        Assert.Equal("bbbbbbbbbbb", _deck.Scenery!.Current);
        Assert.Contains("aaaaaaaaaaa", _mem.WallDislikes("scene"));
    }

    [Fact]
    public void Disliking_the_ambient_style_switches_away_and_remembers()
    {
        _deck.SetScene(WallScene.Ambient);
        _deck.SetAmbientStyle("waves");
        Assert.NotNull(_cmds.TryHandle("I don't like this"));
        Assert.NotEqual("waves", _deck.AmbientStyle);
        Assert.Contains("waves", _deck.AmbientDisliked);
        Assert.Contains("waves", _mem.WallDislikes("ambient"));
    }

    [Fact]
    public void Likes_only_apply_when_something_likeable_is_showing() =>
        Assert.Null(_cmds.TryHandle("I like this one"));   // Home scene: leave it to the brain
}
