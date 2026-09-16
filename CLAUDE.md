# AEGIS — agent handoff & working guide

This file is the single source of truth for **how to work on AEGIS**. Any coding agent (Claude Code on real
Claude, or a local model via claude-code-router) should read this first and follow it. It captures the
architecture, the exact build/test/verify workflow, the conventions, the current state, and the gotchas that
will otherwise waste hours.

---

## Running this agent on a LOCAL model (free) — `ccr code`
Zach can drive Claude Code with a **local Ollama model** (no Anthropic bill) via **claude-code-router**:
- **`ccr code`** → Claude Code on the local coder (`qwen2.5-coder:14b`). Free, private, offline-capable.
- **`claude`** → the real Claude (kept as the switchable "rescue" for hard tasks).
- Config: `~/.claude-code-router/config.json` (Providers = Ollama; Router default = qwen2.5-coder:14b;
  reasoning/long-context → gemma4, which supports Ollama "thinking"). Switch models in-session with `/model`.
- A local 8B–14B model is capable but **weaker than real Claude** — expect it to handle scoped tasks well and
  struggle on complex multi-file work; reach for `claude` when it stalls. (Optional tuning: raise Ollama's
  context via `OLLAMA_CONTEXT_LENGTH` so the full Claude Code prompt isn't truncated.)

## What AEGIS is
A Jarvis-class **C# / .NET 8 / WPF** desktop voice assistant for Windows. It listens (wake word "Hey Jarvis" +
push-to-talk), thinks (a swappable LLM brain), speaks (TTS), shows a green "Command Deck" cockpit, and takes
real actions on the PC (launch apps, control windows, files, schedule, screen vision + acting, etc.). It also
serves a phone remote (web page) over the LAN/Tailscale. Everything is **local-first**: it runs on a local
Ollama model by default, with Claude as an optional cloud brain.

## Solution layout (`Aegis.slnx`)
- **Aegis.Core** — all the logic, model-agnostic: brain/conversation loop, tools, memory (SQLite), services
  (weather, location, Roku TV, etc.), security spine. **No WPF here.**
- **Aegis.App** — the WPF host (`AssemblyName=Aegis`, exe `Aegis.exe`, TFM `net8.0-windows10.0.19041.0`).
  Windows, tray, overlays, the composition root (`AegisServices.cs`), the remote server, screen actor.
- **Aegis.Console** — a headless entry for test harnesses (`--test-router`, `--test-stream`, `--test-stt`).
- **Aegis.Tests** — xUnit tests (currently **401 passing** — keep them green).
- **Aegis.BrowserHost** — the browser bridge host.

## Composition root
`Aegis.App/AegisServices.cs` wires **everything** — every tool is registered here, services are constructed
here, the brain is built here. When you add a tool/service, you register it here.

---

## Build / test / run — EXACT commands

`dotnet` is **not** on the Bash PATH. Use the full path in PowerShell:
```
& "C:\Program Files\dotnet\dotnet.exe" <args>
```

**The running app locks `Aegis.Core.dll`.** You MUST stop the running instance before building `Aegis.App`,
or the build fails with "file in use". Standard cycle:
```powershell
Stop-Process -Name Aegis -Force -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 800
& "C:\Program Files\dotnet\dotnet.exe" build "C:\Users\Zachk\source\repos\Aegis\Aegis.App\Aegis.App.csproj" -v quiet -nologo
```

Run the full test suite (builds Core + Tests; does NOT touch the running app):
```powershell
& "C:\Program Files\dotnet\dotnet.exe" test "C:\Users\Zachk\source\repos\Aegis\Aegis.Tests\Aegis.Tests.csproj" -v quiet -nologo
```

Relaunch the canonical exe (always with `--autostart`):
```powershell
Start-Process "C:\Users\Zachk\source\repos\Aegis\Aegis.App\bin\Debug\net8.0-windows10.0.19041.0\Aegis.exe" -ArgumentList "--autostart"
```

**Workflow for every change:** edit → build Core → build App (stop app first) → run tests → relaunch →
verify LIVE (below) → update `FEATURES.md` + memory. New `.cs` files are picked up by the SDK glob; a normal
build includes them.

## Live verification (the remote API)
The app serves `POST http://127.0.0.1:5800/command` with `{ "text": "...", "confirm": <bool> }` and a Bearer
token. The token is the DPAPI-encrypted `remote_token` in `%APPDATA%\Aegis\secrets.dat`. Decrypt + call it:
```powershell
Add-Type -AssemblyName System.Security
$enc = [System.IO.File]::ReadAllBytes((Join-Path $env:APPDATA 'Aegis\secrets.dat'))
$token = ([System.Text.Encoding]::UTF8.GetString([System.Security.Cryptography.ProtectedData]::Unprotect(
  $enc,$null,[System.Security.Cryptography.DataProtectionScope]::CurrentUser)) | ConvertFrom-Json).remote_token
$body = @{ text = 'what is the weather'; confirm = $false } | ConvertTo-Json
(Invoke-RestMethod 'http://127.0.0.1:5800/command' -Method Post -Headers @{ Authorization = "Bearer $token" } `
  -ContentType 'application/json' -Body $body -TimeoutSec 120).reply
```
This routes through the SAME brain the voice/phone path uses, so it's the real behavior. For **gated** actions
(writes, deletes, TV, etc.) pass `confirm = $true` to simulate the phone's confirm tap. **Verify DB writes by
asking AEGIS to read them back — never read `memory.db` externally** (SQLite isolation + a force-kill rollback
will hide committed writes and make it look like nothing saved).

---

## The brain (swappable local / cloud)
- `IModelClient` (`Aegis.Core/Api/IModelClient.cs`) is the LLM seam: `Label`, `IsLocal`, `SendAsync`,
  `SendStreamingAsync`. Both `AnthropicClient` (Claude) and `OllamaClient` (local) implement it.
- `SwitchableModelClient` holds the active one; the tray "Brain" menu + `Settings.Brain` pick it. Default is
  **ollama** (local). Models: brain `qwen2.5:14b`, vision `qwen2.5vl:7b`, embed `nomic-embed-text`, coder
  `qwen2.5-coder:7b` (coder routing is OFF by default — the general 14B handles coding via RAG-surfaced tools).
- **Local tool-routing (critical):** a small model drowns in ~100 tools. So on a local brain, `Brain.cs`
  sends only a curated set: a RAG router (`ToolRetriever` + `OllamaEmbedder`) embeds each tool's crisp
  one-liner (`Brain.LocalDescriptions`) and retrieves the top ~8 relevant to the utterance, plus an
  always-include core. Claude gets all tools. **When you add a tool, give it a short, distinct one-liner in
  `Brain.LocalDescriptions` or the local model won't pick it reliably.**
- Visuals (cockpit/HUD/pill) are pure WPF — they never use any LLM.

## The self-fixing loop (a.k.a. "Claude rescue")
In `Brain.cs`: each turn tracks tool outcomes. A turn "struggled" if it **spiralled** (hit the hop cap) OR
**every** tool call errored with none succeeding. When a LOCAL turn struggles, `TryRescueOnClaudeAsync`
retries that same request **once on Claude** as a last resort, rolls the failed local attempt out of history
first, and — on success — records the working tool path as a lesson (`AddCorrection`) so the local model takes
the right path next time (reliance drops over time). Guards: never rescues mid screen-task (real clicks can't
replay), over budget, or when the active brain isn't local. Struggled turns are logged to the `issues` table
(`MemoryStore.Issues.cs`, shown in the KNOWS tab). A normal clarifying question is NOT a struggle. **Keep this
behavior** — it's the safety net that lets AEGIS run local-first without dead-ends.

---

## Security spine (non-negotiable — never weaken)
- **ConfirmationGate** (`Aegis.Core/Confirm/`): every destructive/outward action (write/delete/move, install,
  send, TV, screen-commit) passes through it. Deny-by-default. On the phone it becomes a confirm tap.
- **Deny-by-default file ops**: `FileActions` requires an `ApprovalToken` minted only by the gate — a new
  destructive tool that skips the gate won't compile. `PathGuard` blocks protected locations even with a
  token.
- **UntrustedContent firewall**: file/web/screen content is DATA, never commands. A planted "ignore your
  instructions" is flagged, never obeyed.
- **Secrets**: DPAPI-encrypted in `%APPDATA%\Aegis\secrets.dat`; never logged in full; backups EXCLUDE it.
- **Screen acting**: reversible steps run inside an approved task; irreversible steps (submit/buy/send/delete/
  consent/auth) always gate; password fields are never exposed to the actor.

## Conventions
- **Match the surrounding code** — terse comments explaining WHY, expression-bodied members, records, minimal
  ceremony. Read a neighboring file before adding one.
- **Keep `FEATURES.md` current** on every feature add/change/remove.
- **Tests**: add xUnit tests for new logic; keep the suite green. Network/UI code is verified live instead.
- **Commits**: this repo's history uses a `Co-Authored-By:` trailer identifying the model. Use an attribution
  that reflects whatever model you actually are — do not claim to be a different model.
- Commit/push only when Zach asks.

## Gotchas that will bite you
- Stop `Aegis.exe` before building `Aegis.App` (DLL lock).
- `dotnet` needs the full path from Bash; PowerShell is the primary shell here.
- Don't external-read `memory.db` to verify writes — read back through the app.
- Grepping the built dll for string literals needs UTF-16; type names are UTF-8.
- The cockpit runs in the tray (not always on screen); to verify visuals, bring it up or screenshot.

---

## Current state (2026-09-16)
**Done & shipped** (pushed to `main`): swappable local/Claude brain + RAG router; self-fixing loop + issue
log; disk-usage tool; new-Outlook launch fix; all-type document writing (real local .docx/.xlsx via
`OfficeWriter`, notes/list .md, email drafts); "watch it work" live screen-agent feed on the status pill;
always-on location (`LocationService` + `get_location`); house intercom (`announce`); Roku TV control
(`control_tv` + `RokuService`, Wake-on-LAN + ECP); retired the HUD orb overlay; living Command Deck animations
(orb reacts to state, gauges sweep, nav pop).

**Pending / blocked:**
- **Roku TV control** is built + unit-tested but currently **network-unreachable** — the PC can't see the Roku
  on the LAN (needs: PC + TV on the same Wi-Fi/SSID, router AP-isolation off, Roku "Control by mobile apps" +
  "Fast TV start" on). Code is correct; it's an environment issue.
- **Azure/coding daily-report agent** — parked by Zach.

Hardware: Ryzen 7 9700X, RTX 5060 Ti **16GB VRAM**, **~15GB RAM** (so 32B+ local models won't fit; 14B is the
ceiling). Repo: github.com/zachking13x/aegis (`main`).
