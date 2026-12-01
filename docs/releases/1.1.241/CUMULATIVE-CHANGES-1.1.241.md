# Fusion 1.1.241 完整更新清单（从公开版 1.1.165 起）

[English changelog](#english)

**重点更新 · 译文可以导出分享。** 在「游戏翻译 → 译文文本」选中当前文本，点「导出」，即可得到包含原文、译文和术语的 JSON。同一款游戏导入后可以直接沿用这些句子，继续补齐缺句。还能在开玩前预译对白、关联不同游戏版本以沿用相同原句，并直接查看人名在正文里的不同译法。以下是十三个方面的累计更新。

---

## 一、开玩之前就读、就翻

- **离线预译**：新增「离线预译」。支持离线读取的游戏可以在后台扫描资源。能辨认的原文可以在开玩前翻好。
- **读取可以接着来**：读取中断后可以继续。支持增量缓存的读取器会在游戏更新后重读变过的部分。
- **「还没翻的」列表**：剩下没翻的句子按原因分组，比如可以提前翻、要先确认游戏语言、要在游戏里显示出来才能取到、模型拒绝、格式出错、其他语言或代码。每组都给出能做的操作。
- **确认游戏语言**：读到的文字语言拿不准时，可在游戏页确认当前原文语言。已读到且符合该语言规则的句子就可以进入预译。
- **记录每句的来源**：读取器能提供来源时，会记录原文所在的资源文件和位置。游戏里出现了、但没读到的文字，会诊断原因。
- **Ren'Py**：
  - 写在数据表里的剧情也能读到，比如 define、python 块里的字典和列表（聊天、通话、论坛这类自定义界面常用）；
  - 函数参数、界面代码里的文字也读；
  - 写成 `$ 函数(_("…"))` 的对白也读；
  - 引擎自带的界面文字也读；
  - 游戏显示前加了标签、换了名字、用模板拼接的句子，能整句对上，不再拆成碎片翻；
  - 提前准备下一段场景，保留对话字段。
- **RPG Maker MV/MZ**：
  - 游戏自带插件脚本里的剧情和界面文字也会读；
  - 用多语言插件在显示前换字的游戏，译文不会被换回原文；插件载入的外部文字文件也会读；
  - 对话在消息窗画出来之前就准备好译文；
  - 角色名、变量展开后再翻；
  - 批量翻译中断后能找回已经翻好的部分。
  - 插件脚本里用途待确认的文字可以先查看，由你决定是否翻译。
- **Unreal**：
  - 蓝图里的文字可以提前翻，翻好的会送进游戏；
  - 可以翻译选项；
  - 修复了 4.23 菜单缺字和连接时的字体问题。
- **Visionaire**：可以离线读取，游戏内对话也能实时翻译。
- **GameMaker**：可以单独离线预译。
- **BenX**：能读出剧情并提前准备。
- **Godot**：可以离线读取；一个资源导入成多个文件的情况也能处理。
- **跟随游戏当前语言**：游戏切到哪种语言就翻哪种。每种原文语言的译文分开保存，切回去还能用。
- **游戏自带你的目标语言时**：
  - 按资源内容判断，不只看文件名；
  - 默认不整款预译，只补翻画面上出现的其他语言文字；
  - 每款游戏有一个开关，打开后照常全部翻译。默认关闭。

## 二、实时翻译

- 实时翻译不用等整款游戏读完。
- 支持重画的引擎接入可以在译文到达时刷新当前画面的自绘文字。
- 显示时加了前缀、空格或被截断的句子，很快就能对上原句的译文。
- 关闭翻译、恢复原文：游戏在后台暂停时点关闭也不报错，支持这项接入的游戏恢复绘制后会还原原文。
- Unity：当前字体缺字时，可借用游戏自带且覆盖相应字符的中日韩字体来显示译文。

## 三、翻译质量

### 人名、地名

- 每款游戏有自己的名字表。
- 名字在翻译前锁定，翻译后核对，同一个原名只用一个译名。
- 说话人和正文分开核对，能分清是哪一个人时，会修正把名字译成另一个角色的情况。
- 变量里的名字在批量翻译和旧译文核对中都受保护。
- 「词语与名称」显示每个译名在正文里的实际用法，可以只看有冲突的，并跳到对应的句子。
- 人名规则适用于所有九种目标语言，不只是中文：
  - 日文、韩文、俄文、拉丁字母各自识别名字的写法；
  - 对能安全切换的句子，打开「人名使用原文」再关掉，可以逐字恢复；
  - 改名后如果句子要跟着变（比如韩语助词、俄语变格），Fusion 不会硬改，而是标成待核对；
  - 你点重译时先显示句数和费用，确认后只重译这几句。
- 对照检查中，中文人名的处理结果与改动前一致。

### 不该翻的不翻

- 脚本指令行保持原样（比如 Wolf 的 /cutin 这类指令）。
- Ren'Py 方括号里的函数名、变量和参数结构保持原样。上色函数中真正显示给玩家的词随整句按语境翻译。
- 已经是目标语言的界面文字不送去翻。
- 语言选项的名称（English、日本語、Tiếng Việt 等）保持原样。
- 平台和品牌名默认保留原文，清单可以在设置里修改；想翻的可以在补译里选。

### 显示

- 固定宽度的对话框可对合并或过长的正文重新分行，说话人行和逐行显示的菜单项单独保留。支持自动换行的显示层沿用自己的排版。
- 显示时临时加了装饰的句子（前缀、空格、截断），沿用原句的译文，同一句不再出现两种译法。
- 游戏文件里本来就写着的句子，用它自己的译文，不会被别的句子的译文顶掉。
- 旧规则跳过的可翻原文，现在可以通过补译找回。

## 四、译文导出、导入与管理

- **导出与导入。** 导出当前文本时，手动更正优先于自动译文。导入后可把实时翻译、预译和补译继续写入同一份文本，之后导出也会带上新增内容。
- 每款游戏、每种目标语言有一份当前译文。实时翻译、整款预译和补漏译都写进这一份。
- 换 API 或模型，译文不会变成空的。
- 默认译文自动建立，默认名是「模型名 · 目标语言」。可以通过「新建」或「导入」使用另一份译文。
- 可以保存多个译文版本，支持导入、导出、重命名。重命名只影响显示名，导出文件沿用默认名。修改记录支持撤销。
- 译文列表在窗口里直接显示和编辑；翻译排除规则可以组合。
- 能看清游戏里正在用的是哪一份译文。
- **换文件夹、复制或更新版本后，已有译文继续用**：
  - 游戏换了文件夹，「重新定位」后译文跟着走。导入内容匹配的副本时，也可以确认沿用已有译文；
  - 同一款游戏的不同版本可以关联起来，完全相同的句子共用译文；
  - 关联前可以预览能沿用多少句；关联由 Fusion 提示，由你确认，不会自动关联；
  - 匹配时允许空白和换行不同，控制符、变量、标签必须一致。沿用的句子要通过新版本的格式检查，换行按新版本重新排。解除关联后各版本保留当时已有的译文。
- 导入游戏时忽略 macOS 附带的 `__MACOSX`、`._*` 文件和游戏的辅助程序，不再把它们当成游戏。

## 五、翻译接口和费用

- **被拒绝时改用**：可指定同一连接的其他模型或已有方案。原模型拒绝翻译时只切换一次。新建方案默认关闭，升级前已启用自动切换的方案保留原设置。
- **接口额度用完**：自动暂停所有翻译并保留进度，显示「接口额度用完」。充值后点「继续」即可，不会反复重试，也不会把句子标成失败。重启 Fusion 后暂停状态还在。
- 费用估算按这次翻译任务选择的模型计算。
- 支持相应 OpenAI 推理模型的请求参数。在 AI 工具中，Codex 助手连接官方 OpenAI 接口可使用 Responses；OpenCode 在支持的推理模型上也可使用这一方式。
- 共享译文使用当前选中的实时接口。
- 游戏里测量字形用的请求不会混进翻译请求。

## 六、启动游戏更安全

- 当本次运行的记录能够确认故障来自翻译组件时，Fusion 会撤回组件，并为该游戏版本记录不兼容状态，阻止自动重装。想再试可以点「重试翻译组件」。
- 用任务管理器结束卡住的游戏，或只观察到游戏退出时崩溃，都不足以判定翻译组件不兼容。
- 「普通启动」和直接从游戏文件夹启动，都是原版游戏。
- 游戏退出后，Fusion 放进去的组件会自动清理。
- 「退出游戏」随时可以点；游戏卡住时，确认后可以强制结束。
- 报错里提到的按钮名称和界面上的完全一致，九种语言都核对过。
- 游戏库文件因正在写入而暂时读不到时，Fusion 会自动重试。

## 七、实验功能

游戏小窗、游戏修改均在实验中。

## 八、游戏库

- 单击卡片直接打开详情，不再出现选中的勾。多选用 Ctrl、Shift 或拖动框选。
- 用键盘操作时才显示焦点框。
- 游戏卡片、列表和详情页都显示已保存的标签。标签排在一行，放不下的收进完整列表；封面上的标签看得清了。
- 游戏库搜索、后台队列筛选改进。
- 卡片上下不再为悬停效果多留大片空白。

## 九、外观：卡片边框和悬停效果

- **边框效果**：液态金属、细水流、海浪、流动边框、波面金属反射、阳光照射与玻璃等，表面可选普通或金属质感。
- **三种状态分开设置**：「未运行」「运行中」「鼠标悬停」各用各的边框。运行中的游戏被鼠标指着时，显示运行边框还是悬停边框，可以自己选。
- 每款游戏按自己的状态显示边框。
- **无边框**：效果边框的「关闭」改名「无边框」；每种效果的颜色里都可以选「无边框（只留光效）」，比如阳光照射可以只留玻璃反光。光效全部画在边框上的效果，去掉边框后光效也会消失。
- **悬停效果**：无、放大、上浮、放大 + 上浮、3D 倾斜，默认「无」。卡片视图和列表视图都适用。
  - 3D 倾斜是真实透视，跟着鼠标转；
  - 上浮的影子只在卡片外面、下面，卡面不会变灰；
  - 鼠标移入、移出都有平滑过渡；切换两种边框时，封面和名字只显示一份，没有重影；
  - 可以选「悬停时加深卡片外框」，默认关闭。
- 打开「显示卡片外框」时，外框和效果边框之间不再有缝，边框外面也不再多出一圈白边。
- **外观设置页重新整理**：分成几块，三种状态用标签页切换，只有一个保存栏，预览固定显示。可以勾选「一直显示悬停样子」，在预览里看悬停效果。

## 十、流畅度

- 动画按显示器刷新率运行，不再限制在每秒 60 帧。
- 鼠标悬停不再重画封面，反应更快。
- 滚轮平滑滚动，全软件统一；可以在「软件通用」里关闭。
- 「设置 → 帮助与诊断」里新增「流畅度记录」，默认关闭。卡顿时打开录一段，记录里不含游戏名、文字或密钥。

## 十一、游戏详情页

- 游戏详情页重新整理，常用工具固定在原位，「启动」和「翻译」两类操作分得更清楚。
- 可以选封面；翻译工具的大小跟着内容走。
- 打开游戏时直接显示还没翻的句子。

## 十二、界面语言

- 简体中文、繁體中文、English、日本語、한국어、Español、Français、Deutsch、Русский 全部补齐，八份界面翻译词典各约 6,900 条，覆盖近期新增的页面、提示和报错。
- 提示和报错都写成完整的句子。
- 德语、俄语等较长的语言修正了截断和重叠。
- 数字和日期按界面语言的习惯显示。
- 切换语言立即生效，不用重启。
- 界面语言在「设置 → 软件通用」。默认跟随系统，不支持的系统语言使用英语。

## 十三、其他

- 截图历史、AI 草稿、翻译试用控件、设置快捷方式整理。
- 截图自检改用真实的游戏截图方式；录像失败时直接显示原因。

---

## English

# Fusion 1.1.241 · Full changelog since public version 1.1.165

**Release highlight · Share a translation file.** Select a text in **Translation → Translation texts** and choose **Export** to save its source lines, translations and glossary in a JSON file. Import that file for the same game to use the translated lines immediately and fill the remaining gaps. You can also pretranslate dialogue before playing, link versions to reuse matching lines, and see conflicting name translations in context.

### 1. Read and translate game text before playing

- **Offline pretranslation.** Supported readers scan game resources in the background. You can translate the text they identify before it appears on screen. An interrupted scan can resume. Readers with an incremental cache rescan the parts that changed after a game update.
- **Untranslated lines.** The game page groups the remaining work by reason. A line may be ready to translate, waiting for confirmation of the source language, available only when displayed, refused by the model or rejected by a format check. Other languages and code are counted separately. You can inspect the original, confirm the language or retry where applicable.
- **Source and location.** Readers record the resource file and position when available. Diagnostics help trace text that was seen during play but missed by the offline scan.
- **Ren’Py.** The reader can extract dialogue from dictionaries and lists in `define` declarations and Python blocks, including data used for chats, phone calls and forums. It also reads supported function arguments, screens, built-in engine menus and dialogue written as `$ function(_("…"))`. The next scene can be prepared ahead of time. Text with recognized display tags, name substitutions or templates can match the stored translation as a whole line.
- **RPG Maker MV/MZ.** Readers now cover dialogue and UI text in game plugins and external text files loaded by supported localization plugins. Message text can be prepared before the message window draws it, with names and variables resolved first. Localization plugins that change text at display time are handled where supported. Completed results from an interrupted batch can be recovered. Ambiguous strings found in plugin scripts are left for you to review before spending API credit.
- **Unreal.** Blueprint text and supported options can be translated in advance and passed to the game through its integration. Fixes address missing glyphs in 4.23 menus and font handling when connecting.
- **Other engines.** Visionaire supports offline reading and live dialogue translation on supported versions. GameMaker has standalone offline pretranslation. The BenX reader extracts story text for advance preparation. Godot also handles resources that produce multiple imported files.
- **Active game language.** Translations are stored separately by source language and reused when you switch back. If the resources show that the game includes your target language, Fusion fills on-screen gaps by default. A per-game switch enables full pretranslation and is off by default.

### 2. Live translation

- Live translation can start while the catalog is still being read. On supported renderers, a visible line of custom-drawn text refreshes as soon as its translation arrives.
- Fusion can match a displayed line to its stored translation even when the game adds a prefix, adds spaces or shows a shortened form.
- You can turn translation off while a game is paused in the background. On supported integrations, the original text is restored when the game resumes drawing.
- Unity integrations can use a suitable Chinese, Japanese or Korean font already shipped with the game when the current font lacks the required glyphs.

### 3. Translation quality

**Character and place names**

- Each game has its own glossary. Fusion supplies the applicable names before translation and checks the exact source spellings afterwards. Speaker lines and dialogue are checked separately, including cases where the translation names the wrong character. Names inside code and variables are protected during batch translation and review of existing text.
- The glossary shows how each name is actually translated in dialogue. Filter to conflicts and open the affected line directly. You can keep character names in the original language and switch them back. For lines the toggle can change safely, switching back restores the original wording.
- Name handling covers all nine supported target languages, including Japanese, Korean, Russian and languages written in the Latin alphabet. A renamed character may require a different Korean particle or Russian case ending. Fusion flags those lines for review and shows the number of lines and estimated cost before you approve a targeted retranslation. Regression checks found the same results as before for Chinese name handling.

**Text kept in its original form**

- WOLF script commands such as `/cutin`, code in Ren’Py interpolation brackets and language-menu entries such as “English”, “日本語” and “Tiếng Việt” keep their original form. Displayed words inside supported Ren’Py color functions are translated in their sentence context.
- Interface text already in the target language is skipped. Platform and brand names are kept by default. You can edit the list in settings and select exceptions for translation.

**Line layout and matching**

- On fixed-width displays, the fitting rules can reflow merged or overlong dialogue while keeping separate speaker and menu lines. Displays that wrap automatically can use their own layout.
- A prefix, extra spaces or clipping added only at display time can reuse the original line’s translation. A separate line explicitly written in the game script keeps its own translation. Lines missed by earlier eligibility rules can now be picked up by gap filling.

### 4. Exporting, importing and managing translations

- **Export and import.** Manual corrections take precedence over automatic translations in an export. After import, live translation, offline jobs and gap filling can add to the same text. Those additions are included the next time you export.
- Each game and target language has a selected translation text. Live translation, offline jobs and gap filling all write to it. Switching provider or model keeps completed lines available.
- The first text is created automatically as **model name · target language**. Create or import additional texts, switch between them, edit entries in the window, rename a text or export it. The display name can be changed separately from the default export name. Edit history supports undo, and translation exclusion rules can be combined.
- **Moving or copying a game.** Relocate a moved executable to reconnect the game with its translations. When importing a matching copy, Fusion can offer to reuse the existing text.
- **Linking game versions.** Different releases can remain side by side in the library. Preview the number of reusable lines and confirm the link. Reuse requires matching source text apart from whitespace, identical control codes, variables and tags, and a successful format check in the receiving version. Line breaks follow that version’s layout. Unlinking leaves each version with the translations it already has.
- Automatic import ignores macOS metadata such as `__MACOSX` and `._*` files. Once the main program is identified, helper executables in the same game folder are skipped during automatic discovery.

### 5. Translation providers and cost

- **Fallback after a refusal.** Each profile can specify another model on the same connection or a saved profile. The fallback is tried once. New profiles default to no fallback. Upgraded profiles that previously switched automatically retain their setting.
- **Quota exhausted.** Translation pauses with progress saved. A quota response does not mark the affected lines as failed. The pause persists across restarts. Once credit is available, select Continue.
- Estimates use the model selected for the translation task. Shared translations can be extended using the current live translation profile. Glyph-measurement calls from the game renderer are excluded from translation requests.
- Fusion supports the request parameters used by compatible OpenAI reasoning models. In AI Tools, the Codex assistant can use the Responses route on the official OpenAI connection. OpenCode also uses that route for supported reasoning models.

### 6. Launching and closing games

- When session evidence identifies a translation component as the cause of a failure, Fusion rolls it back and marks the affected game version to prevent automatic reinstallation. **Retry translation component** lets you try again. Ending a frozen game in Task Manager or observing a crash during exit is insufficient on its own to mark the component incompatible.
- Plain launch starts the original game. Fusion cleans up its temporary components after the game exits so the game can also be started directly from its folder. Exit Game remains available while playing and asks for confirmation before a force-quit.
- Error messages use the button names shown in the selected interface language. Fusion retries library reads when a concurrent write temporarily makes the file unavailable.

### 7. Experimental features

The game mini-window and game modification features are experimental.

### 8. Browsing the library

- Click a card to open game details. Use Ctrl, Shift or drag-selection to select several games. The focus outline appears when navigating with the keyboard.
- Saved tags appear on cards, in the list and on the details page. Tags occupy one row, with overflow available in the full list. Tag text on covers is easier to read.
- Library search and filtering in the background queue have been improved. Cards use less vertical space now that hover effects no longer require extra space above and below each row.

### 9. Card borders and hover effects

- Effects include liquid metal, thin flowing water, waves, animated rims, metallic wave reflections and sunlight on glass. Supported effects offer a plain or metallic finish.
- Idle, running and hovered cards can each have a different border. Choose which border appears when hovering over a running game. Per-game border settings follow that game’s state.
- The border effect’s Off option is now labelled **No border**. The color picker also has a no-border option that keeps any light drawn on the card itself. For sunlight on glass, this leaves the glass reflection visible. Effects drawn entirely on the rim disappear with the rim.
- Hover options are none (the default), zoom, lift, zoom and lift, and perspective tilt. Tilt follows the pointer. Lift casts a shadow outside and below the card. Covers and titles stay single as different borders crossfade. Darkening the card outline on hover is optional and off by default.
- Gaps between the card frame and the effect border have been closed, including the pale line that could appear outside a colored rim. Appearance settings now have state tabs, a single save bar and fixed live previews. Both previews can hold the first card in its hover state while you adjust it.

### 10. Scrolling and frame timing

- Animations follow the display refresh rate. Moving the pointer across cards reuses the existing covers. Smooth wheel scrolling can be turned off under Settings → General.
- Settings → Help & Diagnostics includes a frame-timing recorder. It is off by default. Start it when investigating a stutter. Its recordings contain timing and interaction data and omit game names, text and credentials.

### 11. Game details

- Common tools stay in place as you move between sections. Launch and translation actions are grouped separately.
- You can choose the cover. Translation controls size to their contents, and the game page shows the remaining untranslated lines when you open it.

### 12. Interface languages

- Recent pages, prompts and errors are available in Simplified Chinese, Traditional Chinese, English, Japanese, Korean, Spanish, French, German and Russian. Each of the eight interface dictionaries contains about 6,900 entries.
- Prompts and errors have been rewritten as complete sentences. Fixes address clipping and overlap in longer languages, including German and Russian. Numbers and dates follow the selected locale.
- Change the interface language under Settings → General. It takes effect immediately. By default Fusion follows the system language and uses English if that language is unsupported.

### 13. Other changes

- Screenshot history, AI conversation drafts, translation trial controls and settings shortcuts have been reorganized.
- Screenshot self-tests use the game capture path. When recording fails, the self-test reports the reason.
