[English release notes](#english)

## Fusion 1.1.241 · 从公开版 1.1.165 到现在

从公开版 1.1.165 到现在，最重要的变化是**译文可以按游戏导出、分享，再导入 Fusion 接着翻**。你可以把自己校对过的版本交给别人，也可以从别人翻到一半的地方继续。本次另外三项重点是离线预译、关联游戏版本共用译文，以及从名称表直接核对人名冲突。

**[完整中英文更新清单](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/CUMULATIVE-CHANGES-1.1.241.md)**

### 译文导出与导入

- **把校对好的译文带走。** 打开「游戏翻译 → 译文文本」，在「当前文本」中选好版本，点「导出」。一个 Fusion JSON 文件里就有原文、对应译文和术语。同一句有手动更正时，导出的是更正后的文字。这个文件可以备份，也可以分享给玩同一款游戏的人。
- **从别人翻到的地方接着玩。** 在同一款游戏的「译文文本」里点「导入」，选择收到的 JSON。导入后，已有匹配的句子直接使用；缺的句子由当前方案翻译，写进这份文本。再导出时，新补的句子也在里面。
- **保留多份译本。** 同一款游戏可以保留不同来源的译文，随时切换。换 API 或模型后仍可继续写当前文本。默认导出文件名为「游戏名-译文默认名-语言代码.json」，方便区分游戏和语言。
- **游戏搬家和版本关联。** 换文件夹时可重新定位。新旧游戏版本可以同时保留，先预览可沿用的句数，再决定是否关联。原文匹配且通过当前版本格式检查的句子可以共用。
- **修改可以撤销。** 修改记录显示原文、更改原因和改前改后的译文，可撤销整条记录或单句。

### 离线预译、实时翻译与缺译清单

- **离线队列。** 在游戏页查看可读原文、待翻句数及预计费用，然后加入队列。扫描中断后可继续。游玩时，支持实时接入的游戏会优先翻当前画面和即将出现的对白，资源目录可以在后台继续读取。
- **游戏当前语言。** 切换游戏语言后使用对应的译文，切回原语言可继续沿用。游戏自带目标语言时，默认只补游玩中遇到的外语文字，也可以为该游戏开启整款预译。
- **还没翻的。** 按等待确认语言、模型拒绝、空结果、格式错误和主动跳过等原因列出原句，可直接确认语言或重试。其他语言、编辑器文字和代码等无需翻译的内容单独计数。
- **翻译方案。** 每个方案可以设置「被拒绝时改用」，指定同一连接的另一个模型或已有方案，后备只尝试一次。接口额度用完会暂停并保留进度，恢复额度后可继续。

### 引擎读取、游戏内显示与启动

- **Ren’Py。** 新增数据表、部分函数参数和引擎自带界面文字的读取。上色函数里的文字按整句语境翻译，保留颜色和参数。只在显示时添加的装饰可沿用原句译文。
- **RPG Maker。** MV/MZ 增加插件脚本里的剧情和菜单读取，改善自绘对话及多语言插件换字后的刷新。RGSS 修复换行、颜色等控制码吞掉紧随其后的正文。
- **Godot、Unity 及其他引擎。** Godot 改进语言包识别、菜单选项替换和滚动列表的文字排版。Unity 改进缺字时的字体回退。Unreal 增加蓝图文本读取，Visionaire 改进资源目录识别，GameMaker 支持独立离线预译。游戏页说明当前游戏能否提前读取和在游戏内显示译文。
- **普通启动与故障恢复。** 普通启动运行原版游戏。确认翻译组件导致启动失败时，Fusion 会撤回组件，并提供「重试翻译组件」入口。
- 关闭翻译后，支持的接入会在游戏恢复绘制时还原原文。若当前 Unity 字体缺字，可借用游戏自带、覆盖相应字符的字体。

### 人名、地名与角色性别

- 「词语与名称」增加类型筛选、正文用法和冲突原句。可以从某个名字直接跳到使用不同译法的台词。「人名使用原文」按游戏设置，地点、技能和物品继续使用译名。
- 翻译前带上该游戏的名称表，翻译后分别核对说话人和正文。改名只处理相关句子。遇到俄语变格、韩语助词等需要调整整句的用法，会列入待核对，手动发起重译前显示句数和预计费用。
- 人物的性别提示同时用于该角色说的台词和提到该角色的句子。AI 建议经用户确认后生效，首次翻译可以直接开始。

### 游戏库、外观与流畅度

- 游戏卡片、列表和详情页显示标签。单击卡片打开详情，Ctrl、Shift 和拖动框选用于多选。
- 「设置 → 外观」可分别调整未运行、运行中和鼠标悬停的边框。新增海浪、波面金属反射、阳光照射与玻璃等效果，玻璃反光可以单独保留。顶部游戏区和下方游戏库均有实时预览。
- 卡片支持放大、上浮和跟随鼠标的透视倾斜。切换两种边框时只绘制一份封面和标题。滚轮支持平滑滚动，动画跟随显示器刷新率。「设置 → 帮助与诊断 → 流畅度记录」可记录卡顿时的帧间隔。
- 游戏详情页固定了常用工具的位置。截图自检使用游戏截图通路，录像失败时会显示具体原因。

### 实验功能

游戏小窗、游戏修改均在实验中。

### 1.1.241 本版修正与验收

- 人名替换按目标语言处理。收紧陈列架和网格中为悬停预留的上下空白。九种界面语言支持即时切换，修复部分表头残留、长标签截断，并重写生硬的提示和报错。
- 九种界面语言共完成 **1,494 次后台绘制检查**。卡片间距检查覆盖 **48 种组合**。公开包在独立目录完成首次写入和再次启动读回，两次均通过，验包期间翻译请求为零。[发布包核验记录](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/VALIDATION-1.1.241.md)

### 下载与升级

- **[下载 Fusion 1.1.241 · Windows x64](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/Fusion-1.1.241.zip)**。完整解压后运行 `GameTranslator.exe`。
- **[下载开发者源码包](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/Fusion-1.1.241-Source.zip)**。包含桌面程序和引擎适配器源码、保留的构建输入及第三方许可证。需要构建桌面程序时，请使用这一份源码包。
- 两个 ZIP 均已逐文件解压核验。[SHA-256 校验值](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/SHA256SUMS.txt)

升级便携版前，请从系统托盘退出旧版并备份。把新包解压到单独文件夹，首次启动前将旧版的 `data` 和已有的 `AI chat` 复制到新程序旁。自定义过存储位置的用户请先核对原位置。发布包不含个人游戏库、译文、存档、API 密钥或聊天记录。

---

## English

### Fusion 1.1.241 · Cumulative changes since public version 1.1.165

**Windows x64 · Portable pre-release**

The highlight of this cumulative update since public version 1.1.165 is **exporting, sharing and importing a game’s translations**. Give someone a copy of the text you have edited, or pick up a translation they have already started. Other highlights include offline pretranslation, reusing matching lines across linked game versions, and reviewing conflicting character names directly from the glossary.

**[Full bilingual changelog](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/CUMULATIVE-CHANGES-1.1.241.md)**

### Exporting and importing a translation

- **Take your edits with you.** On the game page, open **Translation → Translation texts**, choose the version under **Current text**, then select **Export**. The Fusion JSON file contains source lines, their translations and glossary terms. Where you have corrected a line, the file contains your edit. Keep it as a backup or share it with someone playing the same game.
- **Pick up where someone else left off.** In the same game’s **Translation texts**, select **Import** and choose the JSON file. Matching lines use the imported translation. Your current profile translates missing lines into that same text. Export again to include everything you have added.
- **Keep more than one version.** Switch between translations from different sources, or change your provider or model and keep writing to the selected text. The default export filename includes the game name, the text’s default name and the language code.
- **Move a game or link releases.** Relocate a game when its folder moves. Keep two releases side by side, preview how many lines they can reuse, then decide whether to link them. Matching lines are shared after passing the receiving version’s format checks.
- **Undo edits.** Translation history shows the source line, the reason for the change and the text before and after it. Undo a complete change or just one line.

### Offline pretranslation, live translation and missing lines

- **Offline queue.** Review readable text, the number of untranslated lines and the estimated cost before queuing a game. Interrupted scans can resume. During play, supported integrations prioritize the current screen and upcoming dialogue while the resource scan continues in the background.
- **Active game language.** Switching languages selects translations for that source language. Switch back to reuse the earlier translations. For games that already include your target language, Fusion fills on-screen gaps by default. Full pretranslation can be enabled per game.
- **Untranslated lines.** Inspect the original text by reason, including unconfirmed language, refusal, empty response, invalid formatting or a line you skipped. Confirm the language or retry from the relevant group. Other languages, editor text and code are counted separately.
- **Translation profiles.** A profile can try another model on the same connection or a different saved profile after a refusal. The fallback gets one attempt. If the provider quota runs out, translation pauses with completed work saved and can resume once quota is available.

### Engine coverage, in-game display and launch behavior

- **Ren’Py.** The reader now picks up dialogue in data tables, selected function arguments and built-in interface text. Words inside color functions are translated in the context of the whole sentence, preserving color and arguments. Decorations added only at display time can reuse the original line’s translation.
- **RPG Maker.** MV/MZ can read dialogue and menu text from plugin scripts. Custom-drawn dialogue and text changed by language plugins refresh more reliably. In RGSS, line-break and color codes no longer swallow the word that follows them.
- **Godot, Unity and other integrations.** Godot improves active language-pack detection, menu-option replacement and text layout in scrolling lists. Unity improves fallback fonts for missing glyphs. Unreal adds Blueprint text extraction, Visionaire improves resource catalog detection, and GameMaker supports standalone offline pretranslation. The game page indicates whether pretranslation and in-game display are supported for that title.
- **Plain launch and recovery.** Plain launch runs the original game. When Fusion identifies its translation component as the cause of a startup failure, it rolls the component back and offers a retry.
- After translation is turned off, supported integrations restore the original text when the game resumes drawing. Unity can use a suitable font already included with the game to supply missing glyphs.

### Character names, place names and grammatical gender

- The glossary can be filtered by type and shows how each name is used in dialogue. Open a conflicting line directly from the name entry. The per-game option to keep original character names applies to people. Locations, skills and items keep their translations.
- The game's glossary is supplied before translation. Fusion checks speaker names and dialogue separately afterwards. Renaming a character affects the relevant lines. Where a change requires grammatical agreement, such as Russian case endings or Korean particles, the line is flagged for review. The line count and estimated cost appear before you request retranslation.
- Gender hints apply when a character speaks and when dialogue mentions that character. AI suggestions take effect after you accept them. You can start translating before setting up a character profile.

### Game library, appearance and frame timing

- Tags are shown on cards, in list view and on game detail pages. Click a card to open it. Ctrl, Shift and drag-selection support multiple selections.
- In **Settings → Appearance**, idle, running and hovered cards can have different borders. Effects include waves, metallic reflections and sunlight on glass. The glass reflection can be kept on its own. Both the upper game area and the library below have live previews.
- Cards can zoom, lift or tilt in perspective to follow the pointer. The cover and title are drawn once as different borders crossfade. Smooth wheel scrolling and refresh-rate-aware animation are supported. The frame-timing recorder under **Settings → Help & Diagnostics** captures frame intervals during a stutter.
- Common tools stay in place on the game details page. Screenshot self-tests use the game capture path, and recording failures show their cause.

### Experimental features

The game mini-window and game modification features are experimental.

### Fixes and validation in 1.1.241

- Name replacement now accounts for the target language. Library shelves and grids use less vertical space previously reserved for hovering. All nine interface languages support live switching. This release fixes untranslated table headers and clipped labels, and rewrites awkward prompts and error messages.
- **1,494 offscreen rendering checks** covered the nine interface languages. Card spacing was checked in **48 combinations**. The public package passed first-run write and restart readback tests in an isolated folder, with zero translation requests during package verification. [Package verification report](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/VALIDATION-1.1.241.md)

### Downloads and upgrading

- **[Download Fusion 1.1.241 for Windows x64](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/Fusion-1.1.241.zip)**. Extract the entire folder and run `GameTranslator.exe`.
- **[Download the developer source package](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/Fusion-1.1.241-Source.zip)**. It includes the desktop and engine adapter sources, retained build inputs and third-party licenses. Use this archive to build the desktop application.
- Both ZIP archives were decompressed and verified file by file. [SHA-256 checksums](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.1.241/SHA256SUMS.txt)

Before upgrading a portable installation, exit Fusion from the system tray and back it up. Extract the new version into a separate folder. Before first launch, copy your old `data` folder and existing `AI chat` folder next to the new executable. If you configured a custom storage location, check it before moving your data. The public packages contain no personal game library, translations, saves, API keys or chats.
