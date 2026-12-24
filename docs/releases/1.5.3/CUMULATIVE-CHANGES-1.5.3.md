# Fusion 1.3.0 → 1.5.3

[**下载 Windows x64 程序包（ZIP）**](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.zip) · [7z 版](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.7z) · [升级前必读](#user-content-upgrade-zh) · [English release notes](#user-content-english)

## 简体中文

从公开版 1.3.0 到 1.5.3，Fusion 新增了两套常用的游戏界面词库，也改进了对白翻译。**如果你平时从 Steam 玩游戏，现在可以在 Fusion 里选好翻译方案，点「Steam 翻译启动」，让 Steam 打开支持的游戏。**

有时看一段对白，前后几句都翻好了，偏偏中间一句还留着原文。这次我们修复了几种容易漏掉短句的情况，部分菜单也能在译文稍晚返回时直接更新。

如果你刚换了硬盘，或者下载了同一款游戏的新版本，原来的封面、笔记、设置和译文也能接着用。**从旧版 Fusion 升级，请先备份 `data` 和 `译文` 两个文件夹。** [查看迁移步骤](#user-content-upgrade-zh)

### 从 Steam 启动游戏

- **Steam 装在 C 盘，游戏装在 D 盘。** 先登录 Steam，确认当前账号有这款游戏，再打开 Fusion 里的游戏详情。只要 Fusion 能核对上 Steam 记录的安装位置，并且支持这个版本的游戏，启动栏就会多出「Steam 翻译启动」。
- **想直接打开游戏。** 仍然可以点「普通启动」或「翻译并启动」。个别游戏本身仍会要求打开 Steam。如果 Steam 拒绝启动或长时间没有响应，Fusion 不会再从本地多开一份游戏。

### 对白、选项和菜单

- **前后都翻了，中间漏了一句。** 修复了把某些短对白当成语言选项跳过的问题。还有一种情况是译文已经送出，游戏却没有确认收到。现在 Fusion 会单独重发这一句，后面的新对白不再反复推迟它。
- **一句没能显示，其他句子接着翻。** 如果游戏明确告诉 Fusion 某条译文无法显示，Fusion 会把它单独拿出来处理，让同批的其他译文先显示。重发已有译文不需要再次调用翻译服务。我们还修复了部分 Ren’Py 游戏玩到一半突然停翻的问题。
- **菜单开着，译文就能补上。** 在部分 RPG Maker VX Ace、Visual Novel Maker 和 Visionaire 游戏里，翻译稍晚返回时，仍然打开的菜单或提示可以直接更新，少了退出再点进来的麻烦。
- **预译完了，进游戏又遇到新句子。** 现在可以分开看提前读到的文字和游玩时新发现的文字。中断后继续翻译会保留进度，游戏运行时也能切换翻译服务。

### 常用的菜单文字，在本地就能翻

- **亮度、分辨率和音乐音量。** 打开「翻译内容」里的「词库」，可以选用「英语游戏界面精选」（485 条）和「日语游戏界面精选」（310 条）。翻成简体中文时，像 *Brightness*、*解像度*、*Music Volume* 这样的完整标签可以直接显示为“亮度”、“分辨率”和“音乐音量”，不用为这些词单独发送翻译请求。
- **同一个词出现在对白里。** 角色说了一整句话，里面恰好有 *brightness*，Fusion 仍会按整句翻译。遇到词库里没有的按钮，也会继续用你选的翻译方案。
- **两个词库都想用。** 旧词库仍然保留。选「精选优先，旧版补充」，就能先用精选词库，没收录的再从旧词库找。你给这款游戏手动指定的术语优先。
- **同一个词有两种译法。** 点「找不同」，可以并排看哪些词只有一边收录、哪些词译法不同。想知道游戏里最终会用哪一条，打开「查词与冲突」搜一下即可。这两项检查都在本地完成。

### 游戏搬家和版本更新

- **把几个文件夹里的游戏搬到了一起。** 先留着原来的游戏卡片。点「导入游戏」旁的下拉箭头，选「批量重新定位」，再选搬过去的总目录。核对新旧路径后点「使用所选路径」。有多个可能位置的游戏会单独列出，方便逐个确认。
- **下载了同一款游戏的新版。** 导入时，只要有足够的线索判断两个版本属于同一款游戏，哪怕旧版还没翻过一句，Fusion 也会提示你。想只留一张卡片，可以先看有多少句译文能沿用，再选「接到原记录」。封面、收藏、标签、笔记和这款游戏的设置都会保留。
- **新旧两版都想玩。** 选「保留并关联两个版本」，确认时会把资料复制过去，以后两边的设置可以分别改。**游戏存档请另行备份和迁移。**
- **导入时多了配置工具，或少了一款游戏。** 在「导入检查与恢复」里可以找回被过滤的程序。批量清理只会列出最近一次批量导入的疑似工具，而且只选没有封面、译文等个人资料的空卡片。清理可以撤销，游戏文件会留在原处。
- **游戏卡片更紧凑了。** 引擎名只在标签里显示一次。启动较慢的游戏，自动截取封面时也更少截到启动提示。

### 游戏内显示和截图翻译

- **日系视觉小说。** 部分吉里吉里 2、吉里吉里 Z 和 Artemis 游戏可以在原来的对话框里显示译文。部分 Artemis 游戏还能在你读这一句时，提前读到下一句，遇到要选剧情分支的地方就停下来。
- **存档、读档和交谈。** 改进了 RPG Maker MV/MZ 的存读档菜单和部分插件按钮。修复了部分 VX Ace 游戏第一次翻译启动时崩溃的问题。虚幻引擎里，像“与某人交谈”这样把动作和人名拼在一起的提示也更容易翻完整。
- **按钮太窄，中文字太小。** 改进了 Godot 4 窄按钮里的换行和 GameMaker VM 的中文字号，修复了部分 GameMaker 游戏重启后绘制文字时报错的问题。Unity 能读取更多大型多语言表里的文字。
- **网页游戏里的聊天和提示。** 网页、Electron 和 Construct 游戏可以提前读到更多聊天内容、章节名和输入框提示。网页源码里为了排版加的换行和缩进，也更少在中文句子中间留下多余空格。
- **逐字出现的对白和长句。** 改进了 Defold 的逐字对白识别、Visual Novel Maker 的长句换行和读档后的显示，以及 Visionaire 鼠标悬停时出现的提示。
- **截图里有好几块文字。** 其中一块翻译失败，其他区域已经翻好的内容会保留下来。开启屏幕翻译后，游戏角落会有运行提示，移动窗口时也更少丢行或重复识别。
- **反复启动同一款游戏。** 已经装好的组件只有在需要改动时才备份，恢复成功后会清理这次的临时备份。遇到无法确认来源的同名文件，Fusion 会保留原文件并提示冲突。

<a name="upgrade-zh"></a>

### 下载和升级

第一次使用，下载 [ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.zip) 或 [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.7z)，完整解压到一个可写的新文件夹，双击 `GameTranslator.exe`。两种格式的程序内容相同。[源码包](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3-Source.zip)供开发者使用。在线翻译会把待译文字发给所选服务，使用收费服务可能产生费用。

**从 1.3.0 或其他旧版升级，请在第一次打开新版前，备份并复制 `data` 和 `译文` 两个文件夹。**

1. 在旧版设置里确认数据位置，退出 Fusion 和游戏。备份整个数据目录和旧版的 `译文` 文件夹。便携版默认把两者放在程序旁边。如果改过数据位置，请以设置里显示的实际目录为准。
2. 把新版解压到新文件夹。将旧数据目录里的全部内容复制到新版的 `data` 里。游戏库、设置、翻译进度和缓存都在这里。检查能否看到 `data/settings.json`，避免多套一层 `data`。
3. 把旧版的 `译文` 文件夹连同里面按游戏保存的 JSON 文件一起复制到新版程序旁。**`译文` 和 `data` 放在同一层。** 如果旧版没有生成过 `译文` 文件夹，可以跳过这一步。
4. 用原来的 Windows 账号运行新版，检查游戏库、翻译方案和已有译文。换电脑或账号后，可能需要重新填写 API 密钥。

```text
Fusion-1.5.3/
├── GameTranslator.exe
├── data/
│   └── settings.json
└── 译文/
    └── 各游戏的文件夹和 JSON 文件
```

> 请保留新版自带的程序、运行库和 `data-location.json`，不要用旧版文件覆盖，也不要直接合并两份已经使用过的数据。要退回旧版，请使用升级前的独立备份。选过波兰语后，请勿用 1.2 Beta 或更早的版本打开同一份数据，以免混入中文译文。

### 实机测试范围与已知限制

- **Steam 翻译启动。** 目前适用于部分 Ren’Py、RPG Maker MV/MZ、Unity Mono、Unity IL2CPP x64、Godot 3/4、虚幻引擎、GameMaker VM 和 Defold 游戏。开发测试中，我们用本地译文在部分游戏里确认了 Steam 启动和游戏内中文显示。游玩时长结算和成就解锁还没有单独验证。WOLF RPG 需要额外的启动选项，尚未找到符合条件的 Steam 游戏完成实测。
- **日系游戏的适配范围。** 吉里吉里 2/Z 目前主要支持明文 KAG3 脚本，Artemis 主要支持明文 PF6/ASB 资源。我们分别在一款吉里吉里 2、一款吉里吉里 Z 和一款 Artemis 游戏里验证了连续对白。其他脚本格式可能只能识别引擎或提前读取部分文字。
- **实际显示效果。** 图片文字、特殊字体和游戏自己绘制的界面仍可能漏翻。翻译服务回复较慢时，可能先看到原文。少数游戏退出时可能报错，建议先存档。游戏修改仍在实验阶段，使用前请备份存档。

[版本说明和测试记录](https://github.com/zsbnt571/Game-AI-Translator/tree/main/docs/releases/1.5.3) · [SHA-256 校验表](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/SHA256SUMS.txt)

---

<a name="english"></a>

## English

Since the last public release, 1.3.0, we’ve added a new way to start a game. **Choose Translate via Steam on a supported game’s details page to launch it through Steam and see translations in the game.** Both local launch buttons are still available.

Ever read a conversation where every line is translated except one in the middle? We fixed several reasons short lines could go missing. On some menus, translations that arrive a little late can now appear while you’re still on the same screen.

If you’ve moved your games to another drive or downloaded a newer version of a game, you can keep your covers, notes, settings and matching translations. **Before upgrading Fusion, back up both `data` and `译文`.** [Read the upgrade steps](#user-content-upgrade-en)

### Launching through Steam

- **Steam on C, games on D.** Sign in with the Steam account that owns the game and open its details in Fusion. **Translate via Steam** appears when the installation matches Steam’s records and Fusion supports that game build. You can keep the client and your games on different drives.
- **Launching locally.** Choose **Launch normally** or **Translate & launch** as before. Some games still open Steam themselves. If Steam declines a launch or times out, Fusion won’t start a second copy locally.

### Dialogue, choices and menus

- **One missing line in a conversation.** Fusion used to mistake some short lines for language choices and skip them. A separate problem could leave a completed translation waiting for confirmation from the game. Fusion now retries those lines individually, so new dialogue no longer keeps delaying the retry.
- **When the game rejects one translation.** Fusion can set that line aside and show the rest of the batch. Resending a translation doesn’t call your translation service again. We also fixed an issue that could stop translation midway through some Ren’Py games.
- **Menus that update while you read.** In some RPG Maker VX Ace, Visual Novel Maker and Visionaire games, a translation that arrives late can appear while the menu or tooltip is still open.
- **New lines after pretranslation.** You can see which lines Fusion found ahead of time and which it discovered during play. Resumed tasks keep their progress more reliably, and you can switch translation services while the game is running.

### Translating common menu labels locally

- **Brightness, resolution and music volume.** Under **Translation preferences**, open **Glossaries**. The new **English game UI essentials** and **Japanese game UI essentials** packs contain 485 and 310 entries respectively. When translating into Simplified Chinese, complete labels such as *Brightness*, *解像度* and *Music Volume* can appear as 亮度, 分辨率 and 音乐音量 without a separate request to your translation service.
- **The same word in dialogue.** If a character says a whole sentence containing *brightness*, Fusion still translates it as a sentence. Labels missing from the packs go to your selected translation service.
- **Using both old and new packs.** Choose **Picks first + classic** to check the new packs first and use the older ones for missing entries. Terms you set manually for a game take priority.
- **Two translations for the same term.** Open **Compare terms** to see entries that differ or appear in only one pack. Search **Lookup & conflicts** to find out which translation will be used. Both checks run locally.

### Moving and updating games

- **Several folders moved into one.** Keep the original game cards. Open the menu next to **Import games**, choose **Relocate games** and select the new parent folder. Review the paths before choosing **Use selected path**. Games with several possible matches are listed separately.
- **Updating a game.** Fusion can recognize a likely match even if you never translated the older version. Check how many translations you can reuse. To keep a single card, choose **Use original entry**. Your cover, favorite status, tags, notes and per-game settings stay with it.
- **Playing both versions.** Choose **Keep and link both versions**. Fusion copies the details when you confirm, and you can change the settings independently afterward. **Back up and move game saves separately.**
- **An extra setup tool or a missing game.** Use **Review imports** to restore a filtered program. Bulk cleanup only covers suspected utilities from the most recent bulk import that have no personal data such as covers or translations. You can undo the cleanup. Your game files stay in place.
- **More compact cards.** The engine name appears once, in the tag. Automatic cover capture is less likely to pick up a startup message in games that take a while to open.

### In-game text and screenshot translation

- **Visual novels.** Some KiriKiri 2, KiriKiri Z and Artemis games can now show translations inside the original dialogue box. In supported Artemis scenes, Fusion can read ahead while you’re reading the current line, stopping at a branching choice.
- **Save, load and talk.** We improved save and load menus and some plugin buttons in RPG Maker MV/MZ, and fixed crashes on the first translated launch of some VX Ace games. Unreal prompts combining an action with a character name, such as “Talk to Alex”, are more likely to translate as a whole.
- **Narrow buttons and small text.** Godot 4 handles line breaks better on narrow buttons. Chinese text is easier to read in some GameMaker VM games, and we fixed a text drawing error after restarting. Fusion also reads more entries from large Unity localization tables.
- **Chat and prompts in web games.** Fusion can pick up more chat messages, chapter titles and input hints in web, Electron and Construct games ahead of time. HTML indentation is less likely to leave unwanted spaces in Chinese translations.
- **Text that appears one letter at a time.** We improved typewriter dialogue in Defold, long lines and text after loading a save in Visual Novel Maker, and hover hints in Visionaire.
- **Screenshots with several text areas.** If one region fails, the other translations stay visible. A corner indicator shows when screen translation is running, and moving the window is less likely to cause missing or repeated lines.
- **Starting the same game again.** Fusion backs up existing components when it needs to change them and removes the temporary backup after a successful restore. If it can’t identify a conflicting file, it leaves that file in place and lets you know.

<a name="upgrade-en"></a>

### Download and upgrade

For a fresh installation, download the [ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.zip) or [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3.7z) archive. Both contain the same program. Extract it to a new writable folder and run `GameTranslator.exe`. The [source archive](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/Fusion-1.5.3-Source.zip) is for developers. Online translation sends text to your selected provider, which may charge for requests.

**Upgrading from 1.3.0 or another earlier version? Back up and copy both `data` and `译文` before starting the new version for the first time.**

1. Check the data location in the old version’s settings. Close Fusion and your games. Back up the entire data folder and the old `译文` folder. In a standard portable installation, both sit beside the executable. If you changed the data location, use the folder shown in Settings.
2. Extract the new release to a separate folder. Copy the contents of the old data folder into the new `data` folder. This brings over your library, settings, translation progress and caches. Check for `data/settings.json`, with only one `data` folder in the path.
3. Copy the entire `译文` folder, including its per-game JSON files, next to the new executable. **Keep the Chinese folder name exactly as shown. Place `译文` alongside `data`.** Skip this step if the old version never created a `译文` folder.
4. Run Fusion under the same Windows account and check your library, translation profiles and existing translations. Changing PCs or Windows accounts may require you to enter API keys again.

```text
Fusion-1.5.3/
├── GameTranslator.exe
├── data/
│   └── settings.json
└── 译文/
    └── Per-game folders and JSON files
```

> Keep the new executable, runtimes and `data-location.json` in place. Avoid merging two data folders that have both been in use. To roll back, use your separate backup from before the upgrade. If you’ve selected Polish, opening that data in 1.2 Beta or earlier can mix Chinese translations into it.

### Testing and known limitations

- **Steam.** Selected Ren’Py, RPG Maker MV/MZ, Unity Mono, Unity IL2CPP x64, Godot 3/4, Unreal, GameMaker VM and Defold games support this launch option. We tested Steam launches and confirmed in-game Chinese text using local translations in selected games. Playtime credit and achievement unlocks haven’t been independently verified. WOLF RPG requires additional launch options and still needs a compatible Steam title for testing.
- **Visual novels.** Current support focuses on plain KAG3 scripts in KiriKiri 2/Z and plain PF6/ASB resources in Artemis. We tested consecutive lines in one game per engine. For other script formats, Fusion may only identify the engine or read some of the text ahead of time.
- **What appears on screen.** Text in images, special fonts and custom drawing can still cause missing translations. Slow replies may leave the original text visible briefly. Save before quitting, as some games can report errors on exit. Game modification remains experimental. Back up your saves before using it.

[Release notes and test results](https://github.com/zsbnt571/Game-AI-Translator/tree/main/docs/releases/1.5.3) · [SHA-256 checksums](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.5.3/SHA256SUMS.txt)
