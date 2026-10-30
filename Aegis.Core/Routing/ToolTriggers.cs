using System.Text.RegularExpressions;

namespace Aegis.Core.Routing;

/// <summary>
/// Hand-written trigger phrases per tool — the deterministic half of the local tool picker. A hit GUARANTEES the tool
/// reaches the model this turn; Sept 2026's embedding-only router failed exactly when similarity missed (the right
/// tool never made the cut, so the model faked it). Phrases are matched as whole words on the lowercased utterance.
/// A tool with no entry is still reachable through the embedding half. Keep entries specific: a trigger that fires
/// on everything just re-creates the 100-tool problem.
/// </summary>
public static class ToolTriggers
{
    private static readonly Dictionary<string, string> Raw = new(StringComparer.Ordinal)
    {
        ["launch_app"] = @"open|launch|start|fire up|pull up|bring up|run|play (?!(a |the )?(song|music))",
        ["close_app"] = @"close|quit|exit|shut|kill|force quit",
        ["restart_app"] = @"restart|relaunch|reopen",
        ["open_url"] = @"website|web ?page|(open|pull up|show me) the .*(page|site)|url|\.com|\.net|\.org|github|youtube|twitch|partner center|dashboard|go to|analytics",
        // Questions about the outside world. NOT bare "when is"/"what time is" — "when is my dentist" is his schedule
        // and "what time is it" the clock. "when is THE X" is offered: the router already answered it if X is on
        // his calendar, so what reaches the model is usually public ("when is the super bowl", live 2026-10-30).
        ["web_search"] = @"when (is|are|does|do) (the|a|an) |search|look (it |that |this )?up|(page|site|website) for|google|find out|find (the |some )?(info|information|answer)|on the (web|internet)|online|do you know (what|when|where|who|how|if|whether)|what time does|what time do (they|the)|who won|news (about|on|for)|latest news|hours for|open (today|tonight|now|until)|price of|how much (does|do) .+ cost",
        ["set_volume"] = @"volume|louder|quieter|mute|unmute|turn it (up|down)",
        ["media_control"] = @"pause|resume|skip|next song|previous song|go back a song|play the music|stop the music|song",
        ["play_song"] = @"play .+|music|song|playlist|album|apple music|spotify",
        ["snap_window"] = @"snap|maximi[sz]e|minimi[sz]e|left half|right half",
        ["move_window"] = @"(move|put|send) .+ (monitor|screen|display)|other monitor",
        ["power_action"] = @"shut ?down|restart the (pc|computer)|reboot|sleep|hibernate|lock (the )?(pc|computer|screen)|cancel the shutdown",
        ["goodnight_sleep"] = @"goodnight|good night|going to bed",
        ["get_system_stats"] = @"cpu|gpu|ram|temp(erature)?|how'?s my (pc|computer)|system stats|memory usage",
        ["disk_usage"] = @"disk|drive|storage|space|eating",
        ["self_report"] = @"how are you running|diagnostics|your (health|latency|spend)|how are you doing",
        ["check_updates"] = @"updates?",
        ["apply_update"] = @"update \w+|upgrade",
        ["install_app"] = @"install|download (the )?app",
        ["uninstall_app"] = @"uninstall|remove the app",
        ["read_file"] = @"read .+\.(txt|md|json|cs|log)|read the file|[a-z]:\\",
        ["list_directory"] = @"folder|directory|what'?s in my",
        ["write_file"] = @"\.txt|text file|create a file|save .+ to a file",
        ["delete_file"] = @"delete|erase",
        ["edit_file"] = @"edit|change .+ (file|code|setting)|add a line|replace",
        ["find_file"] = @"find|where is|locate|open (my|the) .*(file|doc|document|photo|picture|pdf|folder)",
        ["locate_file"] = @"find|where is|locate|file|doc|document|pdf|png|jpg",
        ["read_document"] = @"\b(doc|docx|word doc|spreadsheet|xlsx|pdf|lease|document) (say|says)|what does .+ say|read the",
        ["write_document"] = @"write|draft|paper|essay|letter|report|email|spreadsheet|cover letter|checklist|poem",
        ["import_schedule_image"] = @"import|screenshot of my (work )?schedule|schedule (from|in) (the|a) (screenshot|image|picture|photo)",
        ["set_reminder"] = @"remind",
        ["list_reminders"] = @"reminders",
        ["cancel_reminder"] = @"cancel .*reminder|delete .*reminder",
        ["set_timer"] = @"timer|alarm|wake me",
        ["timer_status"] = @"timer|time (is )?left",
        ["cancel_timer"] = @"cancel .*(timer|alarm)|stop .*(timer|alarm)",
        ["manage_schedule"] = @"schedule|calendar|appointment|meeting|event|shift|work|off work|tomorrow|today|tonight|monday|tuesday|wednesday|thursday|friday|saturday|sunday|weekend|week|birthday|practice|performance|dentist|doctor|gym|bills?|move .+ to|push .+ back|cancel .+ (on|tomorrow|today)|what'?s next",
        ["daily_briefing"] = @"brief me|briefing|how'?s my day|good morning|rundown",
        ["get_weather"] = @"weather|rain|snow|forecast|temperature outside|cold|hot|jacket|umbrella|sunny|storm",
        ["get_location"] = @"where am i|my location|what town|what city",
        ["manage_list"] = @"list|grocery|groceries|to-?do|out of|need (some )?\w+|add .+ to my",
        ["manage_notes"] = @"note|idea|decided|decision|jot",
        ["manage_contacts"] = @"contact|phone number|number for|'s number|email address",
        ["notify_phone"] = @"phone|notif|push|text me|text my",
        ["announce"] = @"announce|tell the house|let everyone know|intercom|say out loud",
        ["control_tv"] = @"\btv\b|television|roku|netflix on|youtube on|hulu on",
        ["remember_preference"] = @"remember|i prefer|i like|i hate|my favorite|always|never|my .+ is",
        ["remember_alias"] = @"when i say|by .+ i mean|call .+ (as|is)",
        ["recall"] = @"what'?s my|what do you know|do you remember|what did i tell you",
        ["recall_conversation"] = @"talk(ed)? about|we discussed|earlier conversation|you said",
        ["recent_actions"] = @"what did you (just )?do|what did i (just )?close|last thing you did",
        ["forget"] = @"forget",
        ["undo_last"] = @"undo|take that back|revert",
        ["record_correction"] = @"no,|that'?s wrong|i meant|not that|wrong|i said",
        ["remember_skill"] = @"remember how|how to do this|save how|the steps are",
        ["recall_skill"] = @"how do i|how to|how can i|steps (to|for)",
        ["save_routine"] = @"routine",
        ["save_startup_routine"] = @"startup routine|when i start|at startup",
        ["dismiss_startup_routine"] = @"startup routine|don'?t make",
        ["manage_modes"] = @"mode|done gaming|done working|done studying",
        ["enter_game_mode"] = @"game mode|gaming mode",
        ["enter_stream_mode"] = @"stream mode|streaming mode|let.?s stream|go live|going live|start streaming|time to stream",
        ["focus_session"] = @"focus|pomodoro",
        ["focuslens_report"] = @"focus(ed)?|screen time|how long was i|productivity|hours",
        ["query_history"] = @"earlier|yesterday|last week|how long was i|what was i doing|history",
        ["board"] = @"board|card|kanban|task board",
        ["summon_panel"] = @"panel|card",
        ["clear_panels"] = @"panels|clear .*cards",
        ["show_hologram"] = @"hologram|holo|3d model",
        ["dismiss_hologram"] = @"hologram|holo",
        ["open_stage"] = @"barehands|bare hands|stage|glass board",
        ["show_on_wall"] = @"on the wall|wall|projector",
        ["wall_scene"] = @"wall .*scene|scene",
        ["wall_scenery"] = @"scenery|wall background|ambient",
        ["wall_steps"] = @"steps .*wall|recipe|how to make",
        ["wall_window"] = @"throw|fling|onto the wall|back from the wall",
        ["look_at_screen"] = @"screen|see|looking at|error|monitor|what does it say|read this|summari[sz]e",
        ["act_on_screen"] = @"click|type|scroll|press|close this|tap|select",
        ["start_screen_task"] = @"go through|fill out|for me|navigate|in the (open )?browser|step by step",
        ["take_screenshot"] = @"screenshot|screen shot|capture (the|my) screen",
        ["browser_list_tabs"] = @"tabs?",
        ["browser_switch_tab"] = @"switch to .+ tab|go to the .+ tab",
        ["browser_close_tabs"] = @"close .*tabs?",
        ["code"] = @"code|build|test|repo|aegis|clean aim|focuslens|stream command|search the|overview",
        ["dev_command"] = @"git|commit|build|test|status",
        ["capture_clipboard"] = @"clipboard",
        ["list_captures"] = @"captures|clipboard",
        ["backup_data"] = @"back ?up|export",
        ["track_habit"] = @"water|meds|medicine|work(ed)? out|exercise|sleep|streak|habit",
        ["track_finances"] = @"bill|spend|spent|expense|\$|dollars|budget|money",
        ["plan_trip"] = @"trip|vacation|pack|packing|travel",
        ["anna_home"] = @"anna",
        ["anna_update"] = @"anna",
        ["store_report"] = @"downloads|installs|ratings|reviews|store|sales|acquisitions",
        ["run_in_background"] = @"research|let me know when|in the background|keep working|when you'?re done",
        ["check_tasks"] = @"research going|background|task status|how is that",
        ["control_setting"] = @"setting|turn (on|off)|do not disturb|dnd|wake word|voice|theme|proactive|alerts?|notifications|mic|headset|start with windows|read .* out loud|speak replies",
        ["confirmation_selftest"] = @"confirmation system|test the confirm",
        ["capability_gap"] = @"can'?t you do|can you not|what can'?t|feature request|automatically|every time",
    };

    private static readonly Dictionary<string, Regex> Compiled = Raw.ToDictionary(
        kv => kv.Key, kv => new Regex(@"\b(" + kv.Value + @")", RegexOptions.IgnoreCase | RegexOptions.Compiled));

    /// <summary>Tools whose trigger phrases occur in the utterance, with the hit count (more hits = stronger).</summary>
    public static IReadOnlyDictionary<string, int> Hits(string utterance)
    {
        var text = " " + utterance.ToLowerInvariant() + " ";
        var hits = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (tool, rx) in Compiled)
        {
            var n = rx.Matches(text).Count;
            if (n > 0) hits[tool] = n;
        }
        return hits;
    }

    public static bool Has(string tool) => Raw.ContainsKey(tool);
}
