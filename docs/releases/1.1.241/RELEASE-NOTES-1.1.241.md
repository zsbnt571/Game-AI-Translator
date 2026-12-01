# Fusion 1.1.241 · Windows x64

[English release notes](#english)

## 中文

从公开版 1.1.165 到现在，最重要的变化是**译文可以按游戏导出、分享，再导入 Fusion 接着翻**。你可以把自己校对过的版本交给别人，也可以从别人翻到一半的地方继续。离线队列、名称表和实时翻译都能接着用同一份译文。

### 译文导出与导入

- **把校对好的译文带走。** 打开「游戏翻译 → 译文文本」，在「当前文本」中选好版本，点「导出」。一个 Fusion JSON 文件里就有原文、对应译文和术语。同一句有手动更正时，导出的是更正后的文字。这个文件可以备份，也可以分享给玩同一款游戏的人。
- **从别人翻到的地方接着玩。** 在同一款游戏的「译文文本」里点「导入」，选择收到的 JSON。导入后，已有匹配的句子直接使用；缺的句子由当前方案翻译，写进这份文本。再导出时，新补的句子也在里面。
- **保留多份译本。** 同一款游戏可以保留不同来源的译文，随时切换。换 API 或模型后仍可继续写当前文本。默认导出文件名为「游戏名-译文默认名-语言代码.json」，方便区分游戏和语言。
- **游戏搬家和版本关联。** 换文件夹时可重新定位。新旧游戏版本可以同时保留，先预览可沿用的句数，再决定是否关联。原文匹配且通过当前版本格式检查的句子可以共用。
- **修改可以撤销。** 修改记录显示原文、更改原因和改前改后的译文，可撤销整条记录或单句。

### 开玩前先翻，游玩时继续补

- **离线预译。** 游戏页的「游戏翻译」会列出能提前读取的原文。可以先看句数和费用估算，再把游戏加入队列。读取中断后可以继续。游玩时，支持实时接入的游戏会优先处理当前画面和即将出现的对白，后台接着准备其余文字。
- **跟随游戏当前语言。** 切换原文语言后，Fusion 使用对应的译文，切回来还可以接着用。游戏自带目标语言时，默认只补画面上偶尔出现的外语。也可以为这款游戏开启整款翻译。
- **知道哪些句子还没翻。** 「还没翻的」会把等待确认游戏语言、模型拒绝、空结果、格式错误和主动跳过的句子分开。可以从对应分组查看原文、确认语言或重试。其他语言和代码等无需翻译的内容单独计数。
- **接口出问题时保留进度。** 每个翻译方案都能设置「被拒绝时改用」，选同一连接的另一个模型或已有方案。后备只尝试一次。接口额度用完会暂停并保留已翻句子，恢复额度后可以继续。

### 各引擎这次多读到了什么

| 引擎 | 玩家能看到的变化 |
|---|---|
| Ren’Py | 除普通台词外，还可读取数据表、部分函数参数和引擎自带菜单。上色函数里的词随整句翻译，同一词在不同语境下可以有不同译法，颜色和函数参数保留。 |
| RPG Maker MV / MZ、RGSS | MV/MZ 能提前读取插件脚本里的剧情和菜单，并改善自绘对话及多语言插件换字后的刷新。RGSS 修复了换行、颜色等控制码吞掉后续正文的问题。 |
| Godot、Unity | Godot 改善语言包识别和菜单选项替换，长标题按控件自身大小排版，滚动列表中的文字保持字号。Unity 改善了译文遇到缺字时的字体回退。 |
| Unreal、Visionaire、GameMaker | Unreal 增加蓝图文本读取，Visionaire 改善资源目录识别，GameMaker 可独立进行离线预译。游戏页会说明该游戏支持哪些步骤，包括能否在游戏内显示预译。 |

### 名字、称呼和译文质量

- **查看名字在正文里究竟怎么用。** 在「译文与术语 → 词语与名称」里可以按人物、地点等类型筛选。选中有冲突的名字，会先列出使用其他译法的句子，点一下就能跳到原句。开启「人名使用原文」只影响人物，地名、物品和技能继续使用译名。
- **改一个名字，只处理相关句子。** 翻译前使用该游戏的名称表，翻完分别检查说话人和正文。可以安全定位时只改名字。遇到俄语变格、韩语助词等需要调整整句的情况，先列入待核对，点重译前可看句数和预计费用。
- **角色性别和台词共用一份设置。** 在使用性别提示的目标语言中，可为人物选男、女或不指定。提示既适用于角色说的话，也适用于提到该角色的句子。AI 建议由你确认后生效，首次翻译可以直接开始。
- **保护原文格式。** 脚本指令、变量、文件路径和语言菜单里的语言名称保留原样。品牌名默认保留原文，名单可编辑。仅在显示时加上装饰的台词可以复用原句译文；游戏脚本里独立写下的句子保留各自的译文。

### 启动、游戏库和界面

- **启动与退出。** 普通启动运行原版游戏。Fusion 确认翻译组件引起启动失败时，会撤回组件并提供「重试翻译组件」入口。游戏卡住时，可以在「退出游戏」中确认强制结束。
- **游戏卡片的外观。** 在「设置 → 外观」中，未运行、运行中、鼠标悬停可以分别选择边框。海浪、金属反射、阳光照射与玻璃等效果可单独调节；玻璃反光也可只留光效。顶部游戏区和下方游戏库都有实时预览。
- **浏览和选择。** 单击卡片直接打开详情，Ctrl、Shift 和拖动框选用于多选。悬停可选放大、上浮、放大并上浮或透视倾斜。进入和离开卡片时平滑过渡，切换两种边框时标题和封面只画一份。卡片上下的额外空白也已收紧。
- **滚动、诊断与九种界面语言。** 滚轮可平滑滚动，动画跟随显示器刷新率。遇到卡顿，可用「设置 → 帮助与诊断 → 流畅度记录」记录帧间隔。九种界面语言支持即时切换，本次重写了多处生硬提示，修正了长文字截断和部分表头未随语言切换的问题。

### 实验中

游戏小窗、游戏修改均在实验中。

### 下载与升级

下载 `Fusion-1.1.241.zip`，完整解压后运行 `GameTranslator.exe`。开发者可下载 `Fusion-1.1.241-Source.zip`。可用 `SHA256SUMS.txt` 核对下载。

从默认便携版升级时，先从托盘退出旧版并备份。将新包解压到新文件夹，首次启动前，把旧版的 `data` 和已有的 `AI chat` 文件夹复制到新程序旁。曾自定义数据位置的用户请先核对原位置。使用自己的翻译接口时，请在软件里配置密钥。

---

## English

The highlight of this cumulative update since public version 1.1.165 is **exporting, sharing and importing a game’s translations**. Give someone a copy of the text you have edited, or pick up a translation they have already started. Offline jobs, the glossary and live translation all work with the selected text.

### Exporting and importing a translation

- **Take your edits with you.** On the game page, open **Translation → Translation texts**, choose the version under **Current text**, then select **Export**. The Fusion JSON file contains source lines, their translations and glossary terms. Where you have corrected a line, the file contains your edit. Keep it as a backup or share it with someone playing the same game.
- **Pick up where someone else left off.** In the same game’s **Translation texts**, select **Import** and choose the JSON file. Matching lines use the imported translation. Your current profile translates missing lines into that same text. Export again to include everything you have added.
- **Keep more than one version.** Switch between translations from different sources, or change your provider or model and keep writing to the selected text. The default export filename includes the game name, the text’s default name and the language code.
- **Move a game or link releases.** Relocate a game when its folder moves. Keep two releases side by side, preview how many lines they can reuse, then decide whether to link them. Matching lines are shared after passing the receiving version’s format checks.
- **Undo edits.** Translation history shows the source line, the reason for the change and the text before and after it. Undo a complete change or just one line.

### Translate before playing and fill gaps during play

- **Offline pretranslation.** The translation tab shows the text Fusion can read in advance. Review the line count and estimated cost, then add the game to the queue. An interrupted scan can resume. During play, supported live integrations prioritize text on screen and upcoming dialogue while preparing the rest in the background.
- **Follow the game's language.** Each source language has its own translations, ready to use when you switch back. If a game already includes your target language, Fusion fills occasional on-screen gaps by default. You can also enable full pretranslation for that game.
- **Find out why a line is missing.** The untranslated list separates lines waiting for language confirmation, model refusals, empty replies, format errors and lines you skipped. Each group offers a relevant action, such as inspecting the original, confirming the language or retrying. Other languages and code are counted separately.
- **Keep progress through provider errors.** Each translation profile can try a different model on the same connection or another saved profile after a refusal. The fallback gets one attempt. If the provider quota runs out, translation pauses with completed lines saved. Resume when quota is available again.

### What the engine readers now cover

| Engine | What changes for players |
|---|---|
| Ren’Py | The reader picks up dialogue in data tables, selected function arguments and built-in menus. Words inside color functions are translated with the entire sentence, so the same word can take different translations in different contexts. Colors and function arguments are preserved. |
| RPG Maker MV / MZ and RGSS | MV/MZ can read dialogue and menus in plugin scripts. Custom-drawn dialogue and text changed by language plugins refresh more reliably. In RGSS, line-break and color codes no longer swallow the word immediately after them. |
| Godot and Unity | Godot improves detection of the active language pack and replacement of menu options. Long titles fit their control, and text keeps its size as a list scrolls. Unity improves font fallback for missing glyphs in translated text. |
| Unreal, Visionaire and GameMaker | Unreal adds Blueprint text extraction, Visionaire improves resource catalog detection, and GameMaker supports standalone offline pretranslation. The game page explains which steps a title supports, including whether pretranslated text can appear in-game. |

### Names, dialogue and translation quality

- **See which names are actually used.** Filter the glossary by character, place or another category. Select a conflicting name to see lines with alternative translations first, then click through to the original. The option to use original character names applies only to people. Places, items and skills keep their translations.
- **Edit a name and review the affected lines.** Fusion supplies the game's glossary before translation and checks speaker names and dialogue separately afterwards. When a name can be located safely, only that name changes. Lines that need grammatical changes, such as Russian case endings or Korean particles, are flagged for review. You can see the line count and estimated cost before requesting retranslation.
- **Set a character’s gender once.** For target languages that use gender hints, choose male, female or unspecified. The hint applies both when the character speaks and when another line mentions them. AI suggestions take effect after you accept them. You can start translating before setting any of this up.
- **Preserve game formatting.** Script commands, variables, file paths and language names in language menus keep their original form. You can edit the list of brands kept in the original language. A line decorated only at display time can reuse its original translation, while lines written separately in the script keep their own translations.

### Launching games, browsing the library and changing the interface

- **Launch and exit.** Plain launch runs the original game. When Fusion identifies a translation component as the cause of a startup failure, it rolls the component back and offers a retry. If a game freezes, the exit action lets you confirm a force-quit.
- **Customize game cards.** In Settings → Appearance, choose separate borders for idle, running and hovered cards. Effects include waves, metallic reflections, and sunlight on glass. You can keep the glass reflection on its own. Live previews cover both the upper game area and the library below.
- **Browse and select.** Click a card to open its details. Use Ctrl, Shift or drag-selection to select several. Hover effects include zoom, lift, zoom and lift together, and perspective tilt. Cards ease in and out of hover. Titles and covers stay single as borders crossfade, and cards use less vertical space.
- **Scrolling, diagnostics and nine interface languages.** Smooth wheel scrolling and animations follow your display's refresh rate. Use the frame-timing recorder under Settings → Help & Diagnostics to capture a stutter. Interface languages switch immediately. This release rewrites awkward prompts and fixes clipped labels and table headers that stayed in the previous language.

### Experimental

The game mini-window and game modification features are experimental.

### Downloads and upgrading

Download `Fusion-1.1.241.zip`, extract the entire archive and run `GameTranslator.exe`. Developers can download `Fusion-1.1.241-Source.zip`. Use `SHA256SUMS.txt` to verify your download.

To upgrade a default portable installation, exit the old version from the system tray and back it up. Extract the new version into a separate folder. Before first launch, copy your old `data` folder and your existing `AI chat` folder next to the new executable. If you chose a custom storage location, check that location first. Configure your own provider credentials in Fusion.
