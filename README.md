# Revise

A native Windows app for A level revision. Students work through papers and topic questions, type properly typeset maths, get marks after each question and see what to practise next. It works fully offline. An optional Supabase project adds accounts, sync and AI marking.

This repository has **no exam papers in it**, and the public version of the app starts empty. Papers you import stay on your own PC. The app never includes made-up questions as resources.

## Use the app

Run `ReviseALevel-win-Setup.exe`, or unzip `ReviseALevel-win-Portable.zip` and open `Revise.exe`. Nothing else needs installing. Choose **Continue offline** to start straight away.

Windows may warn that the publisher is unknown, because the installer isn't signed yet. See [docs/releasing.md](docs/releasing.md).

## What's here

| Folder | Contents |
| --- | --- |
| `src/Revision.Core` | Maths engine, question format, marking rules, grades, analytics, recommendations |
| `src/Revision.Data` | SQLite storage, migrations, backups, sync queue |
| `src/Revision.Services` | Marking queue, AI providers, accounts, Windows credential storage |
| `src/Revision.App` | The WPF app |
| `supabase` | Database setup, server functions, email templates, tests |
| `tools/ingestion` | Imports PDFs you have the right to use, with a review tool |
| `tools/model-gateway` | Secure front door for an AI model on your own PC |
| `tests/packs` | Made-up questions used only by the automated tests |

## Build it

You need the .NET 10 SDK. Python 3.12 is only for the import tool, and Node 24 only for the backend tests.

```powershell
dotnet test tests/Revision.Tests
dotnet test tests/Revision.UiTests
./build/pack.ps1 -Version 0.5.0
```

- The app: `artifacts/publish/Revise.exe`
- Installer, portable zip and update files: `artifacts/release/`
- `./build/pack.ps1 -Version 0.5.0 -Private` also builds in your own imported papers, for your PC only: `artifacts/private/`

`artifacts/screens` has screenshots taken by the UI tests.

## Set up accounts and sync

Follow [docs/supabase.md](docs/supabase.md). In short: paste `supabase/setup.sql` into the SQL editor, then put your project URL and publishable key in `appsettings.json`.

## Import papers

See [docs/importing.md](docs/importing.md). Imported packs are saved in `local-packs`, which Git ignores.

## Marking and AI

- **Always on:** multiple choice, numbers, exact answers and maths expressions are marked by fixed rules on your PC.
- **Self-marking:** tick off the mark scheme's points. This needs no AI at all.
- **AI, optional:** Gemini, a model on your PC, or the AI that comes with an account. Totals and grades are always worked out in code, never by AI.
- **Gemini:** choose **Google Gemini, with my own key** in Settings and paste a key from [Google AI Studio](https://aistudio.google.com/). Windows stores the key on that PC. It's never synced, backed up or put in this repository. Accounts can use Gemini without a key of their own. Google's [terms](https://ai.google.dev/gemini-api/terms) say everyone using it must be 18 or over, and UK apps shared with other people need the paid plan.

## More

[Verification report](docs/verification.md) · [Pack format](docs/pack-format.md) · [Releasing](docs/releasing.md) · [Dependencies and licences](docs/dependencies.md)
