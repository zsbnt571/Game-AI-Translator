**[Windows x64 ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.zip)** · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.7z) · [Source ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3-Source.zip) · [SHA-256](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/SHA256SUMS.txt) · [升级步骤](#user-content-upgrade-zh) · [English](#user-content-english)

## 简体中文

**这次可以从 Fusion 直接调用 Steam 启动并翻译游戏。** 如果你更习惯本地启动，仍然点原来的「普通启动」或「翻译并启动」。从 1.3.0 升级的用户，还可以试试两套新的游戏界面词库，以及游戏库里的「批量重新定位」。

### Steam 和本地启动

- **多了一个独立按钮。** 当游戏已通过 Steam 安装、清单与程序路径相符，并且引擎适配条件满足时，游戏详情才显示「Steam 翻译启动」。Steam 客户端和游戏库可以分在不同的盘。请先登录拥有该游戏的账号。
- **保留原来的启动方式。** Steam 拒绝或超时后，Fusion 不会再从本地重复启动游戏。个别游戏即使直接打开也会主动启动 Steam。
- **适配范围。** 包括部分 Ren’Py、RPG Maker MV/MZ、Unity Mono、Unity IL2CPP x64、Godot 3/4、Unreal、GameMaker VM 和 Defold 游戏。WOLF 还需要专用启动选项，尚缺符合条件的 Steam 实机验证。已在部分游戏中观察到客户端跟踪进程和游戏内中文，未单独核实游玩时长结算或成就解锁。

### 对白漏句、预译和实时翻译

- **前后都翻了，中间漏一句。** 修复了短对白被当成语言菜单跳过，以及后续对白不断推迟前一句重试的情况。部分菜单收到迟到的译文后会在原页刷新。
- **一句出错，其他句子继续。** 当游戏组件明确拒收一批译文中的某一句时，Fusion 会拆开重试，保留其余能显示的译文。补发已有译文不需要重新请求翻译服务。也修复了部分 Ren’Py 游戏因脚本变量重名而中途停翻的问题。
- **游玩时可以换翻译服务。** 预读目录里已经翻好的内容和游玩时新发现的文字分开统计。续翻时保留任务进度，减少重复计数。

### 词库和翻译内容设置

- 新增 **英语 485 条、日语 310 条** 游戏界面精选词条，目标为简体中文。启用后，亮度、分辨率、音乐音量等完整标签可以在本地直接翻译，减少对应的 API 请求。普通对白里出现相同单词时不会直接套用整条标签。
- 可以选择「精选优先，旧版补充」。单款游戏的手动术语优先。「找不同」可以并排比较两个词库，「查词与冲突」会显示实际优先的译法。这两项检查都在本地完成。

### 游戏库和游戏更新

- **换盘后找回原记录。** 保留原游戏卡片，在「导入游戏」旁的菜单里选择「批量重新定位」，选取新的上级目录，核对路径后再确认。冲突项单独处理。
- **同款游戏换版本。** 有足够依据时，即使旧版没有译文也会提示关联。选择「接到原记录」可以沿用封面、笔记、设置和匹配的译文。也可以保留两个版本，确认时复制资料，之后各自修改。游戏存档需要单独备份和迁移。
- **减少误导入。** 补充了配置工具等辅助程序的判断，误过滤的程序可以从「导入检查与恢复」补回。批量清理只针对最近一次批量导入的疑似工具空卡，支持撤销，不删除游戏文件。
- 卡片只在标签里显示引擎名。改善慢启动游戏的自动封面抓取，减少把启动提示截成封面的情况。

### 游戏内显示和截图翻译

- **日系视觉小说。** 部分使用明文 KAG3 的吉里吉里 2/Z 和明文 PF6/ASB 的 Artemis 作品可以在原对话框显示译文。每种目前各有一款实机样本验证了连续对白，测试中使用过本地译文。其他格式仍可能只能识别或预读。
- **菜单和排版。** 改进 RPG Maker 存读档菜单、Godot 窄按钮换行、GameMaker VM 中文字号、Unity 大型语言表读取和 Unreal 人名与动作混排的交互提示。修复部分 VX Ace 游戏首次翻译启动崩溃和 GameMaker VM 重启后的绘字错误。
- **网页与其他引擎。** Electron、网页游戏和 Construct 可以提前读到更多聊天、章节和界面文字。修正 HTML 源码缩进引入的多余空格。改善 Defold 逐字显示、VN Maker 长对白和 Visionaire 悬停提示的翻译。
- **截图和屏幕翻译。** 增加运行提示，减少移动窗口时的丢行。截图中单个区域翻译失败时，其他区域的有效译文会保留。
- **临时组件。** 仅在需要改动时备份已有组件，恢复成功后回收本次临时备份。遇到无法确认归属的文件时，仍会阻止冲突安装。

<a id="upgrade-zh"></a>
### 安装和升级

1. 新用户任选 ZIP 或 7z，完整解压到一个新的可写文件夹，运行 `GameTranslator.exe`。在线翻译可能发送待译文本并产生费用，请自行配置需要密钥的服务。
2. 旧用户先在旧版设置里确认数据位置，退出 Fusion 和游戏，完整备份原数据。不要覆盖安装。
3. 新版首次启动前，把原数据目录的全部内容复制到新版程序旁的 `data` 文件夹。确认路径为 `data/settings.json`，不要多套一层 `data`。请勿复制旧程序、运行库或 `data-location.json`。换电脑或 Windows 账号后可能需要重新输入密钥。回退时使用备份。

### 已知限制

游戏版本、字体、脚本格式、图片和自定义绘制都会影响覆盖率。在线服务回复较慢时仍可能先看到原文。部分游戏退出时可能报错，请先保存进度。游戏修改功能仍属实验性质。

---

<a id="english"></a>
## English

**Launch a supported game through Steam with translation enabled, or keep using the two local launch buttons.** This update also adds two simplified Chinese glossaries and a way to reconnect games after moving them to a new drive.

### Steam launch

- The new button appears when Fusion can match an installed game to its Steam manifest and a supported adapter. Steam and the game library can be on different drives. Use an account that owns the title.
- A timeout or a refusal from Steam will not start a second copy locally. Games can still require Steam when launched directly.
- Support covers selected Ren’Py, RPG Maker MV/MZ, Unity Mono, Unity IL2CPP x64, Godot 3/4, Unreal, GameMaker VM and Defold games. WOLF requires additional launch options and still needs a compatible Steam test title. Tests confirmed Steam process tracking and in-game translations on selected titles. Playtime credit and achievement unlocks were not independently verified.

### Missing lines, menus and translation services

- Fixed cases where short dialogue was mistaken for a language selector, or later lines kept postponing the retry of an earlier one. Some menus can now refresh in place when a translation arrives late.
- If a game component rejects an individual line, Fusion can isolate that line and deliver the rest. Sending an existing translation back to the game does not require another provider request. Fixed a Ren’Py variable name collision that could stop translation mid-session.
- Change providers while playing. The progress view separates text translated from the initial catalog from new text found during play. Resumed tasks keep their progress more reliably.

### Glossaries

- The new English and Japanese game interface packs contain **485 and 310 entries** respectively, both for simplified Chinese. When enabled, matching labels such as brightness and music volume can be translated locally. The same words inside dialogue do not trigger whole-label replacement.
- Use the curated packs first with older packs as a fallback. Per-game manual terms take priority. Compare two glossaries side by side or check which translation wins a conflict. Both checks run locally.

### Library

- Use the menu next to Import to locate several moved games at once. Review the proposed paths before applying them. Ambiguous matches are kept separate.
- When importing an updated game, reconnect it to the original entry to keep its cover, notes, settings and matching translations. Alternatively, retain two entries with independent settings after the initial copy. Back up and move game saves separately.
- Review filtered tools and restore individual entries. Batch cleanup is limited to suspected utility entries with no personal data from the latest bulk import. It is reversible and leaves game files alone.
- Removed the duplicate engine line from game cards and improved automatic cover capture for slow launches.

### In-game display and screen translation

- Selected KiriKiri 2/Z games with plain KAG3 scripts and Artemis titles using plain PF6/ASB can display translated dialogue in place. Testing covered one real title per variant and included local translations. Other formats may be limited to detection or text extraction.
- Improved RPG Maker save and load menus, narrow Godot buttons, GameMaker VM font sizing, large Unity language tables and Unreal prompts combining actions and names. Fixed some first-launch crashes in VX Ace and a GameMaker VM drawing error after restarting.
- Web, Electron and Construct games can expose more interface text ahead of time. HTML indentation is less likely to introduce spaces in translations. Improved Defold typewriter text, VN Maker line wrapping and Visionaire hover labels.
- Added screen translation status indicators and reduced dropped lines when moving windows. Screenshot translation retains successful regions if another region fails.
- Existing components are backed up when a change is needed. Temporary backups are removed after a successful restore. Fusion still blocks conflicting installations if it cannot establish ownership.

<a id="upgrade-en"></a>
### Installation and upgrade

1. For a new installation, extract either the ZIP or 7z archive to a new writable folder and run `GameTranslator.exe`. Online providers may receive your text and charge for requests. Configure your own key where required.
2. To upgrade, locate the old data folder in Settings, close Fusion and your games, and back up that folder. Extract the new version separately.
3. Before the first launch, copy the contents of the old data folder into `data` beside the new executable. Check for `data/settings.json`. Leave the old binaries, runtimes and `data-location.json` behind. You may need to enter keys again after switching computers or Windows accounts. Keep the backup for rollback.

### Limitations

Coverage varies with game versions, fonts, script formats, images and custom rendering. Slow responses can leave the original text visible temporarily. Save progress before exiting. Some games can report errors on exit. Game editing remains experimental.
