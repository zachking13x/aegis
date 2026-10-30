using Aegis.Core.Wall;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The wall's "watch" side and its camera: movie mode asks which service and only the NEXT answer counts, scenery
/// finds a video from a short ask, "put X on the wall" routes apps vs. services vs. scenes vs. content, and the rep
/// counter needs a full down-and-up to count.
/// </summary>
public class WallWatchTests
{
    private static readonly DateTime T0 = new(2026, 10, 16, 20, 0, 0, DateTimeKind.Utc);

    private sealed class Rig
    {
        public DateTime Now = T0;
        public readonly WallDeck Deck = new();
        public readonly List<string> Opened = [], Thrown = [], Scenes = [];
        public readonly WallCommands Cmds;
        public Rig() => Cmds = new WallCommands(Deck, () => { }, utcNow: () => Now,
            openService: s => { Opened.Add(s.Name); return $"Opening {s.Name}"; },
            throwApp: (a, fresh) => a is "spotify" or "discord" or "microsoft edge" ? Add(Thrown, a + (fresh ? "+new" : "")) : null,
            findScenery: q => Add(Scenes, q));
        private static string Add(List<string> l, string v) { l.Add(v); return "ok"; }
    }

    // ---------- movie mode ----------
    [Theory]
    [InlineData("movie mode")]
    [InlineData("movie time")]
    [InlineData("let's watch a movie")]
    [InlineData("switch the wall to movie")]
    public void Movie_mode_asks_which_service(string phrase)
    {
        var r = new Rig();
        Assert.Contains("Which service", r.Cmds.TryHandle(phrase));
        Assert.Equal(WallScene.Movie, r.Deck.Scene);
        Assert.Equal("Opening Netflix", r.Cmds.TryHandle("netflix"));
        Assert.Equal(["Netflix"], r.Opened);
    }

    [Theory]
    [InlineData("let's do hulu", "Hulu")]
    [InlineData("disney plus please", "Disney+")]
    [InlineData("youtube tv", "YouTube TV")]
    [InlineData("hbo max", "HBO Max")]
    [InlineData("max", "HBO Max")]
    [InlineData("prime video", "Prime Video")]
    public void Service_answers_parse(string answer, string service) => Assert.Equal(service, StreamingServices.Parse(answer)?.Name);

    [Fact]
    public void Only_the_next_answer_counts_and_only_for_a_few_minutes()
    {
        var r = new Rig();
        r.Cmds.TryHandle("movie mode");
        Assert.Null(r.Cmds.TryHandle("what's the weather"));   // not an answer → the question lapses
        Assert.Null(r.Cmds.TryHandle("netflix"));              // so a later bare "netflix" isn't hijacked
        r.Cmds.TryHandle("movie mode");
        r.Now = T0.AddMinutes(4);
        Assert.Null(r.Cmds.TryHandle("hulu"));
        Assert.Empty(r.Opened);
    }

    [Theory]
    [InlineData("put netflix on the projector", "Netflix")]
    [InlineData("open hulu on the wall", "Hulu")]
    [InlineData("throw disney plus up on the wall", "Disney+")]
    public void A_service_by_name_opens_on_the_wall_any_time(string phrase, string service)
    {
        var r = new Rig();
        Assert.NotNull(r.Cmds.TryHandle(phrase));
        Assert.Equal([service], r.Opened);
    }

    // ---------- throw anything ----------
    [Fact]
    public void Put_x_on_the_wall_routes_apps_scenes_and_content()
    {
        var r = new Rig();
        Assert.NotNull(r.Cmds.TryHandle("put spotify on the wall"));
        Assert.Equal(["spotify"], r.Thrown);
        Assert.NotNull(r.Cmds.TryHandle("put the board on the wall"));
        Assert.Equal(WallScene.Board, r.Deck.Scene);
        Assert.Null(r.Cmds.TryHandle("put my schedule on the wall"));   // not an app → brain → show_on_wall
        Assert.Null(r.Cmds.TryHandle("put that on the wall"));          // the answer just given → brain
    }

    [Theory]
    [InlineData("open microsoft edge on all", "microsoft edge+new")]       // what speech-to-text actually heard
    [InlineData("open microsoft edge on the wall", "microsoft edge+new")]  // open = a fresh window
    [InlineData("put microsoft edge on the wall", "microsoft edge")]       // put = the window already open
    public void Open_x_on_the_wall_survives_the_mishearing_and_opens_fresh(string heard, string expected)
    {
        var r = new Rig();
        Assert.NotNull(r.Cmds.TryHandle(heard));
        Assert.Equal([expected], r.Thrown);
    }

    // ---------- scenery ----------
    [Theory]
    [InlineData("put on a fall scene", "fall")]
    [InlineData("show me a beach at sunset scene", "beach at sunset")]
    [InlineData("put up a snowy cabin scene on the projector", "snowy cabin")]
    [InlineData("rainy tokyo scene", "rainy tokyo")]
    public void Scenery_asks_parse(string phrase, string q)
    {
        var r = new Rig();
        Assert.NotNull(r.Cmds.TryHandle(phrase));
        Assert.Equal([q], r.Scenes);
    }

    [Fact]
    public void Scenery_mode_asks_what_kind_then_takes_a_short_answer()
    {
        var r = new Rig();
        Assert.Contains("What kind of scene", r.Cmds.TryHandle("scenery mode"));
        Assert.Equal("ok", r.Cmds.TryHandle("snowy mountains at night"));
        Assert.Equal(["snowy mountains at night"], r.Scenes);
    }

    [Fact]
    public void Next_scene_cycles_candidates_and_never_searches_for_next()
    {
        var r = new Rig();
        Assert.Null(r.Cmds.TryHandle("next scene"));            // nothing playing: not a search for "next"
        Assert.Empty(r.Scenes);
        r.Deck.SetScenery("fall", ["aaaaaaaaaaa", "bbbbbbbbbbb"]);
        Assert.Equal(WallScene.Scenery, r.Deck.Scene);
        Assert.NotNull(r.Cmds.TryHandle("different one"));
        Assert.Equal("bbbbbbbbbbb", r.Deck.Scenery!.Current);
        Assert.Contains("all I found", r.Cmds.TryHandle("next scene"));
        Assert.NotNull(r.Cmds.TryHandle("stop the scenery"));
        Assert.Null(r.Deck.Scenery);
    }

    [Fact]
    public void Scenery_query_and_ids()
    {
        Assert.Equal("fall scenery 4k ambience", Scenery.Query("a fall"));
        Assert.Equal("rainy city walk 4k ambience", Scenery.Query("rainy city walk"));
        var html = """..."videoId":"abcDEF12345","x":1,"videoId":"abcDEF12345","videoId":"ZYX-_987654"...""";
        Assert.Equal(["abcDEF12345", "ZYX-_987654"], Scenery.VideoIds(html));
        Assert.Empty(Scenery.VideoIds("<script>\"videoId\":\"bad\"</script>"));
    }

    [Fact]
    public void Promoted_videos_ahead_of_the_results_are_skipped()
    {
        // The shape of a real results page with an ad slot first (seen live: every tile showed the ad's thumbnail).
        var html = """{"adSlotRenderer":{"x":{"videoId":"AAAAAAAAAAA"}}},{"videoRenderer":{"videoId":"realResult1"}},{"videoRenderer":{"videoId":"realResult2"}}""";
        Assert.Equal(["realResult1", "realResult2"], Scenery.VideoIds(html));
    }

    [Fact]
    public void Dark_videos_go_behind_bright_ones_unless_he_asked_for_dark()
    {
        string[] ids = ["dark1111111", "bright22222", "unknown3333", "dark4444444"];
        var lum = new Dictionary<string, double> { ["dark1111111"] = 0.08, ["bright22222"] = 0.45, ["dark4444444"] = 0.12 };
        Assert.Equal(["bright22222", "unknown3333", "dark1111111", "dark4444444"], Scenery.PreferBright(ids, lum, "fall forest"));
        Assert.Equal(ids, Scenery.PreferBright(ids, lum, "rainy city at night"));
        Assert.Equal(ids, Scenery.PreferBright(ids, lum, "campfire under the stars"));
    }

    // ---------- reps ----------
    private static PoseFrame Knee(double degrees)
    {
        // Hip straight above the knee; ankle rotated to make the knee angle.
        var pts = Enumerable.Repeat((0.5f, 0.5f, 0.1f), 33).ToArray();   // everything else low-visibility
        var rad = degrees * Math.PI / 180;
        pts[PoseFrame.LHip] = (0.5f, 0.3f, 0.99f);
        pts[PoseFrame.LKnee] = (0.5f, 0.5f, 0.99f);
        pts[PoseFrame.LAnkle] = ((float)(0.5 + 0.2 * Math.Sin(rad)), (float)(0.5 - 0.2 * Math.Cos(rad)), 0.99f);
        return new PoseFrame(pts);
    }

    [Fact]
    public void A_squat_counts_only_after_full_depth_and_full_stand()
    {
        var c = new RepCounter(Exercise.Squat);
        foreach (var a in new[] { 175, 140, 120, 140, 175 }) c.Feed(Knee(a));   // half squat: doesn't count
        Assert.Equal(0, c.Count);
        var counted = 0;
        foreach (var a in new[] { 175, 120, 85, 80, 85, 120, 175, 178, 178, 178 }) if (c.Feed(Knee(a))) counted++;
        Assert.Equal(1, c.Count);
        Assert.Equal(1, counted);
    }

    [Fact]
    public void Angle_math() =>
        Assert.Equal(90, RepCounter.Angle((0, 1, 1), (0, 0, 1), (1, 0, 1)), 3);

    [Theory]
    [InlineData("Do 15 squats", Exercise.Squat, 15)]
    [InlineData("Push-ups x 10", Exercise.Pushup, 10)]
    [InlineData("20 jumping jacks", Exercise.JumpingJack, 20)]
    [InlineData("Bicep curls, 12 reps", Exercise.Curl, 12)]
    public void Workout_steps_name_the_exercise_and_target(string step, Exercise ex, int target)
    {
        Assert.Equal(ex, RepCounter.ExerciseIn(step));
        Assert.Equal(target, RepCounter.TargetIn(step));
    }

    [Fact]
    public void A_plank_is_not_countable() => Assert.Null(RepCounter.ExerciseIn("Hold a plank for 45 seconds"));

    [Fact]
    public void The_deck_counts_reps_on_workout_steps_and_calls_the_target()
    {
        var deck = new WallDeck();
        deck.StartSteps("Legs", ["Do 2 squats", "Hold a plank 30 seconds"], WallScene.Workout);
        Assert.NotNull(deck.Reps);
        Assert.Equal(2, deck.RepTarget);
        string? said = null;
        for (var rep = 0; rep < 2; rep++)
            foreach (var a in new[] { 175, 80, 80, 80, 175, 175, 175 }) said = deck.FeedPose(Knee(a)) ?? said;
        Assert.Contains("That's 2", said);
        deck.MoveSteps(s => s.Next());
        Assert.Null(deck.Reps);                                 // the plank isn't counted
    }

    // ---------- presence ----------
    [Fact]
    public void Seen_on_camera_means_not_away_even_with_an_idle_keyboard()
    {
        var deck = new WallDeck();
        var afternoon = new DateTime(2026, 10, 16, 15, 0, 0);
        deck.Tick(T0, TimeSpan.FromSeconds(1), null, TimeSpan.FromHours(1), afternoon, null, null);
        Assert.Equal(WallScene.Ambient, deck.Scene);
        deck.SetPresence(true, T0);
        deck.Tick(T0, TimeSpan.FromSeconds(1), null, TimeSpan.FromHours(1), afternoon, null, null);
        Assert.Equal(WallScene.Home, deck.Scene);
    }

    [Fact]
    public void Coming_back_after_a_while_is_noticed()
    {
        var deck = new WallDeck();
        deck.SetPresence(true, T0);
        deck.SetPresence(false, T0.AddMinutes(1));
        deck.SetPresence(true, T0.AddMinutes(30));
        Assert.Equal("Welcome back", deck.Activity[0].Text);
    }
}
