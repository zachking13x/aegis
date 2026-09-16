# Agent guide

The full agent handoff & working guide for this project lives in **[CLAUDE.md](CLAUDE.md)** — read it first.

Quick pointers:
- **Build/run/test + live-verify** commands, and the "stop the app before building" DLL-lock gotcha: see CLAUDE.md → *Build / test / run*.
- **Architecture** (swappable local/Claude brain, RAG tool-routing, the self-fixing "Claude rescue" loop): see CLAUDE.md.
- **Security spine** (ConfirmationGate, PathGuard, UntrustedContent, DPAPI secrets) — never weaken it.
- Keep `FEATURES.md` current; keep the xUnit suite (Aegis.Tests) green.
- Local-first: default brain is Ollama; add a short one-liner in `Brain.LocalDescriptions` for every new tool or the local model won't pick it.
