<p align="center">
  <a href="README.md" title="简体中文"><img src="assets/lang/zh.svg" alt="简体中文"></a>
  <a href="#fusion--free-and-open-source-game-translator-for-windows" title="Back to top"><img src="assets/lang/en-active.svg" alt="English (current language)"></a>
</p>

# Fusion · Free and open-source game translator for Windows

<p align="center">
  <a href="https://discord.gg/vZXQ5SYyQW"><img src="assets/discord-en.svg" alt="Join Fusion on Discord" width="274" height="48"></a>
  <a href="#qq-group"><img src="assets/qq-en.svg" alt="QQ group 1137099139" width="246" height="48"></a>
</p>

Translate dialogue before you play, or let Fusion translate it inside a supported game. New lines on screen get priority. For text in an image, select the part you want to read. **You can also [preview pronoun changes](#character-gender-and-pronouns) before updating a character’s lines.**

![A New Year’s invitation changes from Japanese to English](assets/v1.12.0/lantern-en.gif)

**[Windows x64 · ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.zip)** · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.7z) · [Source](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0-Source.zip) · [Release notes](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.12.0) · [1.3 multilingual video](https://youtu.be/U2oFn84pZU8)

Fusion 1.12.0 · Stable. The demos use original scenes, sample translations and cropped Fusion controls. Timing is condensed.

## Character gender and pronouns

The Japanese line 「アキは切符を落とした。」 doesn’t tell you whether Aki dropped **his** ticket or **her** ticket. In Polish, even “I saw the train” changes with the speaker’s gender — **Widziałem** pociąg or **Widziałam** pociąg.

![After you change Aki’s gender, the saved line stays in place until you retranslate. Two lines then change from his to her.](assets/fusion-gender-en.gif)

- **Give the model context.** Open **Game details → Character gender**. A manual choice applies across target languages, even with automatic detection off. Use **Set as protagonist** to help with first-person lines that have no speaker label.
- **Compare before saving.** Choose **Try this character (no save)** to compare two gender settings side by side. Saved translations stay intact. A paid provider may charge when you press **Start test**.
- **Update only the affected lines.** After choosing a gender, select **Retranslate with the new gender**. Fusion keeps your manual edits.

**Upgrading from 1.5.3?** Back up `data` and `译文` before opening **Fusion.exe** in a fresh directory. [Read the upgrade guide](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.12.0#user-content-upgrade-en)

## Start playing

1. Extract the ZIP or 7z archive to a new folder and run **Fusion.exe**. If you are upgrading, [back up your data first](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.12.0#user-content-upgrade-en).
2. Connect your own API or a running local model in **Settings → Translation profiles → Connection**. Choose your target language under Translation preferences and save. **Google Translate and Bing are temporarily unavailable in Fusion.**
3. Drag the game executable into the library. Open its translation page and choose **Translate & launch** if available. You can also prepare dialogue first.

## How Fusion handles dialogue

When Yingxue says “It’s starting to snow,” Fusion prioritizes that line. As you read, it prepares “Look, the last train is here!” For a branching scene, Fusion can wait for your choice.

![Prioritize the current line and prepare the next one](assets/v1.12.0/priority-en.gif)

Support includes Ren’Py, RPG Maker, Unity, Unreal Engine, Godot, GameMaker, WOLF RPG Editor and other engines. Features depend on each game. If text is baked into a sign or menu, try screenshot translation.

## Make it your own

Set a different translation profile for each game. Choose prompts, combine glossaries and preview a name change before updating dialogue. **Per-game terms take priority over glossary packs.** You can also export a translation and share it with another player.

Choose from 11 languages independently for the app and the game, including Brazilian Portuguese. Keep your games, notes, screenshots and saved translations in one library.

Online services receive the text you send. Check your provider’s usage limits and prices. Local translation needs a running compatible model server.

## Fusion 1.12.0 in action

**Game updated? Keep your translations.** Rescan with the same source language and select **Translate new lines only**. The example keeps eight translations and prepares just three new lines.

<details>
<summary>Translate new lines after an update</summary>

![Translate new lines after an update](assets/v1.12.0/new-lines-en.gif)

</details>

<details>
<summary>Switch the app and game to Brazilian Portuguese independently</summary>

Set the game target in **Translation preferences**. To change the app, choose Português (Brasil) under **Settings → General → Interface language**. Save each choice separately.

![Switch the app and game to Brazilian Portuguese independently](assets/v1.12.0/portuguese-en.gif)

</details>

<details>
<summary>Find a missed prompt by its original text and translate it</summary>

![Find a missed prompt by its original text and translate it](assets/v1.12.0/find-en.gif)

</details>

<details>
<summary>Review inconsistent names and save a manual correction</summary>

![Review inconsistent names and save a manual correction](assets/v1.12.0/review-en.gif)

</details>

<details>
<summary>Enable a custom glossary and see a racing menu in Brazilian Portuguese</summary>

![Enable a custom glossary and see a racing menu in Brazilian Portuguese](assets/v1.12.0/glossary-en.gif)

The English demo uses a custom four-entry example. [English → Português (Brasil) · JSON](assets/v1.12.0/Race-menus-en-pt-BR.json)

</details>

<details>
<summary>Find moved games, link new versions and restore cards</summary>

![Find moved games, link new versions and restore cards](assets/v1.12.0/library-en.gif)

</details>

<details>
<summary>Compare lift, tilt and three animated borders</summary>

![Compare lift, tilt and three animated borders](assets/v1.12.0/covers-en.gif)

</details>

## Everyday tasks

<details>
<summary>Import a game</summary>

![Import a game](assets/fusion-import-en.gif)

</details>

<details>
<summary>Translate & launch or start a supported game through Steam</summary>

![Translate & launch or start a supported game through Steam](assets/v1.12.0/steam-en.gif)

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
<summary>Connect your own API or a local model</summary>

![Find Connection under Translation profiles](assets/v1.12.0/connection-en.gif)

Open **Settings → Translation profiles → Connection**. Enter the service address and credentials, then select a model. For a local model, start a compatible service first. Save the profile and start translation.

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
<summary>From Fusion 1.3 · Dialogue and menus</summary>

![Fusion switches a Japanese scene to English, including the dialogue and menu](assets/fusion-cover-en.gif)

</details>

## Features carried over from 1.5.3

- **Launch through Steam.** Supported installations get a separate button. Local launch options remain available, even if Steam and the library are on different drives.
- **Fewer missing lines.** Fixed cases where short dialogue was skipped or one rejected line held up others. Switch providers during play.
- **Compare glossaries.** Check conflicts and priorities locally. Two optional packs translate 485 English and 310 Japanese interface labels into simplified Chinese.
- **Relocate games in batches.** Reconnect an update to an existing entry to keep its cover, settings and matching translations. Move game saves separately.

## Upgrade to 1.12.0

1. **New users**　Choose [ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.zip) or [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.7z), extract everything to a new writable folder and run **Fusion.exe** at the top level. The source archive is for developers.
2. **Upgrading from 1.5.3**　Check your actual data location in the old app. Close the game and Fusion, then back up the old installation, especially `data` and `译文`. Before starting the new version, copy the **contents** of your old data folder into the new `data`. Avoid `data/data`. If you have a separate `译文` folder, copy it intact next to `data` and `Fusion.exe`. Keep the old program intact and leave its `data-location.json` behind.
3. The first launch organizes files by game. Large libraries may take a while. Unmatched files stay in place or in `data/exports`. Check your library, covers, translations and settings. Keep your backup for rollback and never run both versions against the same data. **Back up game saves separately. Fusion does not migrate them.**

[**Browse 1.12.0 source**](https://github.com/zsbnt571/Game-AI-Translator/tree/release/v1.12.0) · [SHA-256](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/SHA256SUMS.txt)

**After selecting Polish, never open the same data with 1.2 Beta or an earlier build.** Older builds treat Polish as Chinese and can mix translations. To roll back, use a separate backup from before the upgrade.

[Full release notes and upgrade instructions](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.12.0/RELEASE-NOTES-1.12.0.md) · [Build](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.12.0/BUILD.en.md) · [License](https://github.com/zsbnt571/Game-AI-Translator/blob/main/LICENSE)

## Known limitations

- Both Windows archives include the component for live in-game translation in KiriKiri 2 / Z and Artemis. Extract Fusion and try it in a compatible game. No separate download or setup is needed. Support is experimental. Fusion may read a line without displaying its translation in the original dialogue box. Choices, prompts and repeat launches can behave differently.

- AI tools are unavailable. Game editing is experimental. Back up saves before using it.
- Some Unity Mono games may report an error on exit. We saw no damage to saved translations or game saves in testing. Save before quitting. Unsaved progress is at risk.
- Some text drawn on images in WOLF RPG cannot be translated. A help box may have to wait for the game to redraw it.
- Engine detection does not guarantee coverage of every screen. Fonts, image text, protected resources and custom rendering can limit what appears.

<a name="qq-group"></a>

Join us on [Discord](https://discord.gg/vZXQ5SYyQW) or in QQ group `1137099139` to share translation settings, report compatibility issues, or suggest improvements.

---

<p align="center">
  <a href="README.md" title="简体中文"><img src="assets/lang/zh.svg" alt="简体中文"></a>
  <a href="#fusion--free-and-open-source-game-translator-for-windows" title="Back to top"><img src="assets/lang/en-active.svg" alt="English (current language)"></a>
</p>
