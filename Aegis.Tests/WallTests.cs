using System.Text.Json;
using Aegis.Core.Audio;
using Aegis.Core.Memory;
using Aegis.Core.Routing;
using Aegis.Core.Tools;
using Aegis.Core.Wall;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// The projector wall: scenes pick themselves sensibly, cards number their items and keep links openable, "next"
/// means the next STEP while a recipe is up (not the next track), focus drift is counted honestly and nudges once,
/// and the board is real data. The page itself is verified live.
/// </summary>
public class WallTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"aegis-wall-{Guid.NewGuid():N}.db");
    private static readonly DateTime T0 = new(2026, 10, 16, 14, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { File.Delete(_db); } catch { } }

    // ---------- scenes ----------
    [Theory]
    [InlineData("cooking", WallScene.Kitchen)]
    [InlineData("recipe mode", WallScene.Kitchen)]
    [InlineData("command center", WallScene.Business)]
    [InlineData("kanban", WallScene.Board)]
    [InlineData("wind down", WallScene.Movie)]
    [InlineData("Focus", WallScene.Focus)]
    [InlineData("visualizer", WallScene.Ambient)]
    public void Scene_names_parse_loosely(string spoken, WallScene expected) => Assert.Equal(expected, WallScenes.Parse(spoken));

    [Fact]
    public void Unknown_scene_is_null() => Assert.Null(WallScenes.Parse("on"));

    [Fact]
    public void Auto_scene_follows_the_loudest_signal()
    {
        var morning = new DateTime(2026, 10, 16, 7, 30, 0);
        var afternoon = new DateTime(2026, 10, 16, 15, 0, 0);
        Assert.Equal(WallScene.Morning, WallAutoScene.Pick(new(morning, false, false, null, TimeSpan.Zero)));
        Assert.Equal(WallScene.Home, WallAutoScene.Pick(new(afternoon, false, false, null, TimeSpan.Zero)));
        Assert.Equal(WallScene.Ambient, WallAutoScene.Pick(new(afternoon, false, false, null, TimeSpan.FromMinutes(25))));
        Assert.Equal(WallScene.Kitchen, WallAutoScene.Pick(new(afternoon, false, false, WallScene.Kitchen, TimeSpan.FromHours(1))));
        // A running stream beats everything — even a focus block and the morning layout.
        Assert.Equal(WallScene.Stream, WallAutoScene.Pick(new(morning, true, true, null, TimeSpan.Zero)));
        Assert.Equal(WallScene.Focus, WallAutoScene.Pick(new(morning, false, true, null, TimeSpan.Zero)));
    }

    [Fact]
    public void A_pinned_scene_lets_go_after_three_hours()
    {
        var deck = new WallDeck();
        deck.SetScene(WallScene.Movie, T0);
        deck.Tick(T0.AddHours(1), TimeSpan.FromSeconds(1), null, TimeSpan.Zero, new DateTime(2026, 10, 16, 15, 0, 0), null, null);
        Assert.Equal(WallScene.Movie, deck.Scene);
        deck.Tick(T0.AddHours(3.1), TimeSpan.FromSeconds(1), null, TimeSpan.Zero, new DateTime(2026, 10, 16, 15, 0, 0), null, null);
        Assert.False(deck.IsPinned);
        Assert.Equal(WallScene.Home, deck.Scene);
    }

    // ---------- cards ----------
    [Fact]
    public void List_card_splits_headline_detail_and_trailing_link()
    {
        var c = WallCard.From("Laptops", "list",
            "1. Framework 13 — repairable, great keyboard https://frame.work\n- ThinkPad X1 — light\n• MacBook Air");
        Assert.Equal("list", c.Kind);
        Assert.Equal(3, c.Items.Count);
        Assert.Equal("Framework 13", c.Items[0].Text);
        Assert.Equal("repairable, great keyboard", c.Items[0].Detail);
        Assert.Equal("https://frame.work", c.Items[0].Url);
        Assert.Null(c.Items[1].Url);
        Assert.Equal("MacBook Air", c.Items[2].Text);
    }

    [Fact]
    public void Chart_card_reads_numbers_and_falls_back_to_a_list()
    {
        var c = WallCard.From("Installs", "chart", "Mon: 12\nTue: 1,240\nWed: 3.5k");
        Assert.Equal("chart", c.Kind);
        Assert.Equal(new double?[] { 12, 1240, 3.5 }, c.Items.Select(i => i.Value).ToArray());
        Assert.Equal("list", WallCard.From("x", "chart", "no numbers here\nnone").Kind);
    }

    [Fact]
    public void Diagram_kind_is_inferred_from_mermaid_source()
    {
        var c = WallCard.From("Flow", null, null, diagram: "flowchart LR\nA-->B");
        Assert.Equal("diagram", c.Kind);
        Assert.Equal("flowchart LR\nA-->B", c.Diagram);
    }

    [Fact]
    public void Describe_numbers_items_for_the_brain()
    {
        var c = WallCard.From("Picks", "list", "Alpha\nBeta");
        Assert.Equal("'Picks' (list): 1. Alpha; 2. Beta", c.Describe());
    }

    // ---------- numbered targets ----------
    [Theory]
    [InlineData("open 3", 3)]
    [InlineData("open number two", 2)]
    [InlineData("open the third one", 3)]
    [InlineData("play the second one", 2)]
    [InlineData("number 4", 4)]
    [InlineData("go to 1", 1)]
    [InlineData("open to", 2)]
    public void Open_targets_parse(string spoken, int n) => Assert.Equal(n, WallTargets.ParseOpen(spoken));

    [Theory]
    [InlineData("open chrome")]
    [InlineData("tell me more about 3")]
    [InlineData("open the door")]
    public void Non_targets_do_not_parse(string spoken) => Assert.Null(WallTargets.ParseOpen(spoken));

    // ---------- steps ----------
    [Fact]
    public void Steps_move_and_clamp()
    {
        var s = new StepsSession("Pasta", ["Boil water", "Add pasta", "Drain"], 0, WallScene.Kitchen);
        Assert.Equal("Step 1 of 3: Boil water", s.Spoken);
        s = s.Back();
        Assert.Equal(0, s.Index);
        s = s.Next().Next().Next();
        Assert.Equal(2, s.Index);
        Assert.True(s.AtEnd);
        Assert.Equal("Add pasta", s.Goto(2).Current);
    }

    [Theory]
    [InlineData("Simmer for 10 minutes", 10 * 60)]
    [InlineData("Bake 8-10 min until golden", 8 * 60)]
    [InlineData("Rest 1 hour", 3600)]
    [InlineData("Hold the plank 45 seconds", 45)]
    public void Step_durations_are_found(string step, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), StepsSession.DurationIn(step));

    [Fact]
    public void Step_without_a_duration_has_none() => Assert.Null(StepsSession.DurationIn("Season to taste"));

    // ---------- focus ----------
    [Theory]
    [InlineData("chrome", "Funny cats - YouTube - Google Chrome", "YouTube")]
    [InlineData("msedge", "r/csharp - Reddit", "Reddit")]
    [InlineData("FortniteClient-Win64-Shipping", "Fortnite", "Fortnite")]
    [InlineData("devenv", "Aegis - YouTube integration.cs", null)]   // not a browser: a title mention isn't drift
    [InlineData("chrome", "Microsoft Learn - .NET docs", null)]
    public void Drift_is_classified(string proc, string title, string? expected) => Assert.Equal(expected, FocusDrift.Classify(proc, title));

    [Fact]
    public void Drift_accumulates_and_nudges_once_per_episode()
    {
        var f = new FocusSession("the wall", T0, TimeSpan.FromMinutes(25));
        string? nudge = null;
        var now = T0;
        for (var i = 0; i < 200; i++)
        {
            now = now.AddSeconds(1);
            (f, var n) = f.Tick(now, TimeSpan.FromSeconds(1), "Reddit");
            if (n is not null) { Assert.Null(nudge); nudge = n; }   // exactly one nudge
        }
        Assert.NotNull(nudge);
        Assert.Contains("Reddit", nudge);
        Assert.Equal(200, (int)f.Drift.TotalSeconds);

        (f, _) = f.Tick(now.AddSeconds(1), TimeSpan.FromSeconds(1), null);   // back to work resets the episode
        Assert.False(f.Nudged);
        Assert.Null(f.DriftingOn);
    }

    [Fact]
    public void A_finished_focus_block_speaks_its_summary()
    {
        var deck = new WallDeck();
        deck.StartFocus("taxes", TimeSpan.FromMinutes(25), T0);
        var say = deck.Tick(T0.AddMinutes(26), TimeSpan.FromSeconds(1), null, TimeSpan.Zero, DateTime.Now, null, null);
        Assert.Single(say);
        Assert.Contains("taxes", say[0]);
        Assert.Null(deck.Focus);
    }

    // ---------- voice commands (through the real router) ----------
    private (LocalIntentRouter Router, WallDeck Deck, List<string> Opened, MemoryStore Mem) Rig(Func<bool, string?>? throwWin = null)
    {
        var deck = new WallDeck();
        var opened = new List<string>();
        var mem = new MemoryStore(_db);
        var cmds = new WallCommands(deck, () => { }, u => { opened.Add(u); return "ok"; }, throwWin, mem, utcNow: () => T0);
        var router = new LocalIntentRouter(new AppResolver(), new SetVolumeTool(), new MediaControlTool(),
            new SystemStatsTool(new HardwareMonitor()), memory: mem, wall: cmds.TryHandle);
        return (router, deck, opened, mem);
    }

    [Fact]
    public void Next_means_next_step_while_a_recipe_is_up()
    {
        var (router, deck, _, mem) = Rig();
        using var _m = mem;
        deck.StartSteps("Pasta", ["Boil water", "Add pasta"], WallScene.Kitchen);
        Assert.True(router.TryMatch("next", out var reply));
        Assert.Equal("Step 2 of 2: Add pasta", reply);
        Assert.True(router.TryMatch("Next.", out reply));
        Assert.Contains("last step", reply);
        Assert.True(router.TryMatch("go back", out reply));
        Assert.StartsWith("Step 1", reply);
        Assert.True(router.TryMatch("all done", out _));
        Assert.Null(deck.Steps);
    }

    [Fact]
    public void Open_n_opens_a_linked_item_and_leaves_plain_items_to_the_brain()
    {
        var (router, deck, opened, mem) = Rig();
        using var _m = mem;
        deck.ShowCard(WallCard.From("Picks", "list", "Alpha https://a.example\nBeta"));
        Assert.True(router.TryMatch("open 1", out var reply));
        Assert.Equal(["https://a.example"], opened);
        Assert.Contains("Alpha", reply);
        // Item 2 has no link: not the wall's call — must not be swallowed (the brain resolves it from context).
        var cmds = new WallCommands(deck, () => { }, u => "ok");
        Assert.Null(cmds.TryHandle("open 2"));
    }

    [Theory]
    [InlineData("switch the wall to focus", WallScene.Focus)]
    [InlineData("put the projector on cooking mode", WallScene.Kitchen)]
    [InlineData("stream mode on the wall", WallScene.Stream)]
    [InlineData("show me the board", WallScene.Board)]
    [InlineData("movie time", WallScene.Movie)]
    public void Scene_commands_pin_the_scene(string spoken, WallScene expected)
    {
        var (router, deck, _, mem) = Rig();
        using var _m = mem;
        Assert.True(router.TryMatch(spoken, out _));
        Assert.Equal(expected, deck.Scene);
        Assert.True(deck.IsPinned);
    }

    [Fact]
    public void Turning_the_wall_on_is_not_mistaken_for_a_scene()
    {
        var deck = new WallDeck();
        var cmds = new WallCommands(deck, () => { });
        Assert.Null(cmds.TryHandle("turn the wall on"));
        Assert.Null(cmds.TryHandle("put my schedule on the wall"));   // content, for the brain + show_on_wall
    }

    [Fact]
    public void Focus_starts_with_length_and_task()
    {
        var (router, deck, _, mem) = Rig();
        using var _m = mem;
        Assert.True(router.TryMatch("start a focus session for 45 minutes on the wall scenes", out var reply));
        Assert.Equal("the wall scenes", deck.Focus!.Task);
        Assert.Equal(TimeSpan.FromMinutes(45), deck.Focus.Length);
        Assert.Contains("45", reply);
        Assert.True(router.TryMatch("stop focus", out _));
        Assert.Null(deck.Focus);
    }

    [Fact]
    public void Throw_this_goes_to_the_window_but_bare_that_goes_to_the_brain()
    {
        var calls = new List<bool>();
        var deck = new WallDeck();
        var cmds = new WallCommands(deck, () => { }, throwWindow: on => { calls.Add(on); return "ok"; });
        Assert.NotNull(cmds.TryHandle("put this on the wall"));
        Assert.NotNull(cmds.TryHandle("throw this video up on the projector"));
        Assert.NotNull(cmds.TryHandle("bring it back"));
        Assert.Null(cmds.TryHandle("put that on the wall"));
        Assert.Equal([true, true, false], calls);
    }

    [Fact]
    public void Board_by_voice_is_real_data()
    {
        var (router, _, _, mem) = Rig();
        using var _m = mem;
        Assert.True(router.TryMatch("add wall touch calibration to the board", out _));
        Assert.True(router.TryMatch("add ship 1.0.108 to my board", out _));
        Assert.True(router.TryMatch("move wall touch to doing", out var reply));
        Assert.Contains("doing", reply);
        Assert.True(router.TryMatch("mark ship 1.0.108 as done", out _));
        var cards = mem.BoardCards();
        Assert.Equal("doing", cards.Single(c => c.Text.StartsWith("wall")).Column);
        Assert.Equal("done", cards.Single(c => c.Text.StartsWith("ship")).Column);
        Assert.True(router.TryMatch("clear the done column", out _));
        Assert.Single(mem.BoardCards());
        // A move for a card that doesn't exist must fall through, not claim success.
        Assert.False(new WallCommands(new WallDeck(), () => { }, memory: mem).TryHandle("move the couch to done") is not null);
    }

    [Fact]
    public void Board_find_prefers_the_tightest_match()
    {
        using var m = new MemoryStore(_db);
        m.BoardAdd("build the wall touch calibration");
        m.BoardAdd("build the wall");
        Assert.Equal("build the wall", m.BoardFind("the wall")!.Text);
    }

    [Fact]
    public void Twitch_channel_is_remembered()
    {
        var (router, _, _, mem) = Rig();
        using var _m = mem;
        Assert.True(router.TryMatch("my twitch channel is Zach_Plays", out _));
        Assert.Equal("zach_plays", mem.GetPreferenceValue(WallCommands.TwitchPref));
    }

    // ---------- show_on_wall tool ----------
    [Fact]
    public async Task Show_on_wall_puts_a_card_up_and_turns_the_wall_on()
    {
        var deck = new WallDeck();
        var on = 0;
        var tool = new ShowOnWallTool(deck, () => on++);
        using var doc = JsonDocument.Parse("""{"title":"Options","kind":"list","content":"A https://a.example\nB"}""");
        var reply = await tool.ExecuteAsync(doc.RootElement);
        Assert.Equal(1, on);
        Assert.Equal("Options", deck.Card!.Title);
        Assert.Contains("1 openable", reply);
    }

    [Fact]
    public async Task Show_on_wall_rejects_non_https_images()
    {
        using var doc = JsonDocument.Parse("""{"title":"x","kind":"image","image_url":"file:///C:/secret.png"}""");
        var deck = new WallDeck();
        Assert.Contains("https", await new ShowOnWallTool(deck, () => { }).ExecuteAsync(doc.RootElement));
        Assert.Null(deck.Card);
    }

    // ---------- sources ----------
    [Fact]
    public void Twitch_privmsg_parses_with_tags()
    {
        var m = TwitchChat.Parse("@badge-info=;color=#FF4500;display-name=Night\\sOwl;emotes= :nightowl!nightowl@nightowl.tmi.twitch.tv PRIVMSG #zach :gg that was clean");
        Assert.Equal(new WallChat("Night Owl", "#FF4500", "gg that was clean"), m);
        Assert.Null(TwitchChat.Parse(":tmi.twitch.tv 001 justinfan123 :Welcome, GLHF!"));
        Assert.Equal("waves", TwitchChat.Parse(":a!a@a.tmi.twitch.tv PRIVMSG #z :\u0001ACTION waves\u0001")!.Text);
    }

    [Fact]
    public void Obs_log_says_live_only_between_start_and_stop()
    {
        const string file = "2026-10-16 08-39-08.txt";
        Assert.Null(ObsLive.Parse(file, ["08:39:11.688: ==== Startup complete ====="]));   // OBS open ≠ live
        Assert.Equal(new DateTime(2026, 10, 16, 14, 4, 27, 188),
            ObsLive.Parse(file, ["08:44:05.430: ==== Streaming Start =====", "08:44:15.534: ==== Streaming Stop ======", "14:04:27.188: ==== Streaming Start ====="]));
        Assert.Null(ObsLive.Parse(file, ["09:00:00.000: ==== Streaming Start =====", "10:00:00.000: ==== Streaming Stop ======"]));
        // A session that started at night and went live after midnight is dated the next day.
        Assert.Equal(new DateTime(2026, 10, 17, 0, 30, 0), ObsLive.Parse("2026-10-16 22-00-00.txt", ["00:30:00.000: ==== Streaming Start ====="]));
    }

    [Fact]
    public void Git_status_parses_branch_ahead_behind_and_dirty()
    {
        var (branch, dirty, ahead, behind) = BusinessPulse.ParseStatus("## main...origin/main [ahead 2, behind 1]\n M a.cs\n?? b.cs\n");
        Assert.Equal(("main", 2, 2, 1), (branch, dirty, ahead, behind));
        Assert.Equal(("dev", 0, 0, 0), BusinessPulse.ParseStatus("## dev\n"));
    }

    [Fact]
    public void Telemetry_rows_parse()
    {
        using var doc = JsonDocument.Parse("""{"tables":[{"rows":[[41,17,"e"],[3,0,"x"]]}]}""");
        var t = BusinessPulse.ParseTelemetry(doc.RootElement);
        Assert.Equal((41L, 17L, 3L), (t.Sessions, t.Users, t.Exceptions));
    }

    [Fact]
    public void Audio_bands_put_a_bass_tone_in_the_low_bands()
    {
        var mags = new float[1024];
        mags[4] = 1;  // 48kHz/2/1024 ≈ 23.4 Hz per bin → bin 4 ≈ 94 Hz
        var bands = LoopbackBands.Bin(mags, 48000);
        Assert.Equal(LoopbackBands.BandCount, bands.Length);
        Assert.True(bands.Take(4).Max() > 0);
        Assert.Equal(0, bands.Skip(8).Max());
    }
}
