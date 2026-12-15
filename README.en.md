# Fusion · Free and open-source game translator for Windows

[简体中文](README.md) · [English](README.en.md) · [Русский](README.ru.md)

Translate dialogue before you play, or let Fusion translate it inside a supported game. New lines on screen get priority. For text in an image, select the part you want to read.

![Fusion switches a Japanese scene to English, including the dialogue and menu](assets/fusion-cover-en.gif)

**[Windows x64 · ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0.zip)** · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0.7z) · [Source](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0-Source.zip) · [Release notes](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.3.0) · [Video demo](https://youtu.be/R-d78IMemcA)

Fusion 1.3.0 · Stable. The demos use original scenes, sample translations and cropped Fusion controls. Timing is condensed.

## Start playing

1. Extract the ZIP or 7z archive to a new folder and run **GameTranslator.exe**. If you are upgrading, [back up your data first](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.3.0#user-content-upgrade-en).
2. Choose your target language. Google Translate and Bing work without an API key. You can also set up your own API or a local model in **Settings → Translation profiles**.
3. Drag the game executable into the library. Open its translation page and choose **Translate & launch** if available. You can also prepare dialogue first.

## How Fusion handles dialogue

At the station, the destination is already in the script. Fusion can translate it ahead of time. The warning about a dropped ticket only appears while playing. If the integration can read it, Fusion translates that line as it appears.

![Saved station dialogue followed by a new line translated during play](assets/fusion-overview-en.gif)

Support includes Ren’Py, RPG Maker, Unity, Unreal Engine, Godot, GameMaker, WOLF RPG Editor and other engines. Features depend on each game. If text is baked into a sign or menu, try screenshot translation.

## Make it your own

Set a different translation profile for each game. Choose prompts, combine glossaries and preview a name change before updating dialogue. **Per-game terms take priority over glossary packs.** You can also export a translation and share it with another player.

The interface and translation target can use different languages. Keep your games, notes, screenshots and saved translations in one library.

Online services receive the text you send. Free services may limit requests. Paid providers set their own prices. Local translation needs a running compatible model server.

## See it in action

<details>
<summary>Import a game</summary>

![Import a game](assets/fusion-import-en.gif)

</details>

<details>
<summary>Translate & launch, then read a new line in game</summary>

![Translate & launch, then read a new line in game](assets/fusion-launch-en.gif)

</details>

<details>
<summary>Prepare dialogue and reuse it in game</summary>

![Prepare dialogue and reuse it in game](assets/fusion-prepare-en.gif)

</details>

<details>
<summary>Translate part of a screenshot</summary>

![Translate part of a screenshot](assets/fusion-ocr-en.gif)

</details>

<details>
<summary>Choose a free service, your own API or a local model</summary>

![Choose a free service, your own API or a local model](assets/fusion-models-en.gif)

</details>

<details>
<summary>Preview a per-game name change</summary>

![Preview a per-game name change](assets/fusion-terms-en.gif)

</details>

<details>
<summary>Use multiple glossaries together</summary>

![Use multiple glossaries together](assets/fusion-packs-en.gif)

</details>

<details>
<summary>Choose the interface and target languages separately</summary>

![Choose the interface and target languages separately](assets/fusion-languages-en.gif)

</details>

## What changed in 1.3 and how to upgrade

- **Interface** — The redesigned library and settings are now standard. Switch between covers and lists, or search from the settings sidebar.
- **Languages** — Choose Polish independently for the interface and the translation target. A Polish system locale is recognized on first launch.
- **Characters** — After changing a character’s gender, retranslate just the relevant lines. Try a translation first without overwriting saved text. Paid providers can still charge for previews.
- **Game text** — Improved handling of words mixed with numbers. Unreal interaction prompts can detect an action beside a name that is already translated. Unity offline translation reads more dialogue fields. WOLF RPG handles some one-line hints with trailing blank rows.

**After selecting Polish, never open the same data with 1.2 Beta or an earlier build.** Older builds treat Polish as Chinese and can mix translations. To roll back, use a separate backup from before the upgrade.

[Upgrade instructions and testing scope](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.3.0/RELEASE-NOTES-1.3.0.md) · [Build](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.3.0/BUILD.en.md) · [License](https://github.com/zsbnt571/Game-AI-Translator/blob/main/LICENSE)

## Known limitations

- AI tools are unavailable. Game editing is experimental. Back up saves before using it.
- Some Unity Mono games may report an error on exit. We saw no damage to saved translations or game saves in testing. Save before quitting. Unsaved progress is at risk.
- Some text drawn on images in WOLF RPG cannot be translated. A help box may have to wait for the game to redraw it.
- Engine detection does not guarantee coverage of every screen. Fonts, image text, protected resources and custom rendering can limit what appears.
