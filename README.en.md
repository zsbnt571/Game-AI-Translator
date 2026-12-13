# Game AI Translator · Fusion 1.3

[简体中文](README.md) · [English](README.en.md) · [Русский](README.ru.md)

[Windows x64 · ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0.zip) · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0.7z) · [Source](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0-Source.zip)

Current release · Fusion 1.3 · Stable

Fusion is a Windows game library with in-game translation and screenshot OCR.

## Get started

1. Extract either Windows package to a new directory. Run `GameTranslator.exe`.
2. Choose the interface language, configure a translation profile and select the target language. Review costs and data handling before using an online service.
3. Add a game and check supported features, or start with a screenshot.

- **Interface** — The redesigned library and settings are now standard. Switch between covers and lists, or search from the settings sidebar.
- **Languages** — Choose Polish independently for the interface and the translation target. A Polish system locale is recognized on first launch.
- **Characters** — After changing a character’s gender, retranslate just the relevant lines. Try a translation first without overwriting saved text. Paid providers can still charge for previews.
- **Game text** — Improved handling of words mixed with numbers. Unreal interaction prompts can detect an action beside a name that is already translated. Unity offline translation reads more dialogue fields. WOLF RPG handles some one-line hints with trailing blank rows.

**After selecting Polish, never open the same data with 1.2 Beta or an earlier build.** Older builds treat Polish as Chinese and can mix translations. To roll back, use a separate backup from before the upgrade.

[Upgrade instructions and testing scope](docs/releases/1.3.0/RELEASE-NOTES-1.3.0.md) · [Build](docs/releases/1.3.0/BUILD.en.md) · [License](LICENSE)

## Known limitations

- AI tools are unavailable. Game editing is experimental. Back up saves before using it.
- Some Unity Mono games, including older builds of TaffyTales, may report an error on exit. We saw no damage to saved translations or game saves in testing. Save before quitting. Unsaved progress is at risk.
- Some text drawn on images in WOLF RPG cannot be translated. A help box may have to wait for the game to redraw it.
- Engine detection does not guarantee coverage of every screen. Fonts, image text, protected resources and custom rendering can limit what appears.
