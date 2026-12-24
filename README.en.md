<p align="center">
  <a href="README.md" title="简体中文"><img src="assets/lang/zh.svg" alt="简体中文"></a>
  <a href="#fusion--free-and-open-source-game-translator-for-windows" title="Back to top"><img src="assets/lang/en-active.svg" alt="English (current language)"></a>
  <a href="README.ru.md" title="Русский"><img src="assets/lang/ru.svg" alt="Русский"></a>
</p>

# Fusion · Free and open-source game translator for Windows

<p align="center">
  <a href="https://discord.gg/vZXQ5SYyQW"><img src="assets/discord-en.svg" alt="Join Fusion on Discord" width="274" height="48"></a>
</p>

Translate dialogue before you play, or let Fusion translate it inside a supported game. New lines on screen get priority. For text in an image, select the part you want to read. **You can also [preview pronoun changes](#character-gender-and-pronouns) before updating a character’s lines.**

![Fusion switches a Japanese scene to English, including the dialogue and menu](assets/fusion-cover-en.gif)

**[Windows x64 · ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.zip)** · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.7z) · [Source](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3-Source.zip) · [Release notes](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.5.3) · [Multilingual video demo](https://youtu.be/U2oFn84pZU8)

Fusion 1.5.3 · Stable. The demos use original scenes, sample translations and cropped Fusion controls. Timing is condensed.

## Character gender and pronouns

The Japanese line 「アキは切符を落とした。」 doesn’t tell you whether Aki dropped **his** ticket or **her** ticket. In Polish, even “I saw the train” changes with the speaker’s gender — **Widziałem** pociąg or **Widziałam** pociąg.

![After you change Aki’s gender, the saved line stays in place until you retranslate. Two lines then change from his to her.](assets/fusion-gender-en.gif)

- **Give the model context.** Open **Game details → Character gender**. A manual choice applies across target languages, even with automatic detection off. Use **Set as protagonist** to help with first-person lines that have no speaker label.
- **Compare before saving.** Choose **Try this character (no save)** to compare two gender settings side by side. Saved translations stay intact. A paid provider may charge when you press **Start test**.
- **Update only the affected lines.** After choosing a gender, select **Retranslate with the new gender**. Fusion keeps your manual edits.

## Start playing

1. Extract the ZIP or 7z archive to a new folder and run **GameTranslator.exe**. If you are upgrading, [back up your data first](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.5.3#user-content-upgrade-en).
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

## What changed in Fusion 1.5.3

- **Launch through Steam.** Supported installations get a separate button. Local launch options remain available, even if Steam and the library are on different drives.
- **Fewer missing lines.** Fixed cases where short dialogue was skipped or one rejected line held up others. Switch providers during play.
- **Compare glossaries.** Check conflicts and priorities locally. Two optional packs translate 485 English and 310 Japanese interface labels into simplified Chinese.
- **Relocate games in batches.** Reconnect an update to an existing entry to keep its cover, settings and matching translations. Move game saves separately.

**Before upgrading, back up both `data` and `译文`.** Check the actual data location in Settings, then close Fusion and your games. Extract the new version separately. Before the first launch, copy the contents of the old data folder into the new `data` folder. If the old `译文` folder exists, copy it alongside `data` and keep its original name.

**After selecting Polish, never open the same data with 1.2 Beta or an earlier build.** Older builds treat Polish as Chinese and can mix translations. To roll back, use a separate backup from before the upgrade.

[Upgrade instructions and testing scope](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.5.3/RELEASE-NOTES-1.5.3.md) · [Build](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.5.3/BUILD.en.md) · [License](https://github.com/zsbnt571/Game-AI-Translator/blob/main/LICENSE)

## Known limitations

- AI tools are unavailable. Game editing is experimental. Back up saves before using it.
- Some Unity Mono games may report an error on exit. We saw no damage to saved translations or game saves in testing. Save before quitting. Unsaved progress is at risk.
- Some text drawn on images in WOLF RPG cannot be translated. A help box may have to wait for the game to redraw it.
- Engine detection does not guarantee coverage of every screen. Fonts, image text, protected resources and custom rendering can limit what appears.

[Join us on Discord](https://discord.gg/vZXQ5SYyQW) to share translation settings, report compatibility issues, or suggest improvements.

---

<p align="center">
  <a href="README.md" title="简体中文"><img src="assets/lang/zh.svg" alt="简体中文"></a>
  <a href="#fusion--free-and-open-source-game-translator-for-windows" title="Back to top"><img src="assets/lang/en-active.svg" alt="English (current language)"></a>
  <a href="README.ru.md" title="Русский"><img src="assets/lang/ru.svg" alt="Русский"></a>
</p>
