# Fusion 1.12.0 · Windows x64

[**下载 Windows x64 程序包（ZIP）**](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.zip) · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.7z) · [升级前必读](#user-content-upgrade-zh) · [English release notes](#user-content-english) · [Upgrade guide](#user-content-upgrade-en)

## 简体中文

**程序包已更新。** Windows 便携包已包含吉里吉里（KiriKiri 2 / Z）和 Artemis 的实时内嵌组件。完整解压 Fusion 后即可在支持的游戏中尝试，无需另装工具或手动解压组件。如果你之前下载的 1.12.0 提示缺少组件，请重新下载本页的 ZIP 或 7z。

**游戏更新了，还得把几万句对白重新翻一遍吗？** 从公开版 1.5.3 升级到 1.12.0 后，保持原文语言不变，重新读取游戏，再选「只预译新增」。比如动图里原先有 8 句，新版多了 3 句。原来的 8 句和你手动改过的译文都能留下，这次只准备新增的 3 句。

![更新后重新扫描，保留已有的八句，只翻新出现的三句](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/new-lines-zh.gif)

这次还加了巴西葡萄牙语。软件界面可以继续用英文，游戏里的对白则翻成葡萄牙语。感谢提出这个需求的朋友，元旦快乐！

**开始前请留意**　Fusion 内置的谷歌翻译和必应翻译目前暂不可用。建议在「设置 → 翻译方案 → 连接」配置自己的翻译 API，或使用已启动的兼容本地模型。在线翻译会将待译内容发送给服务商，可能产生费用。

### 追剧情时，先翻正在看的这句话

- **连点几次，对白跟不上。** 当前画面里能读到的文字优先处理。剧情顺序明确时，Fusion 会提前准备后面的句子。遇到选项和跳转时，会缩小预读范围。使用本地模型时，也尽量让当前对白先于后台任务。
- **大部分都翻好了，偏偏有一条提示还是原文。** 在原文列表里搜这句话，选中后单独翻译。游戏中刚出现、离线没读到的内容，可以趁本次会话还在，从「还没翻的」里找。[看补译动图](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/find-zh.gif)
- **同一个人出现了两种译名。** 在「译文与术语」的待处理列表对照原文和译文，确认后再改。缺句、疑似错行、数字或变量缺失也会提示。打开列表不会自动花费 API 额度。反复失败的句子会暂停自动重试，改好术语或更换方案后可再试。[看校对动图](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/review-zh.gif)
- **想减少重复请求。** 改进批量预译、上下文复用和缺项重试。遇到服务限流、额度不足或身份验证失败时，按提示处理。实际用量取决于模型、游戏文本、缓存与重试次数。

### 新增巴西葡萄牙语，界面和游戏可以分开选

界面和翻译目标现有 11 种语言。例如保留英文界面，只让日文对白显示为巴西葡萄牙语。

- **游戏译文**　进入「设置 → 翻译方案 → 翻译内容」，选好原文语言，把目标语言设为「葡萄牙语（巴西）」，点「保存翻译内容」。
- **软件界面**　进入「设置 → 软件通用 → 界面语言」，选择 Português (Brasil)，点「保存设置」。多种界面语言也补上了此前只显示中文的部分选项和提示。
- **常用菜单**　在「翻译内容 → 选择词库」启用合适的词库，应用选择后保存。完整匹配的按钮可以直接用本地译文。游戏专属术语仍然优先。[看菜单从设置到生效的过程](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/glossary-zh.gif)

### 换硬盘、换版本，或者误删了游戏卡片

每款游戏的封面、设置和译文集中在 `data/games` 下各自的资料夹里，游戏详情页可以直接打开。换了盘符，可以批量找回路径。下载同一款游戏的新版时，确认后接回原卡片。归属不明确时会保留两份记录。误移除的卡片可从「存储管理 → 回收站」恢复。[看演示](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/library-zh.gif)

大游戏库滚动和拖框多选时，减少重复绘制。快速来回翻页时，过期的封面加载结果会被丢弃。到「设置 → 外观」可以试试放大上浮、跟随鼠标倾斜，也可以给不同游戏单独挑边框。[看三种边框同时运行](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/covers-zh.gif)

### 哪些游戏可以试

- 继续改进 Ren’Py、RPG Maker、Unity、Unreal Engine、Godot、GameMaker、WOLF RPG Editor 等引擎的对白、菜单和任务提示。扩展了部分 GDevelop、Electron、NW.js、TyranoScript 游戏及外置语言表的读取。支持的 Steam 游戏仍可从详情页点「Steam 翻译启动」。
- 部分 Unity Mono 游戏可在「离线预译」里尝试静态菜单补丁。请先关闭游戏，预留磁盘空间，退出后核实还原情况。动态对白、图片文字和字体缺字仍可能影响结果。
- **吉里吉里（KiriKiri 2 / Z）与 Artemis**　这项功能仍在测试。部分游戏能读出对白，但原对话框、选项或确认框可能不显示译文，再次启动时的表现也可能不同。内含未经修改的 [LunaTranslator v12.1.4.12](https://github.com/HIllya51/LunaTranslator/releases/tag/v12.1.4.12)。[对应源码与许可](https://github.com/HIllya51/LunaTranslator/tree/0266c8402cce6ea6d7e51d0398fb1cd1ddf9177b)也随包附在 `app/licenses/LunaTranslator/`。

<a name="upgrade-zh"></a>

### 下载和升级

1. **首次使用**　[ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.zip) 和 [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.7z) 选一个即可。完整解压到新的可写目录，双击根目录的 **Fusion.exe**。源码包用于开发。
2. **从 1.5.3 升级**　先在旧版确认实际数据位置，退出游戏和 Fusion，完整备份旧目录，尤其是 `data` 和 `译文`。首次打开新版前，把旧数据目录的**内容**复制到新版 `data`，避免套成 `data/data`。旧版如果有独立的 `译文`，把整个文件夹复制到新版 `Fusion.exe` 旁，与 `data` 同级。请勿覆盖旧程序，也不要复制旧版 `data-location.json`。
3. 首次启动会按游戏整理资料，大库需要一点时间。无法确定归属的文件会留在原处或 `data/exports`。确认游戏库、封面、译文和设置正常后，仍建议保留旧备份。不要让两个版本同时写入一份数据。回退时请使用原备份。**游戏自身存档请单独备份，Fusion 不会替你迁移存档。**

---

<a name="english"></a>

## English

**Updated Windows packages.** Both Windows archives include the component for live in-game translation in KiriKiri 2 / Z and Artemis. Extract Fusion and try it in a compatible game. No separate download or setup is needed. If an earlier 1.12.0 download reports a missing component, download the ZIP or 7z again from this page.

**A game you’ve already translated just got an update. Do you have to translate the whole thing again?** Keep the source language the same, rescan the game, then choose **Translate new lines only**. In the demo, Fusion keeps eight translations and picks up just three new lines. Your manual edits stay in place. [Watch the rescan](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/new-lines-en.gif)

### Brazilian Portuguese for both the game and the app

Someone asked if they could play in Brazilian Portuguese even when the game didn’t offer it. Now you can. Keep Fusion in English, switch the game to Portuguese, or change both. There are 11 languages to choose from. Thanks for the suggestion, and Happy New Year!

![One line of Japanese dialogue in English and Brazilian Portuguese, followed by an interface change](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/portuguese-en.gif)

- **For the game**, open Settings → Translation profiles → Translation preferences. Pick the source language, set Target language to Portuguese (Brazil) and click Save preferences.
- **For the app**, open Settings → General → Interface language. Choose Português (Brasil) and click Save settings. Several other interface languages now cover controls and messages that used to appear only in Chinese.
- **For recurring menus**, open Choose glossaries under Translation preferences. Enable a matching glossary, apply the selection and save. Exact matches can use local translations. Per-game terms take priority. [Watch four menu labels change](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/glossary-en.gif) · [Get the custom example glossary](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/Race-menus-en-pt-BR.json)

**Translation setup**　Google Translate and Bing are temporarily unavailable in Fusion. We recommend connecting your own translation API under Settings → Translation profiles → Connection. You can also start a compatible local model. Online providers receive the text you send and may charge for usage.

### Keep up with dialogue and fix missed lines

- **Clicking through dialogue quickly?** The line you’re reading gets priority over background work, including when using a local model. Fusion looks ahead when the order is clear and narrows the search at choices and jumps.
- **One prompt is still untranslated?** Search for the original text, select the line and translate it. If a line appeared only during gameplay, check the untranslated list before ending that session. [Watch a missed prompt get translated](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/find-en.gif)
- **Two spellings for the same name?** Compare the original and translation under Translations & terms. It also flags missing lines, possible mismatches, missing variables and changed numbers. Opening the list costs no API calls. [Watch a manual correction](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/review-en.gif)
- Batch translation reuses earlier work and retries missing replies. Persistent errors pause automatic retries. You can correct a term, switch profiles and try again. Costs depend on the model, text, cache and retries.

### Keep your library when games move

Each game has its own folder under `data/games` for covers, settings and translations. Open it directly from the game page. After a drive change, locate multiple games at once. Link an updated copy to its original entry after checking the match. Uncertain matches stay separate. Restore removed cards from the Recycle Bin in Storage manager. [Watch the library demo](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/library-en.gif)

Scrolling and selecting multiple cards now reuse more of the existing view. Old cover requests are discarded when you scroll back. Under Settings → Appearance, choose how covers lift or tilt and assign different borders to individual games. [Compare three animated borders](https://raw.githubusercontent.com/zsbnt571/Game-AI-Translator/main/assets/v1.12.0/covers-en.gif)

### Game support

- This release improves dialogue, menus and prompts in games built with Ren’Py, RPG Maker, Unity, Unreal Engine, Godot, GameMaker, WOLF RPG Editor and others. More GDevelop, Electron, NW.js and TyranoScript resources and external language tables can be read. Supported Steam titles still offer **Translate via Steam**.
- Some Unity Mono games offer a static menu patch under offline pretranslation. Close the game first, allow enough disk space and check that files were restored after exiting. Dynamic dialogue, images and missing font glyphs can still limit results.
- **KiriKiri 2 / Z and Artemis**　Support is experimental. Fusion may read a line without displaying its translation in the original dialogue box. Choices, prompts and repeat launches can behave differently. The unmodified [LunaTranslator v12.1.4.12](https://github.com/HIllya51/LunaTranslator/releases/tag/v12.1.4.12) is included. Its [corresponding source and license](https://github.com/HIllya51/LunaTranslator/tree/0266c8402cce6ea6d7e51d0398fb1cd1ddf9177b) are also in `app/licenses/LunaTranslator/`.

<a name="upgrade-en"></a>

### Download and upgrade

1. **New users**　Choose [ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.zip) or [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.7z), extract everything to a new writable folder and run **Fusion.exe** at the top level. The source archive is for developers.
2. **Upgrading from 1.5.3**　Check your actual data location in the old app. Close the game and Fusion, then back up the old installation, especially `data` and `译文`. Before starting the new version, copy the **contents** of your old data folder into the new `data`. Avoid `data/data`. If you have a separate `译文` folder, copy it intact next to `data` and `Fusion.exe`. Keep the old program intact and leave its `data-location.json` behind.
3. The first launch organizes files by game. Large libraries may take a while. Unmatched files stay in place or in `data/exports`. Check your library, covers, translations and settings. Keep your backup for rollback and never run both versions against the same data. **Back up game saves separately. Fusion does not migrate them.**

The GIFs use recorded Fusion controls, an example library and original scenes with sample translations. Timing is condensed. / 动图采用 Fusion 实录、示例库和原创游戏场景，操作过程经过剪辑。

[源码 / Source](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0-Source.zip) · [SHA-256](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/SHA256SUMS.txt) · [Discord](https://discord.gg/vZXQ5SYyQW) · QQ 群 / QQ group `1137099139`
