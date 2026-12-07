# Game AI Translator · Fusion

[简体中文](README.md) | **English** | [Русский](README.ru.md)

**Translate games on Windows, with your game library, notes and everyday tools in one place.**

Fusion is an open-source game translator and library for Windows x64. Choose free Google or Bing translation, a compatible API or a local model. Supported games can display translations in the game window. Screenshot translation uses OCR to read text on screen.

Fusion also includes game notes, tags, screenshots and recording. Import a game to see its available translation modes.

**Current public version: Fusion 1.2 Beta · portable Windows x64 release**

[Download for Windows](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/Fusion-1.2.0-beta.zip) · [Release page](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.2.0-beta) · [Full release notes](docs/releases/1.2.0-beta/CUMULATIVE-CHANGES-1.2.0-beta.md#english) · [Join the Fusion Discord](https://discord.gg/2dKAa5Uyf)

## What you can do

- **Export and share translations:** save source lines, translations and the glossary in one file under Translation → Translation texts, or import another player’s edits for the same game.
- **Translate games:** read text and display translations through supported engine integrations. Compatible games can have text extracted and translated in advance, then reuse the cache at launch. The translation manager supports terminology, manual edits and selective retries.
- **Translate screenshots:** capture a screen region, recognize its text with OCR and translate it independently of an engine integration. This is separate from saving game screenshots or recording video.
- **Choose prompts and glossaries:** select a translation preset, combine glossary packs or use per-game terms. Inspect entries, create editable copies and import your own packs. Translation trials help compare wording and terminology.
- **Adjust fonts and character settings:** choose and preview fonts per game, check for missing characters and restore defaults. Where dialogue can be attributed reliably, character profiles and gender hints assist grammatical agreement in supported target languages.
- **Organize your library:** launch and manage games, browse by engine, real folder or custom category, save guides and links in formatted long notes, and filter or batch-tag your games.
- **Capture screenshots and video:** save game-window PNG screenshots and MP4 recordings, organized by game. Configure shortcuts under **Settings → Keys**; the media window does not need to be open. Recording is currently silent.
- **Try settings in the test workspace:** compare translation APIs, presets and glossary packs, inspect elapsed time and matched terms, preview fonts and dialogue layout, and run capture, engine, character and cache diagnostics. Trial results do not enter the official game cache.

## Interface preview

The prompt and glossary manager lets you inspect entries, combine packs or create your own versions.

![Fusion prompt and glossary manager](docs/images/glossaries-en.png)

*Actual 1.1.165 interface with example configuration; no personal game library, conversations or credentials are shown.*

## Download and get started

1. Download **Fusion-1.2.0-beta.zip** above, extract the entire folder to a writable location and run **GameTranslator.exe**.
2. Under **Settings → Translation profiles**, choose free Google or Bing translation. Neither requires an API key. You can also add a compatible API or a running local model, test the connection and save the profile.
3. Select the source-language scope, target language, prompt preset and optional glossary packs, and save the translation-content settings.
4. Import a game and use its available translation mode, or use screenshot translation directly. To compare results first, open a translation trial in the test workspace.

The package includes the desktop .NET, Python and OCR components, but **no large language model or API credit**. Access and charges depend on your chosen provider. Some web features require the Windows WebView2 Runtime.

For everyday use, download the application package from Releases. **Code → Download ZIP** at the top of the repository downloads source code, not a ready-to-run application.

## Latest update · 1.2.0-beta

Highlights since the public 1.1.241 release:

- **Keyless translation.** Google and Bing both support custom terms. Fusion selects free Google translation when no usable profile exists. If a service rate-limits requests, Fusion shows how long to wait. You can switch to Bing manually.
- **In-game dialogue.** In supported RPG Maker MV/MZ games, cached dialogue can appear from the first character when Fusion recognizes the full line early. A late translation can fill the page while it is still visible.
- **Names and terminology.** Preview the lines a term change would affect and keep your manual edits. After changing a character’s gender, you can retranslate just the affected lines.
- **Translation progress.** The game page shows current dialogue, upcoming lines and background work separately. Streaming APIs can deliver validated lines as they arrive, and game-wide pretranslation can process several batches at once.
- **Components and translations.** You can clear translations, or remove the translation component and keep your text. Each action has its own confirmation.
- **Smaller download and installation.** Screenshots use RapidOCR. The extracted Windows package has dropped from about 2.65 GB to 1.45 GB.

[Full changelog](docs/releases/1.2.0-beta/CUMULATIVE-CHANGES-1.2.0-beta.md#english) · [Release verification](docs/releases/1.2.0-beta/VALIDATION-1.2.0-beta.md#english) · [Previous releases](https://github.com/zsbnt571/Game-AI-Translator/releases)

## Compatibility and experimental features

The interface supports Simplified Chinese, Traditional Chinese, English, Japanese, Korean, Spanish, French, German and Russian. Interface language and translation target language are configured separately. Bundled glossary packs currently focus on English/Japanese to Simplified Chinese.

In-game display depends on the engine version and how the game draws its text. Text baked into images can be read with screenshot OCR.

AI Tools are currently unavailable in 1.2 Beta. Game modification remains experimental.

## Data storage and upgrading

Default storage is inside the software folder: general data in `data`, conversations in `AI chat`, screenshots in `data/screenshot` and recordings in `data/video`. Existing custom locations continue to follow their configuration; folder shortcuts are grouped under **Settings → Storage locations**. When you use an online service, submitted content is processed by your chosen provider.

Exit Fusion from the system tray, keep the old folder and extract the beta into a separate folder. Before first launch, copy your entire existing data directory beside the new GameTranslator.exe and name it data. Under the same Windows account, this carries over settings, translation profiles, the game library and manual edits. Windows-protected credentials may need to be entered again on a different PC or account.

## Source, building and feedback

`Source/` contains the application and engine integrations; `tools/` contains build and check tools; `docs/` holds documentation; and `licenses/` and `third-party-source/` provide dependency licenses and corresponding source. A directory's commit date reflects its last change, so not every directory needs to share the latest release date.

Developers can download [Fusion-1.2.0-beta-Source.zip](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/Fusion-1.2.0-beta-Source.zip). Follow the README inside the archive to install the .NET SDK specified in `global.json` and run the [desktop build script](tools/Build-Desktop.ps1) from the extracted folder. The desktop output is in `Build/Publish`. The matching Windows archive supplies the OCR runtime and additional tools.

Project-owned code is **GPL-3.0-only**; dependencies retain their own licenses. See the [third-party notices](THIRD_PARTY_NOTICES.md). Submit reproducible problems or suggestions through [Issues](https://github.com/zsbnt571/Game-AI-Translator/issues), including the version, steps and any necessary sanitized logs.
