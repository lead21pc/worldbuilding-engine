# Worldbuilding Engine

A desktop app for asking an LLM about your own lore **without letting it quietly rewrite that lore**.

Think of SillyTavern, but for the world bible instead of the roleplay: local files, your own model login, plenty of knobs, and some assembly required.

> **Early version, for tinkerers.** You need to be comfortable with a terminal, building from source and hand-editing Markdown. It has been tested on one Windows machine and not yet used for a long project. The interface and the model's answers are in Vietnamese only.

[Tiếng Việt](README.vi.md)

![The app leaves an undecided question to the user and lists the possible answers](docs/screenshot.png)

## Why

A chat model that helps with a large setting tends to fail in the same few ways: it forgets a source it needed, turns "not decided yet" into "no", treats its own suggestion as canon, or lets a character know something they never learned. This app puts a small program between you and the model that keeps the state and refuses those moves where it can.

- **Only you make canon.** End your message with the line `Thông tin này là [canon]` ("this information is [canon]"), then confirm the card that appears. The model has no way to do it.
- **Sources are delivered whole and listed.** The model asks for a module; the app reads it from disk, sends the full text and shows what each answer was based on. If a file changes later, the answer is marked.
- **Open questions stay open.** When something is yours to decide, you get a question card instead of an invented answer.
- **Reasoning checks.** Eight built-in [controls](docs/controls.md) (institutions, economy, war, belief, professions, mortality and others) are pulled in when the subject calls for them. They are plain English Markdown that you can read and change, and you can [add private ones](docs/controls.md#private-controls) without touching the code.
- **Unfinished work survives.** Close or kill the app in the middle of an answer, reopen it and continue.
- **Your lore files are never written.** This version only reads them.

Every answer is labelled "not verified", because it is not. The app can check that a source was delivered, not that the model understood it.

## Requirements

- Windows 10 or 11. The core is plain .NET and avoids Windows-only code, but Linux and macOS are untested.
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Claude Code](https://code.claude.com/docs) installed as `claude` and signed in (tested with version 2.1.168). The app uses that login and your plan's usage. It never asks for an API key.

## Try it

```powershell
git clone https://github.com/lead21pc/worldbuilding-engine
cd worldbuilding-engine
dotnet run --project src/Fth.Desktop -c Release
```

Choose the folder `examples/sample-lore`, agree to send lore to the model, and ask in Vietnamese, for example: *Hội đồng Muối có quyền đóng Cổng Triều không?* ("May the Salt Council close the Tide Gate?")

## What leaves your computer

Your question, the conversation, and every lore file and control the model asks for are sent to Anthropic through Claude Code, under the terms of your account. Nothing is sent before you agree in the app. The app has no telemetry and no server.

Claude Code runs without tools, MCP servers, project settings or saved sessions, in an empty folder. API keys in your environment are not passed to it.

Conversations are stored unencrypted in `.feather-core` in your home folder.

## Bring your own lore

This is the rough part. The app grew out of one private setting and still expects that setting's file layout. Copy `examples/sample-lore` and edit it.

| File | Needed | Purpose |
|---|---|---|
| `00_AETHERFIRE_CONSOLIDATION_INDEX.md` | yes | Index. The table between the two marker comments lists every module |
| `92_OPEN_ISSUES_CURRENT.md` | yes | What is not decided yet. The `FTH92` comments are structure; keep them |
| your modules | yes | One subject per file, with an ID such as `AFM-001` and the header lines shown in the sample |
| `91_RECONCILIATION_RECORD.md` | when requested | How contradictions were settled |
| `90_DESIGN_HISTORY_AND_RECONSIDERATIONS.md`, `93_SUPERSEDED_IDEAS.md` | when requested | Old ideas. Read only if you tick the box for that turn |

File names and the `AFM-` prefix are fixed for now. Files must be UTF-8. A module can name others it depends on with `MODULE_REQUIRES`.

## Known limits

- One provider: Claude, through Claude Code.
- About 320 KB of context per conversation, which is roughly 160,000 tokens of Vietnamese text. When it is full, the app stops and says so; it does not summarize silently.
- No lore editing, no import from other tools, no search.
- Smaller models follow the protocol less reliably. See [model results](docs/model-results.md).

## Development

```powershell
$env:FTH_TEST_TEMP = Join-Path $env:TEMP 'worldbuilding-engine-tests'
dotnet run --project tests/Fth.Core.Tests -c Release
dotnet run --project tests/Fth.Desktop.Tests -c Release
```

These tests use synthetic lore and a fake model. `dotnet run --project tests/Fth.Core.Tests -c Release -- --live claude-opus-5-6 N03` runs a case on the real model and uses your plan.

The code is in `src/Fth.Core` (state, sources, model loop) and `src/Fth.Desktop` (Avalonia window). `FTH` stands for Feather Core Project, the setting it was built for. 

Want to help, or adapt it to your own world? Start with [CONTRIBUTING.md](CONTRIBUTING.md). Changing a reasoning check means editing one Markdown file.

## License

[AGPL-3.0-only](LICENSE). If you change this program and let others use it over a network, you must offer them your source. Your lore stays yours. This project is not affiliated with Anthropic.
