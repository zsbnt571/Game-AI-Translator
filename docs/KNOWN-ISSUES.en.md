# Known limitations in Fusion 1.1.245

- For typewriter text without an end signal, a pause is used to detect completion. A long pause within a sentence can trigger an additional live request.
- Custom dialogue requires identifiable text and drawing coordinates. Shared prefixes may require more characters to select a translation. Older components, complex control codes and redraws across frames still require in-game verification.
- Pretranslation progress covers text that Fusion has found. Generated text, custom controls and some plugins can expose a line only when the game draws it. Typewriter effects, scene changes and reused controls may briefly show the original.
- Switching translation during play requires a compatible connection. A game started externally or still using an older component may need to be restarted.
- Character and gender assistance applies to English, Spanish, French, German and Russian targets. Enable this option to use a manually assigned gender in translation. Available evidence depends on the engine, the dialogue context and the speaker information supplied by the game.
- Font substitution and restoration depend on the game. Legacy Unity text systems, complex shaping and some glyphs have limited support. The legacy Unity IL2CPP component uses .NET 6.0.7.
- Ren’Py replay screens, dynamic Unity dialogue, consecutive WOLF edits and map changes, and speed after skipping an animation require verification for each game build. Game modification remains experimental.
- Multiline dialogue, selection across the library shelf and narrow-window layouts were checked through offline replay or offscreen rendering. Final output from plugins that draw lines separately and frame intervals on a physical display still need testing in play.

When reporting a problem, include the Fusion and engine versions, interface language, translation target, original line and steps to reproduce it.
- Free Google and Bing translation use public web services. They may throttle requests or become unavailable. For predictable access, select your own API profile.
- If the window stops refreshing or turns black, close Fusion and double-click `用软件绘制启动.cmd` in the program folder (equivalent to `GameTranslator.exe --software-rendering`). Software rendering may be slower.
