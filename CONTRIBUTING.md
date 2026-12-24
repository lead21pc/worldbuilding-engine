# Contributing

Thank you for looking. One person maintains this project in their spare time, so replies may be slow.

## Ways to help

| You want to | Do this |
|---|---|
| Report a bug | Open an issue with exact steps. Reproduce it with `examples/sample-lore` |
| Improve a reasoning check | Edit one Markdown file. No C# needed. See [docs/controls.md](docs/controls.md) |
| Report a bad model answer | Open an issue with the model name, the question, the sources it needed and what was wrong |
| Fix a bug | Send a pull request with a test that fails without the fix |
| Add a feature | Open an issue first. The app stays small on purpose, and a feature needs a real problem behind it |
| Adapt it to your own world | Add [private controls](docs/controls.md#private-controls), or fork it. Both are expected uses |

**Never post private lore**, conversations or files from your `.feather-core` folder.

## Set up

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Git. Claude Code is needed only to talk to a real model, not to build or test.

Fork the repository on GitHub, then:

```powershell
git clone https://github.com/<your-name>/worldbuilding-engine
cd worldbuilding-engine
git switch -c my-change
dotnet run --project src/Fth.Desktop -c Release
```

Set `FTH_HOME` to an empty folder if you want to keep test conversations apart from your own.

## Test

```powershell
$env:FTH_TEST_TEMP = Join-Path $env:TEMP 'worldbuilding-engine-tests'
dotnet run --project tests/Fth.Core.Tests -c Release
dotnet run --project tests/Fth.Desktop.Tests -c Release
```

Both programs end with exit code 0 when everything passes. They use a fake model, cost nothing and also run on every pull request. One Linux test is skipped on Windows.

- `--only <text>` runs matching core tests, for example `--only control`.
- `FTH_TEST_PICTURES=<folder>` saves pictures of the window.
- `--live <model> <cases> <runs>` uses a real model and your plan. It is never required for a pull request.
- `tools/run_mutation_tests.py` breaks each safety rule in a copy and checks that a test notices. Run it if you change how those rules are enforced. It needs Python and `NUGET_PACKAGES` set to a folder that already holds the packages.

## Find your way

| Path | Contents |
|---|---|
| `src/Fth.Core/TaskHost*.cs` | Rules: what the model may do and when an answer is accepted |
| `src/Fth.Core/TaskStore.cs` | Saved conversations |
| `src/Fth.Core/Model/` | Claude Code process, turn loop, model instructions |
| `src/Fth.Core/Controls/` | Reasoning checks |
| `src/Fth.Desktop/` | The window. No rules belong here |
| `tests/` | Two test programs without a test framework |
| `examples/sample-lore/` | An invented setting for trying things out |

## Rules that must not weaken

- Only the user makes canon.
- Unknown is not "no", and is not permission to invent.
- Lore files are never written.
- A source is delivered whole, or the app says that it is not.
- Lore is sent to a provider only after the user agrees.

## Style

- Code, comments, controls and commit messages are in English. Source files are plain ASCII.
- Text shown in the app is Vietnamese and lives only in the two `UserText.cs` files. If you do not write Vietnamese, put English there and say so in the pull request.
- Follow `.editorconfig`. Do not add a dependency without explaining why.

## Pull requests

1. Keep one change per pull request.
2. Say what was wrong, what you changed and how you checked it.
3. Make sure that both test programs pass.

Contributions are accepted under [AGPL-3.0-only](LICENSE), the license of the project. Contributions made with AI tools are fine if you have read and tested them yourself.

## Security

Do not open a public issue for a security problem. Use **Security → Report a vulnerability** on GitHub.
