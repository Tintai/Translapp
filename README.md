# Translapp

A desktop application for translating game/mod text files and EPUB books using any
OpenAI-compatible LLM API.

Built with **Avalonia 11 / .NET 10**. Single self-contained Windows executable, no installer,
no runtime to install.

---

## What it does

**Game / mod translation**

Scans a folder for `KEY,TEXT` files, translates them in batches, preserves keys and
formatting, and resumes from where it stopped if interrupted.

**Book translation (EPUB)**

Translates paragraph by paragraph, keeps inline markup (italics, bold, links) by cloning the
original elements, and writes a proper EPUB back — correct `mimetype`, updated
`dc:language`, optional title suffix.

A word cut across two paragraphs by a PDF→EPUB converter (`…Forsch-` / `ung…`) is
glued back into one paragraph before it reaches the model, so the translation never
contains half-words. A real compound such as `Nord-` / `Süd-Achse` stays split — the merge
requires a lowercase continuation.

---

## Features

| | |
|---|---|
| **11 interface languages** | Polish, English, German, French, Spanish, Italian, Russian, Ukrainian, Czech, Japanese, Chinese. Switches instantly, no restart. |
| **Source language detection** | Reads a sample of the *content* rather than trusting EPUB metadata, which often lies on PDF conversions. Warns when they disagree. |
| **Workers 1–50** | Batches distributed through a shared queue. Configured separately for games and books. Above ~10 helps only with several API keys — providers count requests per key. |
| **Reasoning disabled by default** | Thinking models (deepseek-reasoner, o1/o3, qwen) spend the token budget on hidden reasoning and return empty content. All known switches are sent. |
| **10 AI providers** | DeepSeek, OpenAI, OpenRouter, Google Gemini, Groq, Mistral, Together AI, Ollama, LM Studio, custom. Keys stored separately per provider. |
| **API error policy** | Six checkboxes: which errors stop the job, which are retried. Fatal errors save progress so you can resume. |
| **Live paragraph preview** | Follows a running job every 0.7 s — shows what is done, in progress, or failed, updating rows in place instead of repainting the table. |
| **Autoscroll** | Optional; jumps to the newest translated paragraph once per finished paragraph, so it never fights your own scrolling. |
| **Time estimate** | Remaining time, paragraphs per minute and expected finish, based on this session's own rate (a resumed book does not inherit history). |
| **Copy with translation** | `Ctrl+C`, a button or the context menu copies a paragraph together with its translation (or just one of the two). |
| **Game profiles** | A folder under `Presets/` with `profile.json` (role, rules, split settings) plus optional glossary/rules. Ships with **Star Wars: Empire at War**, reconstructed from its original pipeline. |
| **Sentence splitting** | A line over the threshold is cut into sentence groups (max 1500 chars) and packed into requests (max 4200 chars, 16 groups) — a 1811-char line is no longer truncated by the model. |
| **Translation memory** | `translapp-memory.jsonl` next to the output, keyed by file + key + source hash. A mod update costs only the changed lines; a changed text is translated again. |
| **Queue all files** | Translate every scanned file in one job instead of only the selected ones. |
| **Glossary and repair rules** | `glossary.csv` and `rules.csv`, applied to every segment. Presets discovered from a `Presets/` folder. |
| **Built-in prompts** | Six profiles, translated into the interface language (name, role, rules). Protected from deletion; duplicate to edit. |
| **Crash log** | Full stack trace of every unhandled exception, in `%APPDATA%\Translapp\crash.log`. |

---

## Requirements

- **Windows 10/11 x64** (the released build targets `win-x64`, self-contained)
- An API key from one of the supported providers, **or** a local model server
  (Ollama / LM Studio — no key needed)

Building from source additionally requires the **.NET 10 SDK**.

---

## Build from source

```bash
dotnet build Translapp.csproj -c Release
dotnet run --project Translapp.csproj
```

Self-contained Windows release:

```bash
./build.sh      # → publish/win-x64/Translapp.exe
./package.sh    # → publish/Translapp-<version>-win-x64.zip
```

Verify the whole stack without opening the GUI:

```bash
dotnet run --project Translapp.csproj -- --selftest report.txt
```

---

## Configuration

Settings live in `%APPDATA%\Translapp` and are edited through the **Settings** tab.

| File | Contents |
|---|---|
| `settings.json` | connection, languages, workers, error policy, interface language |
| `prompts.csv` | prompt profiles (`id,nazwa,tryb,rola,zasady,korekta,domyslny`) |
| `glossary.csv` | term glossary (`zrodlo,tlumaczenie,uwaga,wielkosc_liter`) |
| `rules.csv` | repair rules (`wzorzec,zamien,uwaga,regex,aktywna`) |
| `jobs/` | resume state per job |
| `logs/` | rotating log |
| `crash.log` | unhandled exception traces |

API keys are **never** written to the repository — they are stored only in `settings.json`
on your machine, separately for each provider.

---

## Architecture

```
Core/
  AppInfo.cs           paths, atomic JSON write
  Settings.cs          settings, 44-language catalog, providers, workers
  TranslationClient.cs OpenAI-compatible client, reasoning switches, error classification
  Provider.cs          10 built-in provider definitions
  PromptCatalog.cs     prompts.csv, six built-in profiles, per-language translations
  PromptBuilder.cs     builds the system prompt from source/target language
  LanguageDetect.cs    source language detection from text
  CrashLog.cs          unhandled exception capture
  Books/               EPUB read/write, block queue, inline markup, PUA repair
  Game/                file scanning, line-level translation
Views/
  GameView, BookView, GlossaryView, SettingsView
  LinePreviewWindow, PromptEditorWindow
T.cs                   11-language UI strings
TF.cs                  format-aware translation for interpolated messages
L10n.cs                control registry so language changes need no rebuild
```

### Two things worth knowing

**Translation has three matching levels.** `T.S()` first tries the full key (labels), then the
longest matching *prefix* (`"Glossary: 12 terms from C:\..."` → key `"Glossary:"`), and
`TF.Format()` handles patterns with placeholders in the middle. Without levels 2 and 3, every
message with an inserted value was untranslatable — the finished string never matched a key.

**Language changes do not rebuild the layout.** View fields (TextBox, ListBox, buttons) are
shared instances; rebuilding would add the same control to a new parent and Avalonia throws
*"The Control already has a parent"*. Instead `L10n` registers each control with its source
key and only the texts are replaced.

---

## Code signing

The release executable is not code-signed. Windows SmartScreen may ask for confirmation
the first time it runs — choose "More info" → "Run anyway".

---

## License

Not specified yet. Add a `LICENSE` file before distributing.
