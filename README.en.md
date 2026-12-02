# Game AI Translator · Fusion

[简体中文](README.md) | **English** | [Русский](README.ru.md)

**Translate games on Windows, with your game library, notes and everyday tools in one place.**

Fusion is an open-source game translation and management application for Windows x64. Connect a compatible API or a local model service, display translations through supported engine integrations, or use screenshot OCR to translate text on screen. You can adjust prompts, terminology and fonts, while library information and conversation records are stored locally.

Alongside translation, Fusion includes a game library, rich notes, tags, screenshots, recording, and experimental AI project and Mod tools. If you only need translation, configure a translation profile and import a game; the other tools are optional.

**Current public version: 1.1.241 · Pre-release**

[Download for Windows](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/Fusion-1.1.241.zip) · [Release page](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.1.241) · [Full release notes](docs/releases/1.1.241/CUMULATIVE-CHANGES-1.1.241.md#english)

## What you can do

- **Export and share translations:** save source lines, translations and the glossary in one file under Translation → Translation texts, or import another player’s edits for the same game.
- **Translate games:** read text and display translations through supported engine integrations. Compatible games can have text extracted and translated in advance, then reuse the cache at launch. The translation manager supports terminology, manual edits and selective retries.
- **Translate screenshots:** capture a screen region, recognize its text with OCR and translate it independently of an engine integration. This is separate from saving game screenshots or recording video.
- **Choose prompts and glossaries:** select a translation preset, combine glossary packs or use per-game terms. Inspect entries, create editable copies and import your own packs. Translation trials help compare wording and terminology.
- **Adjust fonts and character settings:** choose and preview fonts per game, check for missing characters and restore defaults. Where dialogue can be attributed reliably, character profiles and gender hints assist grammatical agreement in supported target languages.
- **Organize your library:** launch and manage games, browse by engine, real folder or custom category, save guides and links in formatted long notes, and filter or batch-tag your games.
- **Capture screenshots and video:** save game-window PNG screenshots and MP4 recordings, organized by game. Configure shortcuts under **Settings → Keys**; the media window does not need to be open. Recording is currently silent.
- **Try settings in the test workspace:** compare translation APIs, presets and glossary packs, inspect elapsed time and matched terms, preview fonts and dialogue layout, and run capture, engine, character and cache diagnostics. Trial results do not enter the official game cache.
- **Use experimental AI tools:** work with Codex or OpenCode for chat, coding and project-file analysis, linking a game when needed. The workspace supports conversations, attachments, execution activity and approvals, plus supported numeric tools and text-file Mod management.

## Interface preview

The prompt and glossary manager lets you inspect entries, combine packs or create your own versions.

![Fusion prompt and glossary manager](docs/images/glossaries-en.png)

*Actual 1.1.165 interface with example configuration; no personal game library, conversations or credentials are shown.*

## Download and get started

1. Download **Fusion-1.1.241.zip** above, extract the entire folder to a writable location and run **GameTranslator.exe**.
2. Configure a compatible API or an already-running local model service under **Settings → Translation profiles**, then test the connection.
3. Select the source-language scope, target language, prompt preset and optional glossary packs, and save the translation-content settings.
4. Import a game and use its available translation mode, or use screenshot translation directly. To compare results first, open a translation trial in the test workspace.

The package includes the desktop .NET, Python and OCR components, but **no large language model or API credit**. Access and charges depend on your chosen provider. Some web features require the Windows WebView2 Runtime.

For everyday use, download the application package from Releases. **Code → Download ZIP** at the top of the repository downloads source code, not a ready-to-run application.

## Latest update · 1.1.241

Highlights since the previous public release, 1.1.165.

- **Export, import and share translations.** Open Translation → Translation texts, select a version and choose Export. The JSON file includes source lines, your corrected translations and the glossary. Another player can import it for the same game and pick up where you left off.
- **Keep translations when a game moves or updates.** Relocate a game after moving its folder. Before linking two versions, preview how many lines they can share. Matching source lines are checked against the new version’s control codes.
- **Translate before you play.** Offline pretranslation shows the line count and estimated cost. During play, on-screen dialogue takes priority. The untranslated list explains what each group is waiting for and lets you confirm the language or retry.
- **Read more dialogue and menus.** Ren’Py can read stories stored in data tables, RPG Maker MV/MZ can read text from plugin scripts, and Unreal can read Blueprint text. Each game’s translation page lists the features available for that title.
- **Review character and place names in context.** The glossary links conflicting translations to their source lines. After changing a name, you can review just the affected lines.
- **Customize game cards.** Idle, running and hovered cards can have separate borders. Cards can tilt in perspective, wheel scrolling is smooth, and animations follow the display’s refresh rate.

[Full changelog](docs/releases/1.1.241/CUMULATIVE-CHANGES-1.1.241.md#english) · [Release verification](docs/releases/1.1.241/VALIDATION-1.1.241.md#english) · [Previous releases](https://github.com/zsbnt571/Game-AI-Translator/releases)

## Compatibility and experimental features

The interface supports Simplified Chinese, Traditional Chinese, English, Japanese, Korean, Spanish, French, German and Russian. Interface language and translation target language are configured separately. Bundled glossary packs currently focus on English/Japanese to Simplified Chinese.

Game compatibility depends on the engine version and text components, not just the engine name. A successful font preview or diagnostic example does not verify rendering in the original game. Character gender assistance currently targets grammatical agreement in English, Spanish, French, German and Russian.

AI tools remain experimental. The selected permission mode determines what they can access or change, and operations may affect game files or saves; back them up before making changes. The built-in Mod manager currently handles supported standalone UTF-8 text files. Generic CE memory scanning, integrated F95 browsing, upscaling/DLSS and recording audio are not implemented.

The 1.1.241 Windows package passed a first-run write and a second-run readback with sample data. The checks sent zero translation requests. The game mini-window and game modification features are experimental.

## Data storage and upgrading

Default storage is inside the software folder: general data in `data`, conversations in `AI chat`, screenshots in `data/screenshot` and recordings in `data/video`. Existing custom locations continue to follow their configuration; folder shortcuts are grouped under **Settings → Storage locations**. When you use an online service, submitted content is processed by your chosen provider.

Before upgrading, exit Fusion through its tray menu, back up the entire old folder and extract the new package separately. Preserve your data and custom-location settings when migrating, and do not run two versions against the same data. Public packages contain no personal keys, library records or chats. Windows-protected keys may need to be entered again after moving to a different Windows account.

## Source, building and feedback

`Source/` contains the application and engine integrations; `tools/` contains build and check tools; `docs/` holds documentation; and `licenses/` and `third-party-source/` provide dependency licenses and corresponding source. A directory's commit date reflects its last change, so not every directory needs to share the latest release date.

Developers can download [Fusion-1.1.241-Source.zip](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/Fusion-1.1.241-Source.zip). Follow the README inside the archive to install the .NET SDK specified in `global.json` and run the [desktop build script](tools/Build-Desktop.ps1) from the extracted folder. The desktop output is in `Build/Publish`. The matching Windows archive supplies the OCR runtime and additional tools.

Project-owned code is **GPL-3.0-only**; dependencies retain their own licenses. See the [third-party notices](THIRD_PARTY_NOTICES.md). Submit reproducible problems or suggestions through [Issues](https://github.com/zsbnt571/Game-AI-Translator/issues), including the version, steps and any necessary sanitized logs.
