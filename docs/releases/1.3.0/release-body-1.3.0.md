这是 Fusion 1.3.0 正式版。作者在开发期间用真实游戏做过测试。按游戏库记录去重，124 条有启动记录，其中 123 条有窗口证据，116 条建立过翻译会话。数字反映实际到达的步骤，不代表全部通关或每一页都验证过。

Windows x64 请在 `Fusion-1.3.0.zip` 和 `Fusion-1.3.0.7z` 中任选一份，解压后运行 `GameTranslator.exe`。两种格式内容相同。开发者请下载 `Fusion-1.3.0-Source.zip`。可使用 `SHA256SUMS.txt` 校验附件。

## 从 1.2 Beta 升级能看到什么

- **界面**　新的游戏库和设置界面正式启用。可以在库中切换封面和列表视图，从设置侧栏搜索选项。
- **语言**　界面和翻译目标都能选择波兰语，两项可以分别设置。首次启动也能跟随波兰语系统。
- **角色**　调整角色性别后，可以只重翻相关句子。也可以先试翻，比较不同表达，试翻结果不会覆盖已保存的译文。使用收费方案试翻仍可能计费。
- **游戏文字**　改进数字与单词混排的识别。Unreal 交互提示中，已翻译的名字旁边仍可识别动作文字。Unity 离线预译可读到更多对白字段。WOLF RPG 能处理末尾带空行的部分单行提示。

## 从 1.2 Beta 或 1.1.241 升级

**选过波兰语后，不要再用 1.2 Beta 或更早的版本打开同一份数据。** 旧版会把波兰语当成中文，导致两种译文混在一起。要回退，请使用升级前的独立备份。

1. 在旧版的设置中确认数据位置，然后完全退出 Fusion 和游戏。把原数据目录完整备份。1.2 Beta 和 1.1.241 的公开便携包默认都用程序旁的 `data`，改过位置就用实际目录。
2. 任选 ZIP 或 7z，完整解压到新的可写文件夹。第一次启动前，把旧数据目录的**全部内容**复制到新版本 `GameTranslator.exe` 旁的 `data`，必要时新建。确认是 `data/settings.json`，不要多套一层 `data`。不要复制旧程序、运行库或 `data-location.json`，不要合并两份已有的数据库。
3. 用原 Windows 帐户启动新版，核对设置、翻译方案、游戏库和译文。游戏应留在原路径。换电脑或帐户后可能要重新输入接口密钥。

## 已知限制

- AI 工具暂未开放。游戏修改仍是实验功能，使用前请备份存档。
- 少数 Unity Mono 游戏（例如旧版 TaffyTales）退出时可能报错。测试中未发现已保存的译文受损，也未观察到存档损坏。退出前请先存档，未保存的进度无法保证。
- WOLF RPG 中部分图片上的字仍无法翻译。个别说明框需等游戏自行重画。
- 引擎识别成功不代表每页都能翻译。字体、图片文字、受保护资源和自定义绘制都会影响显示。

## English

Fusion 1.3.0 is a stable release. The author tested real games during development. Across 124 distinct library entries with launch records, 123 had window evidence and 116 established translation sessions. These counts describe test coverage. They do not imply full playthroughs or verification of every screen.

For Windows x64, choose either `Fusion-1.3.0.zip` or `Fusion-1.3.0.7z`. Both contain the same files. Extract and run `GameTranslator.exe`. Developers can use `Fusion-1.3.0-Source.zip`. Verify downloads against `SHA256SUMS.txt`.

### Changes since 1.2 Beta

- **Interface** — The redesigned library and settings are now standard. Switch between covers and lists, or search from the settings sidebar.
- **Languages** — Choose Polish independently for the interface and the translation target. A Polish system locale is recognized on first launch.
- **Characters** — After changing a character’s gender, retranslate just the relevant lines. Try a translation first without overwriting saved text. Paid providers can still charge for previews.
- **Game text** — Improved handling of words mixed with numbers. Unreal interaction prompts can detect an action beside a name that is already translated. Unity offline translation reads more dialogue fields. WOLF RPG handles some one-line hints with trailing blank rows.

### Upgrading from 1.2 Beta or 1.1.241

**After selecting Polish, never open the same data with 1.2 Beta or an earlier build.** Older builds treat Polish as Chinese and can mix translations. To roll back, use a separate backup from before the upgrade.

1. Check the data location in the old settings, quit Fusion and your games, then back up the entire data folder. Both public portable packages (1.2 Beta and 1.1.241) default to `data` beside the executable. Use the actual folder if you moved it.
2. Extract either archive into a new writable folder. Before launching, copy the **contents** of the old data folder into `data` beside the new `GameTranslator.exe`. Create it if necessary. Check for `data/settings.json`, with no extra `data` level. Leave the old executable, runtimes and `data-location.json` behind. Do not merge populated folders.
3. Start Fusion under the same Windows account. Check settings, profiles, library and translations. Keep games at their previous paths. A different PC or account may require re-entering API keys.

### Known limitations

- AI tools are unavailable. Game editing is experimental. Back up saves before using it.
- Some Unity Mono games, including older builds of TaffyTales, may report an error on exit. We saw no damage to saved translations or game saves in testing. Save before quitting. Unsaved progress is at risk.
- Some text drawn on images in WOLF RPG cannot be translated. A help box may have to wait for the game to redraw it.
- Engine detection does not guarantee coverage of every screen. Fonts, image text, protected resources and custom rendering can limit what appears.
