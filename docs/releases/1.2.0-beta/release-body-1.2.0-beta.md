[下载 Windows x64 程序包 / Download for Windows x64](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/Fusion-1.2.0-beta.zip) · [English release notes](#english)

## 简体中文

从公开版 1.1.241 到现在，Fusion 新增了免密钥的谷歌和必应翻译，也改进了游戏内对白的显示。没有配置翻译方案也能直接开玩。遇到逐字出现的对白，提前匹配到的已有译文可以从第一个字起显示。

- **跟上当前对白。** 在支持的 RPG Maker MV/MZ 游戏中，Fusion 更容易识别逐字出现的整句，以及画在位图上的自定义对白。能提前匹配时，已有译文可以从首字显示。实时译文稍晚到达时，仍停留的那页可以直接补上。这里指游戏绘制的文字，静态图片上的文字仍需截图识别。分组选项可以连同提问翻译，游戏页会分别显示当前画面、预读和后台在处理什么。
- **免费翻译。** 在「翻译方案」里可以直接选谷歌或必应，无需密钥，两者都支持你设定的译名。没有配置其他可用方案时，默认使用免费谷歌。免费服务有时会限流，Fusion 会提示多久后再试；谷歌限流时，也可以手动换用必应。
- **AI 翻译和整款预译。** 使用支持流式接收的 API 时，先翻好并通过检查的句子可以先显示。整款游戏预译能同时处理多个批次，开始前可以查看预计费用。
- **按游戏调整翻译。** 角色性别在 1.1.241 已经可以设置。现在手动指定的性别可独立生效，适用于各目标语言，修改后可批量重译相关台词。选项上下文、是否照常翻译已自带目标语言的游戏也能按款设置。改术语前可查看影响的句子，并保留手改译文。
- **恢复连接和管理译文。** 支持的连接中断后会尝试重新接入。多行文字的控制符、空格和部分韩文助词处理得到修正。删除译文和卸载翻译组件有独立确认；Fusion 能识别更多自己安装的旧组件，更新前会核对归属并备份。游戏里可用快捷键保存翻译报告，默认 Ctrl+Shift+F12，可以改键。
- **找到常用入口。** 游戏详情首项是「游戏翻译」，安装组件和重试等入口集中在译文管理。设置左栏用 ★ 标出「外观」和「翻译方案」。八种非简体中文界面补齐了搜索提示，并缩短了部分过长按钮文字。
- **安装与截图。** 截图使用 RapidOCR，去掉了闲置的 Paddle 组件和部分调试文件。Windows 程序包完整解压约 1.45 GB，1.1.241 约 2.65 GB（十进制）。ZIP 里每个辅助程序都有自己需要的运行库。AI 工具暂未开放，游戏修改仍是实验功能。

### 从 1.1.241 升级

退出 Fusion。把新版解压到一个新文件夹。首次启动前，把旧程序旁边的整个 data 文件夹复制到新版 GameTranslator.exe 旁边，形成「新文件夹/data」。如果你自选过数据位置，请复制那个位置的实际数据文件夹，并在新程序旁命名为 data。保留旧文件夹，以便回退。在同一个 Windows 用户下打开新版，设置、翻译方案、游戏库和手改译文会一起带过来。游戏本体仍须位于库里记录的位置；换电脑或 Windows 用户时，受系统保护的密钥可能要重填。

## English

Since 1.1.241, Fusion has added keyless Google and Bing translation and improved how dialogue appears in games. You can start without setting up a translation profile. When Fusion recognizes a typewriter line early, its cached translation can appear from the first character.

- **Dialogue on screen.** In supported RPG Maker MV/MZ games, Fusion can match more typewriter dialogue and text drawn on bitmaps. A cached translation can appear from the first character when the line is identified early. A late translation can fill the page while it is still visible. Text baked into an image still needs screenshot OCR. Grouped choices can travel with their question. The game page distinguishes the current screen, upcoming lines and background work.
- **Free translation.** Select Google or Bing in Translation Profiles without entering an API key. Both support your custom terms. Fusion uses free Google translation when no other usable profile is configured. If a service rate-limits requests, Fusion shows how long to wait before retrying. You can switch to Bing manually if Google is rate-limited.
- **AI translation and pretranslation.** With a streaming-capable API, validated sentences can appear as they arrive. Game-wide pretranslation can run several batches at once and show an estimated cost before you start.
- **Per-game preferences.** Character gender settings already existed. A manual choice now applies independently across target languages, and affected dialogue can be retranslated in batches. Choice context and translation of games that already include the target language can be set per game. You can preview the lines affected by a term change and preserve manual translations.
- **Recovery and library tools.** Supported sessions attempt to reconnect after a disconnection. Multiline control codes, spacing and some Korean particles are handled more accurately. Deleting translations and uninstalling a component have separate confirmations. Fusion recognizes more of its older components and checks ownership and backups before updating them. Save a local translation report from a game with Ctrl+Shift+F12 by default, or change the shortcut.
- **Navigation.** Game Translation comes first on the detail page. Component installation and retry controls are grouped with translation management. A star marks Appearance and Translation Profiles in Settings. The glossary search hint is localized across the eight additional interface languages and several long captions are shorter.
- **Installation and screenshots.** Screenshots use RapidOCR. Removing the unused Paddle engine and some debug files reduces the fully extracted Windows package from about 2.65 GB to about 1.45 GB (decimal). Each bundled helper has its own runtime files in the ZIP. AI Tools are currently unavailable. Game modification remains experimental.

### Upgrade from 1.1.241

Close Fusion and extract the beta to a new folder. Before the first launch, copy the entire data folder from beside your old executable to the folder containing the new GameTranslator.exe. If you chose a different data location, copy the actual data directory there and name the copy data. Keep the old folder for rollback. On the same Windows account, settings, translation profiles, library entries and manual translations carry over. Games must still be at their recorded locations. Credentials protected by Windows may need to be entered again on a different PC or Windows account.

## 下载 / Downloads

- [Windows x64 程序包 / Windows x64 app](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/Fusion-1.2.0-beta.zip)
- [源码包 / Developer source package](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/Fusion-1.2.0-beta-Source.zip)

[完整中英文更新清单 / Bilingual changelog](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/CUMULATIVE-CHANGES-1.2.0-beta.md) · [SHA-256](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/SHA256SUMS.txt)
