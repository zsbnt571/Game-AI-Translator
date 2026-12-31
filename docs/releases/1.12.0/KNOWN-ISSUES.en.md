# Fusion 1.12.0 · Usage notes

- Scanning and display depend on the version, script format and text renderer. Screenshot translation can help with images or custom UI. Steam playtime and achievements have not been verified across titles.
- KiriKiri and Artemis support is experimental. Dialogue, choices, confirmation screens and repeat launches can differ. See the [component instructions](RELEASE-NOTES-1.12.0.md).
- Save before quitting. Some Unity Mono games report errors on exit. WOLF image text can be inaccessible and some help panels need a redraw.
- Game editing is experimental. Back up saves separately. Only try it on trusted offline games where changes are permitted.
- Google Translate and Bing are temporarily unavailable in Fusion. Configure your own translation API or compatible local model. Remove private paths, account details, translations and keys before sharing diagnostics.
