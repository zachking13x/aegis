using System.Text.RegularExpressions;
using Aegis.Core.Memory;

namespace Aegis.Core.Wall;

/// <summary>
/// The wall's zero-token voice commands — "next", "open 3", "wall to focus", "put this on the wall". Run FIRST by
/// the router so that while a recipe is up, "next" means the next step rather than the next track. Every handler
/// returns null when it isn't its moment (no steps running, item 3 has no link…) so the utterance falls through to
/// the normal routes and then the brain, which sees the wall in its context and can resolve it there.
/// All of it is benign display/navigation; nothing here deletes or sends.
/// </summary>
public sealed class WallCommands(
    WallDeck deck,
    Action ensureWall,
    Func<string, string>? openUrl = null,
    Func<bool, string?>? throwWindow = null,
    MemoryStore? memory = null,
    Action<string>? twitchChannel = null,
    Func<DateTime>? utcNow = null,
    Func<StreamingService, string>? openService = null,
    Func<string, bool, string?>? throwApp = null,
    Func<string, string>? findScenery = null,
    Action? openPicker = null)
{
    // A question the wall just asked ("which service?" / "what kind of scene?"). Only the very NEXT utterance can
    // answer it, and only within a few minutes — so a later "hulu" in some other conversation isn't hijacked.
    private enum Ask { None, Service, Scenery }
    private Ask _ask;
    private DateTime _askUntil;
    private static readonly TimeSpan AskFor = TimeSpan.FromMinutes(3);

    public const string TwitchPref = "twitch channel";
    public static readonly TimeSpan DefaultFocus = TimeSpan.FromMinutes(25);

    private static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StepNext = R(@"^(ok(ay)? |alright )?(next|next step|next one|what'?s next|go on|continue|keep going|done,? next)$");
    private static readonly Regex StepBack = R(@"^(go )?(back|previous|previous step|last step|step back|go back a step)$");
    private static readonly Regex StepRepeat = R(@"^(repeat|repeat (that|the step)|again|say (that|it) again|what step( am i on)?|where (am i|was i)|read (it|the step)( again)?)$");
    private static readonly Regex StepRestart = R(@"^(start over|restart|from the top|back to the (start|beginning))$");
    private static readonly Regex StepGoto = R(@"^(go to |skip to |jump to )?step (?<n>\w+)$");
    private static readonly Regex StepDone = R(@"^(all done|done cooking|done with (the )?(recipe|steps|workout)|finished cooking|(stop|close|end|exit) (the )?(recipe|steps|workout|cooking))$");

    private static readonly Regex ClearWall = R(@"^(clear|wipe|empty|reset|clean)( off)? (the )?(wall|projector)$");
    private static readonly Regex SceneAuto = R(@"^(let the (wall|projector) (pick|choose|decide)|(set |put |switch )?(the )?(wall|projector) (to |on |back to )?auto(matic)?( mode)?)$");
    private static readonly Regex SceneSet = R(@"^(switch|set|change|turn|put|flip|go)( the)? (wall|projector)( over)?( to| into| in| on)?( the)? (?<s>[a-z' -]+?)( mode| scene| view)?$");
    private static readonly Regex SceneOnWall = R(@"^(show |put |start |open )?(the )?(?<s>[a-z' -]+?) (mode|scene|view) on (the )?(wall|projector)$");
    private static readonly Regex SceneShow = R(@"^(show|open|pull up|bring up)( me)?( the| my)? (?<s>command cent(er|re)|business (wall|dashboard|view)|board|task board|kanban|whiteboard)( on the (wall|projector))?$");
    private static readonly Regex MovieTime = R(@"^(movie (time|night|mode)|(start|enter|turn on|go to|switch to) (the )?movie mode|let'?s watch (a movie|something|a show|tv)|i want to watch (a movie|something|a show|tv))$");

    private static readonly Regex FocusStart = R(@"^(start|begin|let'?s (do|start)|time for|kick off|give me)( a| an)? (focus|deep work|pomodoro|work) (session|block|sprint|timer)( for (?<m>\d+) ?(?<u>min(ute)?s?|hours?|hrs?))?( on (?<t>.+))?$");
    private static readonly Regex FocusOn = R(@"^focus on (?<t>.+?) for (?<m>\d+) ?(?<u>min(ute)?s?|hours?|hrs?)$");
    private static readonly Regex FocusStop = R(@"^(stop|end|cancel|finish|quit|kill)( the| my)? (focus|deep work|pomodoro)( session| block| sprint| timer)?$");
    private static readonly Regex FocusLeft = R(@"^(how (much|long)( focus)? (time )?(is )?left|how long (do i have )?left|time left)$");

    // "this" = the window in front of you. "put THAT on the wall" right after an answer usually means the answer,
    // so bare that/it goes to the brain, which has both show_on_wall and wall_window and knows what was just said.
    private static readonly Regex Throw = R(@"^(put|throw|send|move|cast|fling|toss|push)( this( window| app| tab| video)?|( that| it)( window| app| tab| video)) ((on|to|onto|up on|over to|on to) (the )?(wall|projector|big screen)|on (the )?all)$");
    private static readonly Regex Return = R(@"^((bring|pull|get|move|take)( this| that| it| the window)? (back|down)( from the (wall|projector))?( here)?|(take|get) (it|that|this) off the (wall|projector))$");

    private static readonly Regex AppInsights = R(@"^set (my )?app ?insights( api)? key( to)?[:\s]+(?<id>[0-9a-f-]{36})[\s,]+(?<key>\S{20,})$");
    private static readonly Regex Twitch =R(@"^my twitch (channel|name|username|handle|account) is (?<c>[a-z0-9_]{3,25})$");

    private static readonly Regex BoardAdd = R(@"^(add|put) (?<t>.+?) (to|on) (the|my) (board|task board|kanban)( under (?<c>[a-z -]+))?$");
    private static readonly Regex BoardMove = R(@"^move (?<t>.+?) to (?<c>to ?do|doing|in progress|done|finished)( on the board)?$");
    private static readonly Regex BoardMark = R(@"^(mark|set) (?<t>.+?) (as )?(?<c>done|finished|complete|in progress|doing)$");
    private static readonly Regex BoardSweep = R(@"^(clear|sweep|clean)( out)? (the )?done( column| cards)?( (off|on|from) the board)?$");

    private DateTime Now => utcNow?.Invoke() ?? DateTime.UtcNow;

    /// <summary>Handle a normalized utterance, or null to let it fall through. <paramref name="raw"/> keeps the
    /// original casing for the one thing normalizing would break: a pasted API key.</summary>
    public string? TryHandle(string text, string? raw = null)
    {
        var t = text.Trim();
        if (t.Length == 0) return null;
        return Answer(t) ?? Steps(t) ?? Open(t) ?? Taste(t) ?? Scenes(t) ?? Watch(t) ?? Focus(t) ?? Windows(t) ?? Board(t) ?? Prefs(t, (raw ?? text).Trim().TrimEnd('.'));
    }

    public const string SceneryMutedPref = "scenery muted";

    private static readonly Regex Mute = R(@"^((mute|silence|quiet)( the)? (scene|scenery|video|nature)( sound| audio)?|(turn off|kill|cut)( the)? (scene|scenery|video) (sound|audio)|(scene|scenery) sound off)$");
    private static readonly Regex Unmute = R(@"^((unmute)( the)? (scene|scenery|video|nature)( sound| audio)?|turn on( the)? (scene|scenery|video) (sound|audio)|(scene|scenery) sound on)$");
    private static readonly Regex Like = R(@"^((i )?(really )?(like|love) (this|that)( one| scene| video| style| look)?|(save|favorite|favourite|star|keep) (this|that)( one| scene| video| style)?( to (my )?favou?rites)?|(this|that)( one)?('s| is) (good|great|nice|awesome|a keeper|my favou?rite)|add (this|that)( one)? to (my )?favou?rites)$");
    private static readonly Regex Dislike = R(@"^((i )?(don'?t|do not) (like|love) (this|that)( one| scene| video| style)?|(never|don'?t) show (me )?(this|that)( one)?( again)?|(this|that)( one)? (sucks|is bad|is ugly|is boring)|(skip|ban|block) (this|that)( one)?( forever)?|not (this|that) one( again)?|i hate (this|that)( one)?)$");
    private static readonly Regex Favorites = R(@"^(put on|show( me)?|play|pull up|give me)( one of)? my favou?rite (?<q>[a-z' -]+ )?(scenes?|scenery|videos?)$");
    private static readonly Regex ListFavorites = R(@"^(what are|list|tell me) my favou?rite (scenes|scenery|ambient styles|styles)$");
    private static readonly Regex AmbientNext = R(@"^(change|switch|next|different|new|another|swap)( the)? (ambient|ambient scene|ambient art|art|visuals?|ambient style)$|^(change|switch) (it|the art) up$");
    private static readonly Regex AmbientNamed = R(@"^(switch( the wall)? to |show( me)? |put on |go to )?(the |an? )?(?<s>[a-z ]+?) (ambient|art|visuals?|style)$");

    /// <summary>Mute, ambient styles, and his likes/dislikes for what's on the wall.</summary>
    public const string SceneryBrightnessPref = "scenery brightness";
    private const string SceneWord = @"(scene|scenery|video|wall|picture|image|projector)";
    private static readonly Regex Brighter = R(@"^((make|turn|get) )?(it|this|the " + SceneWord + @")? ?(a (bit|little|lot) )?(brighter|lighter|less dark)$|^(brighten|lighten)( up)?( the)? ?(" + SceneWord + @"|it|this)?( up)?$|^turn (up )?the (" + SceneWord + @" )?brightness( up)?$");
    private static readonly Regex Dimmer = R(@"^((make|turn|get) )?(it|this|the " + SceneWord + @")? ?(a (bit|little|lot) )?(darker|dimmer|less bright)$|^(dim|darken)( down)?( the)? ?(" + SceneWord + @"|it|this)?( down)?$|^turn (down )?the (" + SceneWord + @" )?brightness( down)?$");
    private static readonly Regex ResetBright = R(@"^(reset|normal|default)( the)? (" + SceneWord + @" )?brightness$|^(normal|default) brightness$");

    private static readonly Regex OpenPicker =R(@"^(open|show|pull up|bring up)( me)?( the)? (wall|scenery|scene|ambient) (picker|menu|tab|chooser|options)$");

    private string? Taste(string t)
    {
        if (openPicker is not null && OpenPicker.IsMatch(t)) { openPicker(); return "Here's the Wall tab — click a scene or a style."; }

        // Brightness: a bare "brighter" only means the wall while scenery is on it (otherwise it's someone else's —
        // the screen, the TV); "brighten the scene" always does.
        var bright = Brighter.IsMatch(t) ? 1 : Dimmer.IsMatch(t) ? -1 : ResetBright.IsMatch(t) ? 0 : (int?)null;
        if (bright is { } dir && (deck.Scene == WallScene.Scenery || Regex.IsMatch(t, @"\b" + SceneWord + @"\b")))
        {
            var step = t.Contains("a lot") ? 0.3 : 0.15;
            var b = deck.SetSceneryBrightness(dir == 0 ? WallDeck.DefaultBrightness : deck.SceneryBrightness + dir * step);
            memory?.SetPreference(SceneryBrightnessPref, b.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return dir == 0 ? "Brightness back to normal." :
                   b >= WallDeck.MaxBrightness && dir > 0 ? "That's as bright as I can push it — the projector's own brightness setting is next." :
                   b <= WallDeck.MinBrightness && dir < 0 ? "That's as dim as it goes." :
                   dir > 0 ? "Brighter." : "Dimmer.";
        }
        if (Mute.IsMatch(t))
        {
            deck.SetSceneryMuted(true);
            memory?.SetPreference(SceneryMutedPref, "true");
            return deck.Scenery is null ? "Scenes will play silently from now on." : "Scene muted — it'll stay quiet for later scenes too.";
        }
        if (Unmute.IsMatch(t))
        {
            deck.SetSceneryMuted(false);
            memory?.SetPreference(SceneryMutedPref, "false");
            return "Scene sound's back on.";
        }

        if (AmbientNext.IsMatch(t))
        {
            ensureWall();
            if (deck.Scene != WallScene.Ambient) deck.SetScene(WallScene.Ambient, Now);
            return $"Ambient's on {AmbientStyles.Label(deck.NextAmbient(Now))} now.";
        }
        if (AmbientNamed.Match(t) is { Success: true } an && AmbientStyles.Parse(an.Groups["s"].Value) is { } style)
        {
            ensureWall();
            deck.SetScene(WallScene.Ambient, Now);
            deck.SetAmbientStyle(style, Now);
            return $"Ambient's on {AmbientStyles.Label(style)}.";
        }

        if (memory is not null && ListFavorites.IsMatch(t))
        {
            if (t.Contains("styles") || t.Contains("ambient"))
            {
                var liked = memory.WallTastes("ambient", 1).Select(x => AmbientStyles.Label(x.Id)).ToList();
                return liked.Count == 0 ? "No favorite ambient styles yet — say \"I like this one\" while one's up." : $"Your favorite ambient styles: {string.Join(", ", liked)}.";
            }
            var favs = memory.WallTastes("scene", 1);
            return favs.Count == 0 ? "No favorite scenes yet — say \"I like this one\" while a scene's playing."
                : $"You've saved {favs.Count} scene{(favs.Count == 1 ? "" : "s")}: {string.Join(", ", favs.Select(f => f.Label ?? "untitled").Distinct())}.";
        }
        if (memory is not null && Favorites.Match(t) is { Success: true } fm)
        {
            var q = fm.Groups["q"].Value.Trim();
            var favs = memory.WallTastes("scene", 1)
                .Where(f => q.Length == 0 || (f.Label ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (favs.Count == 0)
                return q.Length == 0 ? "You haven't saved any scenes yet — say \"I like this one\" while one's playing."
                                     : findScenery?.Invoke(q) ?? $"No saved {q} scenes yet.";
            ensureWall();
            var ids = favs.OrderBy(_ => Random.Shared.Next()).Select(f => f.Id).ToList();
            deck.SetScenery(q.Length > 0 ? q : favs[0].Label ?? "favorite", ids, Now);
            return "Here's one of your favorites.";
        }

        // Likes and dislikes apply to whatever's showing: the scenery video, or the ambient style.
        var onScenery = deck.Scene == WallScene.Scenery && deck.Scenery?.Current is not null;
        var onAmbient = deck.Scene == WallScene.Ambient;
        if (memory is null || !(onScenery || onAmbient)) return null;
        if (Like.IsMatch(t))
        {
            if (onScenery) { memory.SetWallTaste("scene", deck.Scenery!.Current!, 1, deck.Scenery.Query); return "Saved to your favorite scenes."; }
            memory.SetWallTaste("ambient", deck.AmbientStyle, 1);
            deck.AmbientDisliked.Remove(deck.AmbientStyle);
            deck.AmbientLiked.Add(deck.AmbientStyle);
            return $"Noted — {AmbientStyles.Label(deck.AmbientStyle)} is a favorite; it'll come up more.";
        }
        if (Dislike.IsMatch(t))
        {
            if (onScenery)
            {
                memory.SetWallTaste("scene", deck.Scenery!.Current!, -1, deck.Scenery.Query);
                return deck.NextScenery() ? "Got it — won't show that one again. Here's another." : "Got it — won't show that one again. Ask for a different scene.";
            }
            var bad = deck.AmbientStyle;
            memory.SetWallTaste("ambient", bad, -1);
            deck.AmbientLiked.Remove(bad);
            deck.AmbientDisliked.Add(bad);
            return $"Got it — no more {AmbientStyles.Label(bad)}. Switched to {AmbientStyles.Label(deck.NextAmbient(Now))}.";
        }
        return null;
    }

    private string? Answer(string t)
    {
        var (ask, live) = (_ask, Now < _askUntil);
        _ask = Ask.None;
        if (!live) return null;
        if (ask == Ask.Service && openService is not null && StreamingServices.Parse(t) is { } svc) return openService(svc);
        // A scenery answer is a short description ("fall", "snowy cabin at night") — not a sentence or a command.
        if (ask == Ask.Scenery && findScenery is not null && t.Split(' ').Length <= 6 && !t.Contains("never") && t is not ("no" or "nope" or "cancel"))
            return findScenery(t);
        return null;
    }

    private static readonly Regex SceneryAsk = R(@"^(?<q>[a-z' -]+?) (scene|scenery|ambience|ambiance)( on the (wall|projector))?$");
    private static readonly Regex SceneryLead = R(@"^(put on|put up|show( me)?|play|pull up|throw up|give me|bring up|i want|let'?s (see|do)|switch to)( a| an| some| the)? ");
    private static readonly Regex SceneryMode = R(@"^((go to |switch to |start |enter |turn on )?(the )?(scenery|scenic|nature)( mode)?( on the (wall|projector))?)$");
    private static readonly Regex SceneryNext = R(@"^(next|different|another|change the|new|skip( the| this)?) (scene|one|video|view)( please)?$");
    private static readonly Regex SceneryStop = R(@"^(stop|end|close|turn off|kill)( the)? (scenery|scene|nature)( mode)?$");
    // "on all" = how speech-to-text hears "on the wall" often enough to matter.
    private static readonly Regex ThrowNamed = R(@"^(?<v>put|throw|send|move|cast|fling|toss|open|launch|pull up|start|bring up)( up)? (?<x>.+?) ((on|to|onto|up on|over to|on to) (the )?(wall|projector|big screen)|on (the )?all)$");

    /// <summary>Movie services + scenery: the "put something on the projector to watch" side of the wall.</summary>
    private string? Watch(string t)
    {
        if (findScenery is not null)
        {
            if (SceneryMode.IsMatch(t))
            {
                (_ask, _askUntil) = (Ask.Scenery, Now + AskFor);
                ensureWall();
                return "What kind of scene — fall forest, beach at sunset, snowy cabin, rainy city at night?";
            }
            if (deck.Scenery is not null && SceneryNext.IsMatch(t))
                return deck.NextScenery() ? "Here's another one." : "That's all I found — ask for a different scene.";
            if (SceneryStop.IsMatch(t)) return deck.StopScenery() ? "Scenery off." : null;
            var lead = SceneryLead.Match(t);
            var rest = lead.Success ? t[lead.Length..] : t;
            if (SceneryAsk.Match(rest) is { Success: true } s && s.Groups["q"].Value is var q && q.Length > 1
                && q is not ("next" or "different" or "another" or "new" or "this" or "that" or "the" or "same" or "last"))
                return findScenery(q);
        }

        if (ThrowNamed.Match(t) is { Success: true } m)
        {
            var x = m.Groups["x"].Value.Trim();
            if (x is "this" or "that" or "it" || x.StartsWith("this ") || x.StartsWith("that ") || x.StartsWith("it ")) return null;
            if (openService is not null && StreamingServices.Parse(x) is { } svc) return openService(svc);
            if (WallScenes.Parse(Regex.Replace(x, @"^(the|my) ", "")) is { } scene) return Pin(scene);
            // "open X" = a fresh window (never drag his main browser, every tab and all, onto the wall); "put X" = the one open.
            var fresh = m.Groups["v"].Value is "open" or "launch" or "start";
            return throwApp?.Invoke(x, fresh);   // null = not an app → the brain (probably content: show_on_wall)
        }
        return null;
    }

    private string? Steps(string t)
    {
        if (deck.Steps is null) return null;
        if (StepNext.IsMatch(t))
        {
            var was = deck.Steps;
            if (was.AtEnd) return $"That was the last step of {was.Title}. Say \"all done\" to put it away.";
            return deck.MoveSteps(s => s.Next())!.Spoken;
        }
        if (StepBack.IsMatch(t)) return deck.MoveSteps(s => s.Back())!.Spoken;
        if (StepRepeat.IsMatch(t)) return deck.Steps.Spoken;
        if (StepRestart.IsMatch(t)) return deck.MoveSteps(s => s.Goto(1))!.Spoken;
        if (StepGoto.Match(t) is { Success: true } g && WallTargets.Index(g.Groups["n"].Value) is { } n)
            return deck.MoveSteps(s => s.Goto(n))!.Spoken;
        if (StepDone.IsMatch(t)) { var title = deck.Steps.Title; deck.StopSteps(); return $"Put away {title}."; }
        return null;
    }

    private string? Open(string t)
    {
        if (openUrl is null || deck.Card is null || WallTargets.ParseOpen(t) is not { } n) return null;
        // Only items with a link are ours; "open 3" on a plain list goes to the brain, which sees the list.
        if (deck.Item(n) is not { Url: { } url } item) return null;
        openUrl(url);
        return $"Opening {item.Text}.";
    }

    private string? Scenes(string t)
    {
        if (ClearWall.IsMatch(t))
        {
            var had = deck.ClearCard() | deck.StopSteps();
            return had ? "Cleared the wall." : "The wall's already clear.";
        }
        if (SceneAuto.IsMatch(t)) { ensureWall(); deck.SetScene(null, Now); return $"The wall's on auto — it's showing {WallScenes.Label(deck.Scene)} right now."; }
        if (MovieTime.IsMatch(t)) return Pin(WallScene.Movie);

        var m = SceneSet.Match(t);
        if (!m.Success) m = SceneOnWall.Match(t);
        if (!m.Success) m = SceneShow.Match(t);
        return m.Success && WallScenes.Parse(m.Groups["s"].Value) is { } s ? Pin(s) : null;
    }

    private string Pin(WallScene s)
    {
        ensureWall();
        deck.SetScene(s, Now);
        if (s == WallScene.Movie && openService is not null)
        {
            (_ask, _askUntil) = (Ask.Service, Now + AskFor);
            return $"Movie mode. Which service — {StreamingServices.Menu}";
        }
        if (s == WallScene.Scenery && deck.Scenery is null && findScenery is not null)
        {
            (_ask, _askUntil) = (Ask.Scenery, Now + AskFor);
            return "What kind of scene — fall forest, beach at sunset, snowy cabin, rainy city at night?";
        }
        return s switch
        {
            WallScene.Movie => "Wall dimmed for the movie.",
            WallScene.Board => "Board's up — say \"add something to the board\" or \"move it to done\".",
            WallScene.Stream when memory?.GetPreferenceValue(TwitchPref) is null =>
                "Stream scene's up. Tell me \"my twitch channel is …\" and I'll put your chat on it.",
            _ => $"Wall's on {WallScenes.Label(s)}.",
        };
    }

    private string? Focus(string t)
    {
        var m = FocusStart.Match(t);
        if (!m.Success) m = FocusOn.Match(t);
        if (m.Success)
        {
            var length = DefaultFocus;
            if (m.Groups["m"].Success && int.TryParse(m.Groups["m"].Value, out var n) && n > 0)
                length = m.Groups["u"].Value.StartsWith("h", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromHours(Math.Min(n, 8)) : TimeSpan.FromMinutes(Math.Min(n, 480));
            var task = m.Groups["t"].Success ? m.Groups["t"].Value.Trim() : "the task at hand";
            ensureWall();
            deck.StartFocus(task, length, Now);
            return $"Focus block on — {(int)length.TotalMinutes} minutes on {task}. I'll flag it if you drift.";
        }
        if (FocusStop.IsMatch(t)) return deck.StopFocus(Now) ?? "There's no focus block running.";
        if (FocusLeft.IsMatch(t) && deck.Focus is { } f)
        {
            var left = f.Remaining(Now);
            return $"{(int)Math.Ceiling(left.TotalMinutes)} minutes left on {f.Task}.";
        }
        return null;
    }

    private string? Windows(string t)
    {
        if (throwWindow is null) return null;
        if (Throw.IsMatch(t)) return throwWindow(true);
        if (Return.IsMatch(t)) return throwWindow(false);
        return null;
    }

    private string? Board(string t)
    {
        if (memory is null) return null;
        if (BoardAdd.Match(t) is { Success: true } a)
        {
            var col = a.Groups["c"].Success ? MemoryStore.BoardColumn(a.Groups["c"].Value) ?? "todo" : "todo";
            memory.BoardAdd(a.Groups["t"].Value, col);
            deck.Touch();
            return $"Added \"{a.Groups["t"].Value.Trim()}\" to the board.";
        }
        var m = BoardMove.Match(t);
        if (!m.Success) m = BoardMark.Match(t);
        if (m.Success)
        {
            // A miss falls through: "move this to done" might be someone else's phrase entirely.
            if (memory.BoardMove(m.Groups["t"].Value, m.Groups["c"].Value) is not { } card) return null;
            deck.Touch();
            return card.Column == "done" ? $"\"{card.Text}\" — done." : $"Moved \"{card.Text}\" to {ColumnName(card.Column)}.";
        }
        if (BoardSweep.IsMatch(t))
        {
            var n = memory.BoardClearDone();
            deck.Touch();
            return n == 0 ? "Nothing in done to clear." : $"Cleared {n} done card{(n == 1 ? "" : "s")} off the board.";
        }
        return null;
    }

    public static string ColumnName(string col) => col switch { "todo" => "to do", "doing" => "doing", _ => "done" };

    private string? Prefs(string t, string raw)
    {
        // Keys go straight into the encrypted store and are never echoed back.
        if (AppInsights.Match(raw) is { Success: true } k)
        {
            Secrets.SecretStore.Set(BusinessPulse.AppInsightsIdKey, k.Groups["id"].Value);
            Secrets.SecretStore.Set(BusinessPulse.AppInsightsKeyKey, k.Groups["key"].Value);
            deck.Touch();
            return "Saved your App Insights key — the Command Center will show live telemetry.";
        }
        if (Twitch.Match(t) is not { Success: true } m || memory is null) return null;
        var c = m.Groups["c"].Value.ToLowerInvariant();
        memory.SetPreference(TwitchPref, c);
        twitchChannel?.Invoke(c);
        return $"Got it — the Stream scene will show #{c}'s chat.";
    }
}
