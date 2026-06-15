# AEGIS

A Jarvis-class desktop assistant for Windows — voice + text control, a fullscreen radial
"cockpit" hub, a game overlay, and a phone remote, all driven by one shared state machine.

> Personal project. C# 12 / .NET 8 / WPF.

## Projects
| Project | What it is |
|---|---|
| **Aegis.Core** | Brain (Anthropic API, tool-use loop), router, tools, memory (SQLite), voice (STT/TTS), wake word, sensors, confirmation gate. No UI. |
| **Aegis.App** | WPF host — cockpit hub (Dashboard / Chat / Diagnostics / Voice views), game overlay (HUD), tray, hotkeys, phone remote server, autostart. |
| **Aegis.Console** | Offline test/diagnostic harness (`--test-router`, `--test-stt`, `--dump-sensors`, `--test-store`, …). |
| **Aegis.BrowserHost** | Native-messaging relay for the Chrome extension ("browser hands"). |
| **Aegis.Tests** | xUnit test suite. |

## Build & run
```powershell
dotnet build                 # build all
dotnet test Aegis.Tests      # run tests
dotnet run --project Aegis.App   # launch the assistant
```
Requires the .NET 8 SDK and the Windows 10 SDK (TFM `net8.0-windows10.0.19041.0` for the
WinRT now-playing panel). Open `Aegis.slnx` in Visual Studio 2022/18.

## Runtime data (NOT in the repo)
These live under `%APPDATA%\Aegis\` and are created on first run — never committed:
- `secrets.dat` — DPAPI-encrypted API keys + the phone remote token.
- `models/` — Whisper (`ggml-base.en.bin`) + openWakeWord ONNX models, downloaded on demand.
- `memory.db`, `usage.csv`, `settings.json`.

The Anthropic API key is entered on first launch (or via `ANTHROPIC_API_KEY`) and stored
encrypted; no keys are in source.

## Notes
- Wake word: "hey jarvis" (openWakeWord, fully local). Push-to-talk: hold `Ctrl+CapsLock`.
- Cockpit hub: `Ctrl+Alt+CapsLock`. Game overlay toggle: `Ctrl+Alt+O`.
- Destructive actions (power, app-kill, installs) route through a confirmation gate.
