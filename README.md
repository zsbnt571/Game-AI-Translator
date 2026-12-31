<p align="center">
  <a href="#fusion--免费开源的-windows-游戏翻译工具" title="返回顶部"><img src="assets/lang/zh-active.svg" alt="简体中文（当前语言）"></a>
  <a href="README.en.md" title="English"><img src="assets/lang/en.svg" alt="English"></a>
</p>

# Fusion · 免费开源的 Windows 游戏翻译工具

<p align="center">
  <a href="https://discord.gg/vZXQ5SYyQW"><img src="assets/discord-zh.svg" alt="加入 Fusion Discord 社区" width="294" height="48"></a>
  <a href="#qq-group"><img src="assets/qq-zh.svg" alt="QQ 群 1137099139" width="222" height="48"></a>
</p>

能提前读到的对白，先翻好再玩。遇到预译时没读到的句子，Fusion 会优先翻译当前画面里能读到的内容。写在图片上的字，也可以框选截图来翻。

![跨年夜的邀请从日文切换为中文](assets/v1.12.0/lantern-zh.gif)

**[Windows x64 · ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.zip)** · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.7z) · [源码包](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0-Source.zip) · [发布说明](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.12.0) · [1.3 多语言演示（英文）](https://youtu.be/U2oFn84pZU8)

Fusion 1.12.0 正式版。动图采用原创场景、示例译文和 Fusion 界面局部，操作过程经过剪辑。

**从 1.5.3 升级？** 先备份 `data` 和 `译文`，在新目录运行 **Fusion.exe**。[先看升级步骤](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.12.0#user-content-upgrade-zh)

## 第一次使用

1. ZIP 和 7z 任选一份，完整解压到新文件夹，运行 **Fusion.exe**。旧版用户先阅读[升级步骤](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.12.0/RELEASE-NOTES-1.12.0.md)并备份数据。
2. 在「设置 → 翻译方案 → 连接」配置自己的翻译 API 或已启动的兼容本地模型。在「翻译内容」选择目标语言并保存。**内置谷歌翻译和必应翻译目前暂不可用。**
3. 把游戏主程序拖进游戏库，打开游戏翻译页。支持的游戏可以点击「翻译并启动」，也可以先准备译文。

## 提前翻好，边玩边补

映雪说“下雪了呢。”时，Fusion 优先翻译当前对白。等你读完这句，后面的“快看，末班车来了。”已经准备好了。遇到剧情分支时，会等你做出选择。

![先翻当前对白，再准备下一句](assets/v1.12.0/priority-zh.gif)

支持 Ren’Py、RPG Maker、Unity、Unreal Engine、Godot、GameMaker、WOLF RPG Editor 等引擎。每款游戏能用的功能以翻译页为准。遇到图片里的路牌或菜单，可以试试截图翻译。

## 每款游戏都可以单独设置

选翻译方案、换提示词、组合词库。想让一个地点始终用同一个译名，可以在游戏专属术语里修改，先看哪些对白会受影响。**游戏专属术语优先于词库。** 校对完的译文也可以导出分享。

界面语言和翻译目标可以分开选，现在有 11 种语言，包括新增的巴西葡萄牙语。游戏、笔记、截图和保存的译文都在同一个游戏库里。

使用在线服务时，待翻译文本会发送给服务商。请查看服务商的用量限制和收费标准。本地模型需要自行准备并启动兼容服务。

## 1.12.0 操作演示

**游戏更新了，之前的翻译还能用吗？** 保持原文语言不变，重新扫描后选「只预译新增」。动图里的八句译文都保留下来，只需处理三句新对白。

<details>
<summary>更新后只预译新增的对白</summary>

![更新后只预译新增的对白](assets/v1.12.0/new-lines-zh.gif)

</details>

<details>
<summary>新增巴西葡萄牙语，单独设置界面和译文</summary>

在「设置 → 翻译方案 → 翻译内容」保存目标语言。只改界面时，到「设置 → 软件通用 → 界面语言」选择 Português (Brasil) 并保存。下图以英文界面演示。

![新增巴西葡萄牙语，单独设置界面和译文](assets/v1.12.0/portuguese-en.gif)

</details>

<details>
<summary>按原文查找漏译，单独补翻一条提示</summary>

![按原文查找漏译，单独补翻一条提示](assets/v1.12.0/find-zh.gif)

</details>

<details>
<summary>核对同一角色的不同译名，手动更正并保存</summary>

![核对同一角色的不同译名，手动更正并保存](assets/v1.12.0/review-zh.gif)

</details>

<details>
<summary>启用本地词库，看赛车菜单变成中文</summary>

![启用本地词库，看赛车菜单变成中文](assets/v1.12.0/glossary-zh.gif)

英文演示使用自建的赛车菜单示例。 [English → Português (Brasil) · JSON](assets/v1.12.0/Race-menus-en-pt-BR.json)

</details>

<details>
<summary>换硬盘后找回游戏、关联新版、从回收站恢复卡片</summary>

![换硬盘后找回游戏、关联新版、从回收站恢复卡片](assets/v1.12.0/library-zh.gif)

</details>

<details>
<summary>对比上浮、鼠标倾斜和三种动态边框</summary>

![对比上浮、鼠标倾斜和三种动态边框](assets/v1.12.0/covers-zh.gif)

</details>

## 常用操作演示

<details>
<summary>拖入游戏</summary>

![拖入游戏](assets/fusion-import-zh.gif)

</details>

<details>
<summary>从游戏详情页启动翻译，或通过 Steam 启动</summary>

![从游戏详情页启动翻译，或通过 Steam 启动](assets/v1.12.0/steam-zh.gif)

</details>

<details>
<summary>提前翻译，进入游戏后复用译文</summary>

![提前翻译，进入游戏后复用译文](assets/fusion-prepare-zh.gif)

</details>

<details>
<summary>框选画面，对照原图和译文</summary>

![框选画面，对照原图和译文](assets/fusion-ocr-zh.gif)

</details>

<details>
<summary>配置翻译 API 或本地模型</summary>

![在设置中找到翻译方案和连接](assets/v1.12.0/connection-zh.gif)

进入「设置 → 翻译方案 → 连接」填写服务地址和密钥，选择模型。使用本地模型时先启动兼容服务。保存后再启动游戏翻译。

</details>

<details>
<summary>修改游戏专属术语，预览受影响的句子</summary>

![修改游戏专属术语，预览受影响的句子](assets/fusion-terms-zh.gif)

</details>

<details>
<summary>组合使用多个词库</summary>

![组合使用多个词库](assets/fusion-packs-zh.gif)

</details>

<details>
<summary>1.3 经典演示 · 游戏对白与菜单</summary>

![日文视觉小说的对白与菜单切换为简体中文](assets/fusion-cover-zh.gif)

</details>

## 继续使用 1.5.3 的常用功能

- **通过 Steam 翻译启动。** 支持的 Steam 安装版游戏会显示独立按钮。保留原有本地启动方式，跨盘安装也能识别。
- **减少对白漏句。** 修复部分短句被跳过和单句写入失败影响后续对白的问题。可以在游戏运行时切换翻译服务。
- **常用界面词本地翻译。** 包含 485 条英语和 310 条日语游戏界面词条，目标语言为简体中文。可以对比词库，并查看哪个译法优先。
- **搬家后沿用原记录。** 从导入菜单批量重新定位游戏。新版游戏可以接回原记录，沿用封面、设置和匹配的译文。游戏存档请单独备份。

## 升级到 1.12.0

1. **首次使用**　[ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.zip) 和 [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/Fusion-1.12.0.7z) 选一个即可。完整解压到新的可写目录，双击根目录的 **Fusion.exe**。源码包用于开发。
2. **从 1.5.3 升级**　先在旧版确认实际数据位置，退出游戏和 Fusion，完整备份旧目录，尤其是 `data` 和 `译文`。首次打开新版前，把旧数据目录的**内容**复制到新版 `data`，避免套成 `data/data`。旧版如果有独立的 `译文`，把整个文件夹复制到新版 `Fusion.exe` 旁，与 `data` 同级。请勿覆盖旧程序，也不要复制旧版 `data-location.json`。
3. 首次启动会按游戏整理资料，大库需要一点时间。无法确定归属的文件会留在原处或 `data/exports`。确认游戏库、封面、译文和设置正常后，仍建议保留旧备份。不要让两个版本同时写入一份数据。回退时请使用原备份。**游戏自身存档请单独备份，Fusion 不会替你迁移存档。**

[**查看 1.12.0 源码**](https://github.com/zsbnt571/Game-AI-Translator/tree/v1.12.0) · [SHA-256](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.12.0/SHA256SUMS.txt)

**选过波兰语后，不要再用 1.2 Beta 或更早的版本打开同一份数据。** 旧版会把波兰语当成中文，导致两种译文混在一起。要回退，请使用升级前的独立备份。

[完整公告与升级步骤](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.12.0/RELEASE-NOTES-1.12.0.md) · [编译说明](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.12.0/BUILD.md) · [许可](https://github.com/zsbnt571/Game-AI-Translator/blob/main/LICENSE)

## 已知限制

- 吉里吉里（KiriKiri 2 / Z）和 Artemis 的原框翻译仍在测试。需要时，下载 [LunaTranslator 官方 v12.1.4.12](https://github.com/HIllya51/LunaTranslator/releases/tag/v12.1.4.12) 的 `LunaTranslator_x64.zip`，不解压，放进 `app/tools/gal/`。

- AI 工具暂未开放。游戏修改仍是实验功能，使用前请备份存档。
- 少数 Unity Mono 游戏退出时可能报错。测试中未发现已保存的译文受损，也未观察到存档损坏。退出前请先存档，未保存的进度无法保证。
- WOLF RPG 中部分图片上的字仍无法翻译。个别说明框需等游戏自行重画。
- 引擎识别成功不代表每页都能翻译。字体、图片文字、受保护资源和自定义绘制都会影响显示。

<a name="qq-group"></a>

欢迎在 [Fusion Discord 社区](https://discord.gg/vZXQ5SYyQW) 或 QQ 群 `1137099139` 分享翻译设置、反馈兼容性问题或提出建议。

---

<p align="center">
  <a href="#fusion--免费开源的-windows-游戏翻译工具" title="返回顶部"><img src="assets/lang/zh-active.svg" alt="简体中文（当前语言）"></a>
  <a href="README.en.md" title="English"><img src="assets/lang/en.svg" alt="English"></a>
</p>
