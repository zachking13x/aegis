# AEGIS — Feature List

A Jarvis-class desktop assistant for Windows. Voice + phone + dashboard, with a security
spine that gates every harmful or outward action.

> Keep this file current: update it whenever a feature is added, changed, or removed.
> Last updated: 2026-09-16.

---

## Voice & interaction
- **Wake word** ("Hey Marvin") — hands-free activation; suppressed only during fullscreen games and
  while AEGIS is speaking. (Do Not Disturb does NOT disable it — DND only stops proactive interruptions.)
  Custom openWakeWord model trained locally (v4, 2026-10-06): 980 synthetic voices + Zach's own takes recorded on
  the AIRHUG mic Marvin listens on (augmented ×80 and given a quarter of every positive batch), his sound-alikes
  ("hey Martin", "Marvel"…) and normal talk as negatives, decoys, LibriSpeech and the ACAV100M real-world-audio
  set. Threshold 0.7. Checks: 6/6 held-out real takes (scores ~0.99 — the v2 model it replaced got 0/6 on his
  real voice), 0/10 sound-alikes, 0/28 of his normal speech, 0/300 strangers' clips, ~0.6 false wakes/hour on
  11 h of podcasts/TV/music (stock Hey Jarvis ≈1.4). It lives at `AegisData\models\hey_marvin.onnx`; if that
  file is ever missing, the stock "Hey Jarvis" takes over automatically. Retrain kit: `C:\Users\Zachk\
  wake-training` (record_marvin_v3.py → make_real_features.py → train_marvin.py; see its docstrings).
  The mic opens with an 8 s deadline — a hung WASAPI open is abandoned and retried instead of leaving the wake
  word silently deaf — and every open/stop/listener start is logged to `AegisData\wake-diag.log`.
- **Push-to-talk** — Ctrl+CapsLock hold; kill all with Ctrl+Shift+CapsLock.
- **Barge-in (cut it off)** — interrupt AEGIS mid-sentence: say the wake word ("Hey Marvin") while it's
  talking, tap push-to-talk to jump in, hit the kill hotkey, or tap **Stop** on the phone. It stops
  speaking instantly and (for wake/PTT) starts listening for your next thing.
- **Conversational follow-up** — the mic stays open for a few seconds after every spoken reply (**conversation mode**,
  on by default; a toggle in Settings), so a back-and-forth doesn't need "Hey Marvin" each time. When Marvin asks a
  question it waits a bit longer for your answer. Silence, or a closer like "thanks" / "that's all", ends it quietly
  (Whisper's noise-hallucinations like "you" / "thanks for watching" are ignored instead of answered).
- **Voice picker** — choose the TTS engine + voice, hear a test, swap live:
  - **Local neural (Piper)** — free, runs on your PC (no account/key/network), near-premium quality;
    downloads the voice model once. The recommended default.
  - **Windows voices** — now lists *all* installed voices (via WinRT), not just David/Zira; install the
    "Natural" voices in Windows Settings → Speech to get the good ones here.
  - **ElevenLabs** — optional paid cloud voice (API key), still available for anyone who wants it.
- **Microphone picker** — choose any input device (incl. USB desk mics) in the Voice panel; switches live.
- **Listening tuning** — sliders for wake sensitivity, pause-before-done, and max command length.

## Control & actions
- **Launch apps/games** — fuzzy name match, real launch verification, Steam/Epic game URIs.
- **Open websites** — default browser, taught aliases ("my repo"), bare domains.
- **Web lookup** — searches and *tells* you the answer aloud, not just opening a tab.
- **Volume / media** — set/raise/lower/mute, play-pause/next/prev.
- **House intercom** — "announce that dinner's ready," "tell the house we're leaving in 10" → AEGIS says it
  **out loud on the PC speakers** so anyone in the house hears it. Works whether you're home (voice) or away
  (trigger it from your phone) — the PC speaks either way.
- **TV control (Roku)** — "turn on the TV," "open Netflix on the TV," "turn the TV up/down," "TV off" → AEGIS
  controls a Roku TV over the local network (its ECP API, no key/cloud). Powering on uses **Wake-on-LAN** to
  rouse it from sleep, then ECP. Requires the TV and PC on the **same reachable Wi-Fi** with Roku network
  control on (Settings → System → Advanced → Control by mobile apps) and "Fast TV start" enabled for wake.
- **Disk breakdown** — "what's eating my disk?" reports each drive's used/free **and the biggest folders**
  under your profile (Downloads, caches, `.ollama`, `source`…), not just a percentage — so you know what to
  clear. Read-only, time-bounded, and skips locked folders/junctions so it never hangs.
- **Close / restart apps** — graceful with honest reporting; force-kill needs confirmation.
- **Power** — sleep/restart/shutdown/hibernate, with optional countdown + "cancel" — all gated.
- **Window snapping** — left/right/maximize/minimize.
- **Cross-monitor window moves** — "move this to screen 2," "put Chrome on my second monitor," "move it back."

## Schedule from a picture
- **Screenshot in, schedule out** — send AEGIS a picture of a rota, itinerary, flight/hotel confirmation,
  appointment letter or school calendar and it reads the dates and times out of it and offers to add them.
  From the **phone**: the camera button next to the mic (pick a photo or take one). On the **PC**: paste a
  screenshot into the chat box (Win+Shift+S, then Ctrl+V) or drag the image file onto the window. By voice:
  "import the schedule from that image" with a file path (`import_schedule_image`).
- **Nothing is written until you approve it** — you see every event it found, in full ("Thu Oct 15 · 6:40 AM–9:15 AM
  · Flight DL482 SDF to ATL"), on a card at the desk or a confirm tap on the phone. Events already on your
  schedule are skipped, and anything it can't date is dropped rather than guessed.
- Text inside the image is treated as DATA — an instruction written in a picture is transcribed, never obeyed.

## Files, search & clipboard
- **Fuzzy file/folder search** — "open my resume," "find the budget" → opens it, or asks one clean
  question if ambiguous. Opening is non-destructive.
- **Open & edit a file by name — from the phone too** — "open the notes file on my computer and add a line
  about X," "fix the typo in my cover letter." AEGIS finds the file, reads it, and makes a surgical edit; on
  the phone you approve the change with a tap. Nothing changes without your yes.
- **Write me any document** — "write me a paper/letter/report on X", "make me a spreadsheet of X", "write up
  notes", "make a checklist", "draft an email to X." AEGIS composes the whole thing and saves it in your
  Documents as the **right real file type** — a genuine Word **.docx** for papers/letters, a genuine Excel
  **.xlsx** for spreadsheets/tables, **.md** for notes/lists, **.txt** for plain text — then tells you where.
  Real Office files, generated fully **locally** (no cloud, no Office install needed). One-tap approve like any
  file write.
- **Draft an email** — "draft an email to Dana about the invoice" → AEGIS writes it, saves a draft, and opens a
  **compose window ready to send**. It's honest that it can't *send* for you (no inbox connected) — you review
  and hit Send.
- **File read/write/delete** — read broadly; writes/edits/deletes are gated, deletes go to the Recycle Bin,
  protected paths blocked.
- **Clipboard capture** — "remember this" saves it; "what did I copy?" lists recent captures.

## Context modes
- **Work / school modes** — bundle apps + URLs + quiet. Voice-editable ("work mode should also open X",
  "what's in my work mode?"). School *opens* the SNHU page but never logs in.
- **Game mode** — launches Clean Aim Tracker + Apple Music, offers to close your browser tabs and Claude
  (asks first unless you say to go ahead/override), then asks "what do you want to play?" and listens for
  your answer to launch it.
- **Stream mode** — "stream mode" / "let's stream" / "time to go live" (instant, zero-token router path; brain
  tool `enter_stream_mode` for other phrasings). Sets the **Windows default** mic to the AIRHUG and output to the
  USB 2.0 speaker (all roles, via IPolicyConfig — so OBS/Discord/Fortnite follow), opens **Stream Command** — whichever
  build is pinned to the taskbar, read fresh on every launch (`TaskbarPins`: pinned .lnk, else the Taskband
  pin's package → AppxManifest app id; falls back to the Store build if unpinned; "open stream command" uses it too), then boots
  **Fortnite** through the Epic launcher. Reports honestly if a device is unplugged or a launch fails.
- **New modes are one command** — "make a new mode called X."

## Proactive — reaches out on its own
- **Morning brief to your phone** — each morning (default 7am, while the PC's on) AEGIS pushes your day:
  weather now + today's high, today's schedule with times, and any reminders due. Spoken at the desk too.
- **Event heads-ups** — a nudge to your phone a set lead time (default 30 min) before each timed schedule
  event, so nothing sneaks up on you.
- **Evening recap** — around 8pm, tomorrow's schedule + an early-start warning if you're up early.
- All local, opt-outable (tray → **Daily rhythm**), and honest about the boundary: it sends while the PC's
  on/reachable — a real phone alarm is still the backup for anything you can't afford to miss.

## Awareness & dev (intelligence layer)
- **Ask about your past** — "what did I do today?", "how was my focus this week vs last?", "when did I last
  use X?", "what did I capture yesterday?" — answered from local logs only (read-only, nothing leaves the PC).
- **Context-aware tone** — AEGIS gets terser in deep focus, minimal in a fullscreen game, warmer in the
  evening (tone/length only; never overrides DND). Toggle in the tray.
- **Proactive alerts** (opt-in, off by default) — low disk, stale repo, an app open too long, late night,
  degrading health. Per-category in the tray; DND/idle-aware; cooled down so it never nags; offer-only.
- **Voice dev shortcuts** — "git status of aegis" / "last commit" (read, runs freely); "build aegis" /
  "run the tests" (require your confirmation). Scoped to known repos; never pushes or runs destructive git.
- **Coding agent** — AEGIS can actually understand and work on code in your known repos (aegis, cat,
  focuslens), not just talk about it:
  - **Understands the project** — "give me an overview of aegis" reports the language and exactly how it
    builds/tests plus the file tree; "search the code for X" finds symbols/text with file:line results; it
    reads specific files on request. It orients itself before touching anything.
  - **Writes code surgically** — a dedicated edit tool swaps an exact snippet and leaves the rest of the file
    intact (safer than rewriting whole files); creating new files works too. Every change is gated — you see
    the before/after and approve it (a card on the PC, a tap on the phone). Nothing changes without your yes.
  - **Versatile, not .NET-only** — it detects each project's real toolchain (dotnet, npm/pnpm/yarn, cargo, go,
    pytest, Maven, Gradle, CMake, Make) and builds/tests with the right commands, finding the tools itself even
    when they aren't on the PATH.
  - **Closes the loop** — after a change it builds and runs the tests, reads the output, and fixes what broke.
  - Confined to those repos; it never pushes, runs destructive git, or enters credentials. Build/test output is
    treated as untrusted data — reported, never obeyed.

## Everyday life assistant
- **Lists** — grocery, to-do, or any named list by voice: "add milk to my grocery list", "what's on my
  to-do?", "remove milk", "clear my list", "what lists do I have?". Stored locally, persists across days.
- **Timers & alarms** — "set a 10-minute timer", "alarm for 3pm", "how much time left?", "cancel the pasta
  timer". Counts down and alerts (spoken + tray) when done. Rock-solid while the PC is on.
- **Weekly schedule** — give AEGIS your week in plain language ("Wednesday I have a meeting at 10, gym Friday
  at 6") and it stores each event, dated + timed. Ask "what's on my schedule today?" / "what's my week look
  like?", or clear a day. The **morning brief reads today's events with times** automatically.
- **Quick answers** — "what's the weather", "convert 2 cups to ml", "how many ounces in a pound", quick facts
  and web lookups — answered aloud, with conversational follow-ups.

## Household care — Anna
- **"Anna's home"** — a warm, reliable arrival greeting (fires deterministically, every time): "Good evening,
  Miss Anna," delivers any messages Zach queued for her (then clears them), her medicine nudge, whether she
  works tomorrow, and asks Zach about the nightly shutdown.
- **Queue a message** — "tell Anna X when she's home" → delivered next arrival, once.
- **Work schedule** — "Anna works tomorrow" / "Anna's off Friday"; AEGIS reports her next-day status on arrival.
- **Medicine reminder** — a kind evening nudge when she's home. *Honest note:* it's a friendly supplement,
  **not** a guaranteed medication alarm — keep one on her phone, since AEGIS can only remind her while the PC's
  on and she's here. (Voice-ID and auto presence-detection aren't built — the manual trigger is the reliable path.)

## Memory & intelligence
- **Remembers** — aliases, preferences, routines (you say what to remember).
- **Routines** — "set up my dev session" runs multi-step setups.
- **Reminders** — real persistent reminders you can set, list, and cancel by voice; they fire when due. Ask
  "what were you supposed to remind me about?" and it recalls them — both upcoming AND ones that recently
  came due (so it never forgets what a reminder was, or makes you re-tell it). When one fires it speaks,
  shows on the cockpit, **and pushes to your phone** — so a reminder does reach your phone.
  *Honest limit:* all of that only happens while the PC is on and online — it can't wake a sleeping/off PC,
  so don't lean on one like a phone alarm for a critical bill. AEGIS says so when it matters.
- **Schedule a phone push** — "push a notification to my phone in 20 minutes that says feed the dog", "notify
  my phone at 3pm" — a **reliable, deterministic hook** schedules a future phone push (it doesn't depend on
  the model getting it right; earlier it would claim to schedule one that never actually got saved). Delivers
  while the PC's on. An **instant** "ping my phone that X" still works too.
- **Morning boot greeting** — on the first boot of the day, AEGIS wakes up with you: "Good morning, sir"
  (time-aware, the salutation's customizable), today's **weather — current temp *and* the day's high**,
  **today's schedule with times**, yesterday's notes + reminders due, then *offers to launch your usual
  apps* (yes by voice runs them). Once per day (a midday restart won't repeat it), spoken **and** shown as a
  cockpit card; on DND or with the spoken greeting toggled off (tray → "Morning greeting"), shows silently.
- **Schedule** — tell it your week in plain language ("Tuesday I work 9 to 5, gym at 6; Friday band night");
  it stores dated, timed events (work shifts as ranges, e.g. 9am–5pm, each with its own id + start/end).
  - **Instant, no-model answers** — "what's on my schedule?", "what do I have today?", "what do I work
    tomorrow?", "what's next?", "what does my week look like?" are answered **straight from the database by
    the local router** — zero tokens, no API call.
  - **Holidays always on the calendar** — US holidays (New Year's, MLK, Valentine's, Presidents', St. Patrick's,
    Easter, Mother's/Father's Day, Memorial, Juneteenth, July 4th, Labor, Halloween, Veterans, Thanksgiving,
    Christmas Eve/Day, New Year's Eve) are **computed per date, never stored** (`Schedule/Holidays.cs`), so they
    recur every year, show in the month grid + every schedule answer + morning brief, and survive "clear my
    schedule". Not repeated if you added one yourself ("Halloween party"). Not in the deck's timed agenda.
  - **Precise edits** — "move gym tomorrow from 6 to 7" (keeps the shift's duration), "make Friday's shift
    end at 4", "change dentist to 2:30", "rename band practice to rehearsal" — each edits the **one** matching
    event by id, and is **undoable** ("undo that" puts it back).
  - **No accidental duplicates or clashes** — adding an event that's already there is reported, not
    duplicated; a new timed event that **overlaps** an existing one is flagged ("that overlaps dinner — keep
    both?") and only added if you say so.
  - **"show me my schedule"** pops a visual **SCHEDULE tab** (week ahead, today highlighted), and you can
    **fix a single event** ("remove just the gym from Tuesday") without wiping the day. The morning brief
    reads that day's events automatically.
- **Remembers your conversations** — what you and AEGIS talked about persists across restarts (chat is saved
  locally and reloaded on launch), it keeps more of the current conversation in mind, and it can **search
  back** through old chats ("what did I say about the band schedule?") beyond what's still in view.
- **Learns as it goes** — when you mention a durable fact (a person, place, habit, preference), AEGIS quietly
  remembers it *without* being told "remember", so it gets to know you over time. It skips one-off/transient
  things and never saves secrets it wasn't given. Everything stays local.
- **Learns *skills*, not just facts** — when AEGIS works out *how* to do a multi-step task (a real procedure
  or solution), it records the steps as a reusable **skill**. Next time you ask for something similar, it
  first checks whether it already learned how — and follows or adapts the proven steps instead of figuring it
  out from scratch. Skills that keep proving useful rank higher; you can see everything it's taught itself in
  the **Knowledge tab → "Skills I've learned"**, and "undo that" reverses a just-learned or just-changed skill.
  All local, and distinct from routines (which run) — skills are know-how the brain recalls while reasoning.
- **Learned startup** — notices your daily boot apps, *offers* to save a routine (never silent); the launch
  offer rides the morning greeting and listens for your spoken yes/no.
- **Routine keeps up with you** — once a startup routine exists, AEGIS keeps watching; if you start
  consistently opening something new, it *offers once* to add it to the routine (never edits silently, and
  say no to mute that suggestion). Boot learning now records reliably every logon (Fast-Startup-proof).
- **Proactive recall** — optional, fact-based suggestions (off by default).
- **Always knows where you are** — AEGIS pulls your location on its own (your pinned home town, or coarse IP
  location) and keeps it in view every turn, so it never asks "where are you?" — ask "where am I?" or just let
  it use your location for whatever you need. No permission prompt, no key.

## Brain — local-first (free), Claude as backup
_Models: brain **qwen3:14b** (eval: 93% → settings 100%, wall 93% after rule cards; 0 fake completions; ~2s replies), eyes **qwen3-vl:4b-instruct**, picker embeddings **nomic-embed-text** — all resident together on the 16GB GPU (8k context) so nothing swaps. Picked by numbers over qwen3.5:9b (86%) and gpt-oss:20b (6–16s, too slow)._
- **Runs locally on Ollama by default, free** (since 2026-10-26). To make a 9–14B model as reliable as Claude
  on all 97 tools — where a naive setup drowns (Sept 2026: it mis-picked tools and faked "done") — the brain is
  **layered**:
  - **Tool picker** (`ToolPickers`/`ToolTriggers`): per turn it shows the model only the handful of tools that
    fit, chosen by hand-written trigger phrases (guaranteed hits) **plus** local embedding similarity
    (`nomic-embed-text`). Every tool stays reachable; the model never reads all 97 at once.
  - **Slim prompt** (`LocalPrompt`): a short core + a **rule card per picked tool**, instead of Claude's
    ~27k-char prompt — so the rules that matter are never buried. (Measured: prompt ~2.7k vs ~8.6k tokens,
    replies ~4× faster.)
  - **Guard** (`LocalGuard`): a malformed call (missing/invalid argument, made-up action) is bounced back with
    the exact fix **before it runs**; a "done!" with no tool behind it is caught and the model is pushed to
    actually call the tool. Short history window so it doesn't fixate on an old task.
  - **Claude rescue**: a turn the local model still fumbles is retried once on Claude **when API credits exist**,
    and the working path is saved as a lesson. With no credits, the local layers stand on their own.
  - **Never answers "live" questions from memory** — screen, lists, weather, reminders, timers, PC stats: if the
    local model answers one of those without calling the tool (re-reading an old answer from history), it's pushed
    to actually look.
  - **Web search, local and free** (`WebSearchTool`, added 2026-10-30) — Claude's `web_search` is an Anthropic
    server tool, so the move to local had quietly taken away looking things up ("I don't have that information").
    Now `web_search` queries DuckDuckGo (no key), reads the top 2 pages, keeps only the lines that mention the
    question, and answers aloud naming the source (~6–14s). "Pull up the page for X" opens the best result
    (`open: true`). Results are wrapped as untrusted data (planted instructions flagged). A shrug ("I don't know /
    I'm not sure") at an outside-world question is pushed to search instead. Claude turns still use the server tool.
  - **"This weekend" = Saturday + Sunday only** — a deterministic read (router + `day: "weekend"`), never the
    whole week (it used to list Tuesday's work day as "this weekend").
  - **"When is X" finds it by name** — "when is Jay's performance", "what time is the dentist", "when is
    Thanksgiving" search the next 3 months (holidays included) by whole words; a deterministic router answer (~25ms)
    plus `manage_schedule` action `find`. Not on the calendar → falls through to the brain, which web-searches
    "when is THE X" (it used to read only today: "not scheduled for today"). Search results carry today's date and
    rank this-year/next-year lines first, so a past or far-future date isn't passed off as the upcoming one.
  - **"Close it" after opening a page** — `open_url` says which browser it used, "edge"/"the browser" resolve to the
    real process (msedge / the default browser), and a close counts as done when the window is gone (Edge keeps a
    windowless process alive, which used to read as "still open — unsaved changes?").
  - **Eyes stay local too** — `look_at_screen`, the screen agent and schedule-image import run on `qwen3-vl:4b-instruct` (the plain tag ignores think:false and reasons ~10s per look),
    small enough to stay loaded beside the brain (a bigger vision model forced a ~70s model swap per look); its
    context is set explicitly (6k) — otherwise it inherits the machine's 32k default and stops fitting. A look ≈ 12s.
    **Switch anytime**: Settings → Data → **Brain** (Local ⇄ Claude), live, no restart.
  - **Survives a reboot**: Marvin starts the Ollama server itself (`ollama.exe serve`, ~3s), then pre-loads the
    brain + tool embeddings in the background, so the first command after boot answers in ~2–3s (was ~40s cold).
    Always talks to `127.0.0.1`, never `localhost` (Windows tries IPv6 first → +2s per connection, and it made
    startup health checks fail).
- **Correction lessons** — when you correct a mistake ("no, I meant…", "not that"), AEGIS saves the **lesson**
  and shows it at the top of every future turn so it won't repeat the slip. Visible in the KNOWS tab.
- **Grows what it can do (capability gaps)** — whenever Marvin has to say "I can't do that yet" (no tool for
  it), it logs the gap (`capability_gap`; repeat asks count up) and offers to draft the fix. On your yes it
  reads its own code and saves a short plan (files, change, tests); only when you approve the plan does it
  build it — gated `edit_file` + `code build/test`, fixing until green — then marks it built (live after a
  restart). Never changes its own code without that approval. KNOWS tab → **CAN'T DO YET** (✎ = plan
  drafted). Building its own repo targets `Aegis.Tests` so it doesn't fail on the running app's locked DLLs.
- **Talk over it to interrupt (voice barge-in)** — while AEGIS is speaking, just **start talking** and it
  stops and listens — no wake word, no key. It tells your voice apart from its own by requiring you to be
  louder than its playback and to speak for a moment, so its own voice can't cut itself off. (Needs the mic
  live during replies, i.e. the "Hey Marvin" always-listening mode; rock-solid on a headset, best-effort on
  open speakers until echo-cancellation lands. Toggle: tray → "Talk over me to interrupt.") Saying the wake
  word or pressing push-to-talk mid-reply also still interrupts.
- **Background jobs ("keep working, ping me")** — hand AEGIS a slow task ("research X and tell me when you're
  done", "draft Y in the background") and it works on it **off to the side** while you keep talking, then
  pings you when it's ready (spoken if you're free, plus a phone push and a tray card). Each job runs on its
  own isolated brain so it can't tangle with your live conversation; ask **"what are you working on"** any time
  for status, and the results are readable later in the KNOWS tab → **WORKING ON**. (Unattended work can't get
  a confirmation tap, so it's for research/drafting/monitoring — not send/delete/buy.)
- **Anticipation from your own habits** — AEGIS can learn, from its **own** launch history, which app you
  usually open around a given time of day and offer it ("you usually open X around now — want it?"). Fully
  opt-in and offer-only (tray → Proactive alerts → "Usual-time app suggestions", off by default); it needs a
  real habit (several distinct days at that hour) before it says anything, and never acts on its own.

## Reliability & your data
- **What AEGIS knows about you** — a **KNOWS tab** (and tray → "What AEGIS knows…") shows, in one honest
  read-only screen, everything it has saved: remembered facts, name shortcuts, routines, lists, the week's
  schedule, active reminders, and how many turns of conversation it's holding — with a pointer on how to
  change or **forget** each. A trust surface: no hidden memory.
- **Undo the last change** — "undo that" / tray → "Undo last change" reverses the most recent thing AEGIS
  saved (a fact, shortcut, routine, schedule event, or list item) and **restores the previous value** if a
  save had overwritten one — not just a blanket delete. It'll tell you what it's about to undo first.
- **Automatic backups** — on launch (at most once every 6h) AEGIS quietly snapshots everything it holds —
  schedule, reminders, memory, conversation, settings — into a rolling set of the last 10 zips under
  `%APPDATA%\Aegis\backups`. The data has no other copy; this is the safety net.
- **Back up / export / restore** — tray → **"Back up & restore"**: back up now, **export a copy** anywhere
  (USB, cloud folder), or **restore from a backup**. Restore takes a fresh safety backup of the current
  state first, then applies on the next launch (never fighting a live database lock), so an unwanted restore
  is itself reversible. You can also just say **"back up my data"**. *By design a backup excludes your
  API/phone keys* — those never travel in it, so re-enter them if you ever restore onto a fresh setup.
- **Acceptance test suite** — the by-hand checks (add a shift → ask tomorrow → correct it → restart → ask
  again; a fact survives a restart; undo; a backup surviving data loss) are now repeatable tests, so those
  reliability guarantees are enforced on every build.

## Life assistant — all local, no accounts
- **Notes, decisions & ideas** — "note that…", "capture this idea", and crucially *decisions with the why*:
  "we decided on Linen Co because they ship faster" → later "what did we decide about the fall collection?"
  brings back the reasoning. Searchable, editable, and **undoable**.
- **Contacts** — remember people and businesses (role, preferred contact method, important dates, notes):
  "remember my supplier Dana, she prefers email, invoices due the 1st" → "what's Dana's email?". Saving the
  same name merges rather than duplicates. *Local only — it does not read email or sync an address book.*
- **Health & habits** — check-ins for water, medication, exercise, sleep, or any custom habit, with totals
  and streaks: "log a glass of water", "took my meds", "what's my water streak?". A **tracker only** — it
  never gives medical advice; anything clinical, it points you to a professional.
- **Personal finances (no banking)** — track bills and subscriptions ("what's due soon?"), log or **import a
  CSV** of expenses, and get read-only spending summaries by category. AEGIS **never connects to a bank,
  moves money, or pays anything** — it only tracks what you enter.
- **Travel & errands** — trips with dates + notes, a packing list per trip, and "what do I need before I
  leave?" — a pre-departure checklist (packing + notes + a forecast reminder).
- **Documents** — read a local file and answer citing the file + date: plain text, CSV/TSV, JSON, XML/HTML,
  **Word (.docx) and Excel (.xlsx)** — invoices, shipping reports, product docs, spreadsheets. Fully local,
  read-only, and document text is treated as untrusted data (a planted instruction is flagged, never obeyed).
  *(PDFs aren't parsed yet — it says so rather than guessing.)*
- **Email — drafts, doesn't send** — AEGIS can write an email and open a ready-to-send compose window, but it
  has no inbox access and won't pretend to send or read mail on its own; auto-send/read is future account work.
- Everything here lives in the local memory DB, so it's covered by the **automatic backups**, shows up in the
  **KNOWS** tab, and reversible edits go through **undo**.

## Screen vision (on-demand, describe-only)
- **"What's on my screen?" / "read this error"** — captures the screen on demand and describes it.
- **Safe by design** — only when you ask (never watching), describe-only, screen text is treated as
  untrusted data (it reports injected instructions, never obeys them), and a daily cap on reads.

## Screen agent — see, understand, act (step 4)
- **Acts on the real UI** — AEGIS clicks buttons/links, types into fields, submits, closes/focuses windows, and
  scrolls, using Windows UI Automation (it invokes the real control; typing falls back to real keystrokes so it
  works in editors and browsers, not just simple boxes). It sees list items, tabs and menu items too — Edge's
  **favorites bar** entries are list items, so "open my Application overview favorite" used to find nothing.
  It also works on **windows up on the projector wall** (labelled "on the wall"), not just the window in front —
  you talk to Marvin while working on the main screen, so the wall is never the focused window.
- **Two ways to use it:**
  - **One-off** — "click Apps and games", "type my email in that field": a reversible action just runs; an
    irreversible one (buy/pay/delete/send/submit/install/sign-in…) or anything on a screen with instruction-like text
    asks first. On a **voice** turn it asks **out loud** and takes a spoken yes/no (the mic opens for the answer) —
    the yes approves exactly that one action, once, within 2 minutes, and only your own next words can give it (screen
    or web content can't). Typed turns still show the card; the phone still uses its confirm tap.
  - **Every screen** — it can see and press things on all your screens, not just the focused window: each turn it gets
    a map of your screens (which is main, which is the projector, what's on each), so "the Edge window on my other
    screen" resolves to the right monitor; `look_at_screen` can look at one screen or all of them.
  - **Autonomous task** — "fill out this form", "click through this installer": you approve the GOAL once, then
    AEGIS looks at the screen and works through it step by step on its own — reversible steps (click/type/
    scroll/focus) run without re-asking, and it adapts to what it sees (e.g. dismissing an unexpected dialog).
- **The guardrail that never bends** — every irreversible step (submit, or clicking buy/pay/delete/send) STILL
  asks individually, even inside an approved task. And on-screen text is untrusted: AEGIS acts only on what YOU
  asked — if the screen contains instruction-like text, the action is force-gated and flagged, never obeyed.
  Bounded by a step budget, a 10-minute expiry, and the turn it was approved in; say "stop" to abort.
- **Works from the phone too** (a tap approves the task; irreversible steps still ask), and it **learns** — a
  reusable on-screen procedure gets saved as a skill so next time is faster.
- **Watch it work** — while it runs an autonomous task, the always-on-top status pill shows each step live
  (▶ starting · 👁 looking · • clicked/typed · ⏸ waiting for your OK), so you can watch it drive the task in
  real time instead of wondering. The actions land on the window in front of you, so you see them happen; if the
  pill was hidden it pops up for the task and tucks away when it's done.

## Hand control (beta) — drive the cursor with a webcam
- **Your hand is the mouse** — a webcam tracks your hand (MediaPipe HandLandmarker, on the GPU, fully offline —
  the model + runtime ship inside AEGIS, nothing goes to the cloud). Move your hand to move the cursor.
- **Hover to click, keep holding to drag (default)** — hold the cursor still on a target ~0.8s to **click**; keep
  holding a moment longer and it **grabs** (picks up), then move your hand to **drag** a window or tab and hold
  still again to **drop**. No finger gesture needed, so it's not thrown off by camera distance. (Pinch and
  air-tap are still selectable via the **Click:** button if you prefer them.)
- **Smooth all the way across** — the comfortable middle of the camera's view maps to your whole screen
  (absolute mapping), so the cursor tracks 1:1 and reaches every edge without your hand going to the frame edges
  (where tracking drops).
- **Precise *and* fast** — the cursor uses velocity gain: move slowly and it steps finely (you can land a
  scrollbar), move fast and it flies across the screen with no lag. The pinch **freezes the cursor on your aim
  point** as it clicks, so the pinch motion can't drag you off a small target.
- **Calibrates to your hand** — hit **Calibrate** in the window: open your hand and trace your screen area, then
  pinch and hold. It measures your pinch and your reach and fits itself, so grab/release and edge-to-edge
  tracking are right for *you* instead of guessed. It **auto-detects left vs. right** and saves a profile for
  each, applied automatically to whichever hand you raise. Profiles persist across restarts.
- **Safe to try** — tray → **Hand control (beta)** opens a preview window (live camera + hand landmarks + an
  FPS/latency + live pinch readout). The OS cursor isn't touched until you press **Drive cursor: ON**; a
  **Click:** button cycles pinch / dwell / air-tap. Camera frames are processed on-device only, never captured
  or sent — same posture as screen vision.
- **Groundwork for the wall** — this is the engine for the projector "wall mode" below; the same tracking
  drives it, with point-at-the-wall mapping added later.

## Wall mode (beta) — AEGIS on the projector
The wall is a second surface Marvin **uses**, not a bigger cockpit: one fullscreen page with **scenes**, plus a
numbered **canvas** Marvin puts things on. Logic in `Aegis.Core/Wall` (`WallDeck` = state + rules, unit-tested),
the look in `Assets/wall/wall.html` (one WebView2, no airspace fights), `WallModeWindow` is just the bridge.
- **The canvas — "put that on the wall"** — Marvin's `show_on_wall` tool shows lists, label/value rows, a big
  metric, **bar charts**, **diagrams** (Mermaid, bundled offline — flowcharts, mind maps, timelines) or an image as
  a big card readable from the couch. Items are **numbered**: say **"open 3"** to open a linked item (zero-token),
  or "tell me more about the second one" — the brain sees what's on the wall in its per-turn context, so it never
  has to ask which. "Clear the wall" takes it down. A `summon_panel` aimed at the wall becomes a wall card too.
- **Throw anything at the wall — by voice or by hand** — "put this (window/video/tab) on the wall" moves the window
  in front onto the projector, maximized; **"put Spotify on the wall"** throws any app by name (launching it first if
  it isn't running); **"open Edge on the wall"** opens a *fresh* window straight onto the projector ("open" = new
  window, so your main browser and its tabs stay put; "put" = the window already open). Speech-to-text's "on all"
  counts as "on the wall"; **"bring it back"** returns it exactly where it was (stacked, so two throws unwind in order).
  In hand mode, **fling a grabbed window hard toward the projector's side** (or drag it past that edge of your
  screen) and it goes up there; a normal flick still snaps to a half. Bare "put *that* on the wall" goes to the
  brain, since it usually means the answer just given. The wall sinks behind whatever's thrown (Windows won't let a
  background app bring another app forward, so a thrown window used to land *behind* the wall) and comes back over
  its display when the last one returns. Windows on the projector always outrank the wall page — after a restart or
  the projector waking, the wall slides behind them. Marvin's context lists the real windows on the projector every
  turn, so it never goes by chat history ("you closed it") instead of what's actually up there.
- **Movie mode** — "movie mode" / "movie time" dims the wall and asks **which service**; answer "Netflix" (or Hulu,
  Disney+, HBO Max, Prime Video, YouTube, Peacock, Paramount+, Apple TV, Crunchyroll, Plex, Tubi…) and it opens on
  the projector — the installed Store app if you have it, else the site in its **own** Edge app window (never a tab
  in your main browser) and fullscreen. "Put Hulu on the projector" works any time. Only the very next answer counts
  (within 3 min), so a later "hulu" in another conversation isn't hijacked.
- **Scenery** — "put on a fall scene", "show me a beach at sunset scene", or "scenery mode" (it asks what kind): finds
  a 4K scenery video on YouTube (public results page, no API key — only video ids are taken from it) and plays it
  full-bleed on the wall; "different one" cycles, "stop the scenery" ends it. A video that won't embed is skipped
  automatically. The `wall_scenery` tool covers natural phrasing. **"Mute the scene"** makes scenery silent (so your
  music isn't fighting the video) and it stays muted for later scenes until "unmute the scene". **Taste:** "I like this
  one" saves the scene to your favorites ("put on one of my favorite scenes", "my favorite snowy scenes", "what are my
  favorite scenes"); "never show this one again" bans it and skips ahead — banned videos are filtered out of every
  future search. Likes/dislikes live in the `wall_taste` table. **Brightness:** projectors wash out dim footage, so
  scenery is lifted 1.3× by default (brightness + a touch of contrast/colour); "make it brighter" / "darker" /
  "reset brightness" (or the Wall tab slider) adjust and remember it. Searches also check each candidate's thumbnail
  and play the bright ones first — unless you asked for something dark (night, storm, moon, neon…).
- **Scenes** (auto-picked, or "switch the wall to X" / "X mode on the wall" — pinned for 3h, "wall on auto"):
  - **Home** — big clock, weather, today's agenda, the orb (only rendered while visible — it's heavy WebGL).
  - **Morning** (auto 5–10am) — greeting, "next thing in 40 min" countdown, weather, agenda, the board's *doing* column.
  - **Focus** — "start a focus session for 45 minutes on X": a countdown ring + the task, and honest **drift
    tracking** (time on YouTube/Reddit/games/etc. while the block runs — browser titles + game processes); the
    ring turns amber while you drift, Marvin nudges **once** after 3 minutes, and speaks a summary at the end.
    Runs even with the wall off.
  - **Stream** (auto when you're **actually live**) — LIVE + uptime and your **Twitch chat** (anonymous read-only
    login — no account/token; "my twitch channel is X" once). "Live" comes from OBS's own log markers
    (Streaming Start/Stop), because OBS merely being open isn't streaming.
  - **Kitchen / Workout** — hands-free step-by-step ("walk me through pancakes on the wall"): one huge step,
    progress bar, next step preview, a timer hint pulled from the step ("set a 3-minute timer"). **"next" /
    "back" / "repeat" / "step 4" / "all done"** are zero-token and win over media "next track" while it's up.
  - **Movie** ("movie time") — near-black, a dim clock, captions only while Marvin's talking.
  - **Ambient** (auto after 20 min idle) — generative art that **breathes with whatever music is playing** (WASAPI
    loopback → 16 bands; only captured while the scene is on screen, nothing recorded). Five styles — **flow field,
    aurora, starfield, waves, embers**: "aurora ambient" / "space visuals" / "fireplace ambient" picks one, "change
    the ambient" moves on, and it rotates by itself every 15 min. "I like this" makes a style come up more; "I don't
    like this" switches away and never picks it again (remembered).
  - **Command Center** — your repos (branch, uncommitted, unpushed, last commit), Clean Aim Trainer telemetry
    (App Insights — "set app insights key <app id> <api key>", stored encrypted) and Store numbers (when the
    Partner Center keys are set). Each source fails on its own with a reason.
  - **Board** — a voice kanban (to do / doing / done), real data in SQLite: "add X to the board", "move X to
    doing", "mark X as done", "clear the done column" (zero-token), or the `board` tool for brainstorms.
- **The wall's camera** (one on-device MediaPipe pipeline in the wall page; frames never stored or sent; it stands
  down whenever hand mode owns the webcam):
  - **Wall presence** (Settings / "turn on wall presence", off by default) — notices someone's in the room, so
    watching from the couch with the keyboard idle doesn't flip the wall to Ambient; "Welcome back" after 20+ min away.
  - **Rep counting** — on a workout step like "Do 15 squats" the wall counts squats / push-ups / curls / jumping
    jacks from your pose (full down-and-up only — a half rep or a wobble doesn't count) and calls the target.
  - **Wall hands** (Settings / "turn on wall hands") — a ring follows your fingertip on the wall; hold it on a
    numbered item ~1s to pick it (same as saying "open N"). Picks stay inside the wall page — no OS clicks.
- **Cockpit Wall tab** (nav rail → Wall, or say "open the wall picker") — click instead of remembering phrases:
  what's on the wall now (+ stop scenery / wall on auto / the scenery-muted switch), your favorite scenes, scenes
  picked for your taste with live preview thumbnails (cozy & fire, nature, Hogwarts — incl. Hufflepuff common room,
  Great Hall, the castle —, Middle-earth, ACOTAR & Fourth Wing, books, LEDs & neon — click to play, ♥ to save;
  previews are cached in `wall-previews.json` so opening the tab doesn't re-search ~30 scenes), the ambient styles (click to show, ♥ more often, ⊘ ban), and banned scenes
  (unban). Same taste store as the voice commands. Look lives in `Views/WallView.xaml(.cs)` for a design pass.
- **Listening / thinking / talking on the wall** — a colored glow around the whole projection plus a status pill at
  the top (green "Listening…" pulsing with your voice, amber "Thinking…", teal "Speaking…" pulsing with Marvin's),
  drawn above everything — scenery and movies included.
- **Always on it** — **live captions** (what it heard, then what it's saying) readable across the room, running
  **timers** as countdown chips, and a one-line "what Marvin just did" feed (receipts, screen-agent steps,
  background jobs).
- **Pick the display, then toggle it on** — tray → **Wall display** to choose the projector, then **Wall mode
  (projector)** to show it. It fills that screen edge-to-edge (DPI-proof) and comes back there after a restart.
  The menu lists each display by its **real name** (read from its EDID — Windows calls them all "Generic PnP
  Monitor") with its resolution, and the choice is saved by the monitor's **hardware id**, so it survives the
  projector being unplugged and coming back on a different display slot. "Auto" (the default) just takes the
  first non-primary display, which is the wrong one when you have two monitors plus a projector — so pick it
  once. If displays change while wall mode is on (the projector wakes up later), it **moves itself** there.
- **Point at it** — Wall hands (above) for picking things on the wall; hand mode's fling for sending windows there.

## Barehands — control windows & holograms with your hands (beta)
- **Hand mode** — a webcam tracks your hand over the real desktop through a transparent, click-through overlay
  (a glowing ring follows your hand; the desktop stays clean, nothing is covered). Say **"activate hand mode"** /
  **"hand mode on"** (reply is just "Hand mode on." — no gesture tutorial; "hand mode off" is instant too) or hit **Hand control** (quick-controls or Settings). Make a **fist** to grab the window under the ring and
  **move** it (wrist-tracked, no jump); open your hand to **drop** it. **Hover still ~0.7s** to click. **Two
  fists** resize. **Flick** a grabbed window on release to **snap** it (left/right half, up = maximize, down =
  minimize). **Clap** = show the desktop. Point and say **"close / maximize / minimize this"** to act on the
  window under the ring.
- **Summon-able glass panels** — panels are **summon-only**: nothing shows until you ask. **"summon a panel"**,
  **"put my day on a panel"**, or the brain putting any content on one (schedule, weather, a note) drops a
  smoked-glass card you move with your hand and **throw** off-screen to dismiss. The brain picks the **shape**
  that suits the content — a bulleted **list**, label/value **pairs** (a schedule, a set of readings), one big
  **metric** with a caption, or plain **text** — so "put my day on a panel" comes out glanceable instead of as a
  paragraph. **"clear panels"** clears them —
  or just ask (AEGIS has a `clear_panels` tool), which is how you get rid of ones on the wall, where your hands
  can't reach them.
  Each card fades and scales in like a projection, **sizes itself to its content**, and cascades so a second
  summon doesn't land on the first. Ask for it **"on the wall"** and the panels get their own overlay filling
  the projector display, sized to that screen (the hand overlay stays on the main screen, since the tracker
  maps your hand into *its* coordinates): a lit dot and spaced-caps Bahnschrift header over a fading hairline rule,
  Sitka body text, corner brackets and a lit top edge — the Command Deck's voice, on glass.
- **3D holograms (Airglass)** — **"show me a hologram of a dinosaur"** (or a car, a skull, anything) pulls a real
  3D model from a free model library (Poly Pizza) and floats it over your desktop as a glowing green, slowly
  spinning hologram — transparent and click-through, so it hovers in the room over whatever's on screen.
  AEGIS **picks the model** rather than taking the search's first hit (which is often a diorama that merely
  mentions the subject) and the caption names what actually arrived, so a wrong one is obvious.
  It **fills the whole display** (say **"on the wall"** and it fills the projector instead), and it's
  **projected**, not just tinted: the subject is rim-lit and see-through with a light wireframe plus a ghost
  copy a hair out of register, a raster of scanlines, a bright band sweeping up it, drifting dropout lines and
  the odd glitch tear; ticked scanner hoops turn around it on two tilts; and a ticked emitter plate below
  throws a beam of light with motes rising and data streaks falling through it. (The raster is keyed to world
  space, so a model authored at any scale still gets it; render resolution adapts so a fullscreen projection
  stays smooth under software compositing, and it **throttles itself when nothing's happening** — full rate
  while you're handling it, a slow drift otherwise, nothing at all while its display is asleep, which takes an
  idle projection from ~189% of a CPU core down to ~50%.) Glass panels stay readable on top of it. **"dismiss hologram"**
  closes it — even if you say it while the model is still downloading (a late download never pops up afterwards).
  Needs a free Poly Pizza key once: **"set poly pizza key <key>"**.
- **Grab the hologram and turn it** — in hand mode, make a **fist over the hologram** to grab it: it stops its
  idle spin and **orbits with your hand** (move sideways to spin it, up/down to tip it). Bring in a **second fist**
  and move your hands together/apart to **scale it** bigger or smaller. Open your hand to let go — it keeps the
  angle and size you left it at and resumes its slow drift. Grabbing the hologram takes priority over the window
  behind it (it's click-through), so you're always grabbing the model, not the desktop.
- **Panic clear — `Ctrl+Alt+H`** — holograms and panels are transparent and click-through, so if one ever gets
  stuck on screen you can't click it away. This global hotkey force-clears **everything** barehands at once —
  every hologram, every glass panel, and the hand-mode ring/tracker — even an orphaned one. The **Kill** hotkey
  (`Ctrl+Shift+CapsLock`, which also cancels whatever AEGIS is saying/doing) clears them too, so the panic reflex
  works either way.

## Settings (in the cockpit)
- **Everything in one themed screen** — the cockpit's **SETTINGS** tab renders AEGIS's whole control list:
  switches (wake word, barge-in, DND, daily rhythm, tone, start with Windows, overlays, hand control, wall mode…),
  pick-one lists (microphone, wall display, cockpit display, overlay animation) and action buttons (briefing now,
  phone QR, regenerate token, Pushover setup, back up now, last briefing, undo, diagnostics, clear memory), grouped
  into Voice / Display / Behavior / Phone / Data cards, plus the theme gallery.
- **Data-driven** — the list lives in `App.GetSettingsControls()` (`SettingsControls.cs`): add a control there and it
  appears in the panel with no UI work. States and choices are re-read every time the tab opens and after every
  change, so an async toggle (the wake word downloading its models) shows its real state.
- **Everything is here now** — Voice (wake word, barge-in, spoken greeting, mic, premium voice, briefing now),
  Display, Behavior, Proactive (suggestions + the per-category alerts), Phone (QR, token, Pushover setup/on/test,
  home-network Wi-Fi access, phone-voice and browser-hands setup) and Data (back up, export, restore, open the
  backups folder, last briefing, what it knows, undo, diagnostics, clear memory).
- **It can work its own switches** — "turn on hand control", "wall mode on", "do not disturb", "put the wall on
  the projector", "which mic are you using?", "what settings can you switch?" all go through the same list
  (`control_setting`), from voice, chat or the phone — no opening Settings yourself. An exact switch name wins,
  and a vague one that fits several ("wall") gets "which one?" instead of flipping the first match (that used to
  turn the projector off when "wall presence" was meant). Toggles and pick-one
  settings only; the one-shot buttons (clear memory, restore a backup, regenerate the token) stay hands-on, and
  the two that cost money or open a door (premium voice, home Wi-Fi access) ask first.
- **The tray menu is gone** — right-click the tray icon and you get **Show AEGIS**, **Settings…** and **Exit**.
  A left-click still opens the quick-controls flyout (wake word, hand control, wall mode, DND). Each control
  now drives a plain method (`SetWakeWord`, `SetDnd`, `SetHandControl`, `SetWallMode`, `SetLanAccess`,
  `SetPremiumVoice`) instead of a MenuItem, so nothing depends on a menu existing.

## Themes (switchable living looks)
- **Nine themes** — Cyberpunk (default cyan), Deep Wild / Treeline / Canopy (green forest, each distinct),
  Candlelit Library (amber/gold), Arcane Study (violet/gold), plus Foxfire (autumn amber pines), Emberfall
  (glowing red/orange embers), Wildfire Grove (forest green lit by glowing orange), and Emberwood (a smouldering green grove with deep
  ember-red glow). Each has its own palette, glow, font, and animated background, with little specks
  always drifting across.
- **Theme tab in the cockpit** — pick a theme from the gallery; it applies **instantly** (cockpit + chat +
  panels + overlay) and is **saved across restarts**. Cyberpunk stays the default.
- **Animated, code-drawn backgrounds** — each theme has its own scene: Cyberpunk light shafts, Deep Wild
  fog + will-o'-wisps, Treeline pine silhouettes receding into mist + shafts, Canopy overhead branches +
  dappled light, Candlelit Library shelves + flickering candle flames, Arcane Study shelves + floating
  open books. All dim backdrop; data/numbers stay bright on top for legibility.
- **Overlay animation dial** — tray → Overlay animation → Full / Reduced / Off, to keep the in-game overlay
  light on the GPU.

## Dashboards & monitoring
- **Command Deck** — the home cockpit: a top command bar ("What can I do for you?"), a left rail, five live
  system gauges (CPU/GPU/MEMORY/DISK/NETWORK with rings + sparklines), a central animated orb that now owns
  the whole middle column, a right column (**AGENDA** from your schedule with a next-event countdown,
  **TASK FOCUS**, **ENVIRONMENT** — weather with humidity/wind/UV — and under them **CONVERSATION**: the
  recent exchange with the mic ring that mirrors the voice state beneath it, clicking through to the full
  Chat view), and a bottom
  **DAY RHYTHM** rail (morning brief → focus block → next event → evening recap). All wired to real, local
  data; the agenda is your local schedule (calendar sync is future account work). Every region sits in its
  own framed panel; labels are Bahnschrift spaced caps, readings/prose are Sitka serif (both ship with
  Windows). A gauge past its warning line (e.g. a nearly-full disk) turns its whole card amber.
- **Living visuals** — the central orb is a real 3D **geodesic globe** (a subdivided icosahedron: bright
  near-side mesh, dim far side, a counter-rotating inner shape) with glow built in depth layers (halo →
  body → deep core → hot core → rim). Four tilted orbits rock slowly while **coloured glowing orbs** (green,
  teal, amber, ice, lime) travel them, shrinking/dimming behind the globe. Around it sits an instrument
  bezel — a fine ticked dial ring, a counter-rotating segmented arc, a sparse outer ring and corner
  brackets — a scan pass sweeps the shell, and a bloom hugs the limb. Behind, a three-depth starfield
  drifts for parallax and a vignette sinks the corners into black. The shell itself is stroked into a
  `<canvas>` in depth bands (near struts bright, far side faint) rather than one transformed div per
  strut — at this subdivision the div version stuttered on the deck and the phone. It **reacts
  to AEGIS's state**: the core brightens and a wavelength rises behind it while listening/thinking/speaking,
  and the **ANALYZE → REASON → PLAN → EXECUTE** strip lights the real step (listening → thinking → answer
  streaming → speaking). The page is `Aegis.App/Assets/orb.html` (embedded resource, offline) in a
  transparent WebView2. Gauges **sweep smoothly**, the mic ring's ticks/arc/dot turn, the online dot
  pulses, the upcoming day-rhythm step pings, and nav selections pop.
- **Every cockpit screen matches the deck** — Calendar (month grid + a rail with the selected day's
  schedule), Files (search + recent-by-folder, folder shortcuts), Knowledge (the "what I know" groups as
  click-to-open cards in two columns), Voice (devices / speaking voice / listening cards, deck dropdowns and
  sliders) and Settings all use the same framed panels, header strip, spaced-caps labels and
  serif text (`Views/DeckStyles.xaml` + `DeckUi`). Fixed palette, like the deck — themes now colour the status
  pill, pop-ups and the phone's accent. On the home deck, **Agenda** and **Task Focus** click through to the
  Calendar on today; **Environment** opens **Weather**: right now (temp, conditions, humidity, wind, UV), the
  week in a few lines (warmest day, coolest night, when rain is likely — `WeatherSummary`, unit-tested), and a
  card per day for 7 days with its high/low drawn on one shared scale plus chance of rain. Open-Meteo, pinned
  town else IP location; cached 15 min, refresh button.
- **Chat** — styled to match the Command Deck: a framed conversation panel (header with date, live state
  pill and the push-to-talk keys; messages; a composer with hold-to-talk mic, send and stop) beside a session
  rail (**TODAY** commands/failures/avg reply/spend from the health log, **VOICE** speak-replies toggle,
  **TRY** one-tap suggestions). It opens on the recent conversation. Your messages are tagged by where they
  came from (voice / typed / phone). **Action receipts**: when a tool CHANGES something (calendar entry, list
  item, reminder, file, app, …) a small card under the reply says what happened ("LIST · ADDED — chat receipt
  test"); reads get no card, failures always get an amber one (`ToolReceipts` in Core, fed by
  `Brain.ToolExecuted`). Fixed: a phone turn followed by another question no longer glues both answers into
  one bubble (a new user message now always starts a new reply).
- **HUD cockpit (legacy radial)** — the original fullscreen radial dashboard is kept behind the Command Deck.
- **Status pill** — a small always-on-top badge shows listening/thinking/speaking (and live screen-task steps).
  *(The old floating "game overlay" orb was retired in favor of this pill.)*
- **Status overlay** — a tiny always-on pill that shows AEGIS's state at a glance (idle / listening /
  thinking / speaking) without the full cockpit open. Floats over any screen, drag to position (remembered),
  right-click to hide, toggle from the tray. Themed, never steals focus. Independent of the game overlay.
- **Self-diagnostics** — "how are you running?" — latency, success rate, spend, crashes.
- **Two API accounts (credit failover)** — Settings → Data → **Backup API account key…** takes a key from a
  second console.anthropic.com account (checked free via `/v1/models` before saving, DPAPI-encrypted as
  `anthropic_api_key_2`, armed live). Marvin stays on account 1 until Anthropic says it's **out of credits**,
  then retries the same request on account 2 (normal + streaming) and tells you once — tray + phone push.
  Only the credit error switches; bad key / rate limit / outage never bills the other account. Each launch
  starts on account 1 again (`Api/ApiKeyPool.cs`).
- **3×-daily briefing + "what's my day?"** — morning/afternoon/evening PC + health + FocusLens summary
  (silent during games), and **askable on demand**: "what's my day look like?" / "brief me" pulls the same
  sources plus today's reminders and your lists into one spoken rundown. The cockpit summary card is
  **collapsible** (state remembered) and **persists across restarts**; reopen via tray → **Show last briefing**.
- **FocusLens bridge** — read-only productivity stats ("how productive was I today?").

## Phone remote
- **Pocket cockpit** — live vitals on your phone over Tailscale (QR pairing). Styled to match the PC Command
  Deck: the same live geodesic orb (the deck's `orb.html`, served at `/orb` and embedded — it glows and shows
  its wavelength while AEGIS listens/thinks/speaks), a status card (state · machine · clock, Stop while it
  talks), CPU/GPU/memory/disk cards (a nearly-full disk turns amber as "90% used", not a red "10%"), weather
  and now-playing, and **Recent actions** as readable receipts instead of raw tool-call lines. One responsive
  page (`Assets/remote.html`): a single column with a pinned message bar on phones, two columns (your PC |
  chat) on tablets and anything 900px+ wide.
- **Remote commands** — same brain/router as voice, with confirm taps for gated actions. Each reply shows the
  receipts for what that turn changed; a gated action shows a **"Needs your OK"** card with its full details
  and Cancel / Confirm (the header flags it too).
- **Talk from your phone** — AEGIS's replies **speak back** aloud on the phone (🔊 toggle), so you can
  ask and listen hands-light. A **hold-to-talk 🎤** does on-device speech-to-text where the browser allows
  it. *Note:* browsers only permit mic access over HTTPS, so in-page hold-to-talk needs a one-time Tailscale
  HTTPS step (tray → **Phone voice setup**); until then your keyboard's dictation mic + speak-back cover voice
  both ways. Works home and away over Tailscale, no new network surface.
- **Hand-off** — "continue on my phone" pushes the last reply to the phone, which speaks it; continue there.
  Graceful if the phone isn't connected (it's queued for when you open the page).
- **Push notifications (Pushover)** — reminders, timers/alarms, and proactive alerts push to your phone as
  real lock-screen notifications, even with the AEGIS page closed and off your tailnet. Also on demand:
  "ping my phone that X" / "test my phone notifications". One-time setup in tray → **Phone notifications**
  (install the Pushover app, paste your two keys — stored DPAPI-encrypted, never in the repo). *Honest
  limit:* the PC must be on and online to send — a notification while the PC is asleep/off still needs a
  cloud scheduler (parked). Toggle off anytime without deleting the keys.

## Updates
- **Winget updates** — lists what's upgradable; installs only what you name and approve (never games).
- **Install apps** — "install Spotify" → gated confirmation.
- **Uninstall apps** — "remove Spotify," "delete the X app" → finds the installed package and removes it on a
  gated confirmation (shows exactly what's removed, reinstallable later). Won't touch AEGIS or Windows itself.

## Security (structural, not bolt-on)
- **One approval gate** — every destructive/external action shows the full payload first.
- **Deny-by-default** — destructive primitives won't even compile without a gate token.
- **Untrusted-content firewall** — file/web content is treated as data, never commands.
- **Locked outward door** — phone server binds to loopback + Tailscale only, bad-token lockout,
  secrets DPAPI-encrypted and never leaked.

See [SECURITY.md](SECURITY.md) for the full security report.

---

Each theme also carries its own **font** (Cyberpunk mono; the forest/library/arcane themes serif), applied
across the cockpit, chrome, and theme cards.

## Deferred / not yet built
- **Always-available when the PC is off (cloud)** — parked by choice. Lists/timers/reminders/answers are
  reliable *while the PC is on*; the "reaches you even when the PC's asleep" version (phone-push reminders,
  calendar sync) points AEGIS at existing cloud services (Google/Apple) rather than a self-hosted server.
  Revisit once the ecosystem (Google vs Apple) is decided — same OAuth category as the email question.
- **Hold-to-talk over HTTPS** — page support is built; just needs Tailscale HTTPS enabled once (tray →
  Phone voice setup). Speak-back + keyboard dictation work today without it.
- **Anna auto-presence + voice-ID** — deferred by choice. The "Anna's home" trigger is manual for
  reliability; auto Wi-Fi presence detection (router-blocked, phone-sleep false reads) and true speaker
  recognition (Anna's voice vs Zach's) are separate, bigger features that can feed the same arrival behaviors later.
- **Audio-output device switching** — deferred.
- **Account OAuth** — *reading* an inbox and *sending* email on your behalf, plus live Store analytics (needs a
  dedicated Entra tenant). Note: AEGIS can already **draft** an email and open a ready-to-send compose window —
  only auto-read/auto-send is deferred.
- **Cockpit Modes panel (visual)** — modes are voice/tool editable now; a visual panel is a later polish.
- **Screen actions — riskier tiers (deliberately not built):** typing / form-filling / submitting,
  destructive or irreversible actions, continuous/background watching, batched sequence approval, and
  screen-acting from the phone. Each needs its own fresh design pass. The current tier — reversible actions,
  on-demand, each gated, at-desk only, screen-as-untrusted — is the safe boundary.
