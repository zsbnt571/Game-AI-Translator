<p align="center">
  <a href="#fusion--免费开源的-windows-游戏翻译工具" title="返回顶部"><img src="assets/lang/zh-active.svg" alt="简体中文（当前语言）"></a>
  <a href="README.en.md" title="English"><img src="assets/lang/en.svg" alt="English"></a>
  <a href="README.ru.md" title="Русский"><img src="assets/lang/ru.svg" alt="Русский"></a>
</p>

# Fusion · 免费开源的 Windows 游戏翻译工具

<p align="center">
  <a href="https://discord.gg/vZXQ5SYyQW"><img src="assets/discord-zh.svg" alt="加入 Fusion Discord 社区" width="294" height="48"></a>
</p>

能提前读到的对白，先翻好再玩。遇到预译时没读到的句子，Fusion 会优先翻译当前画面里能读到的内容。写在图片上的字，也可以框选截图来翻。

![日文视觉小说的对白与菜单切换为简体中文](assets/fusion-cover-zh.gif)

**[Windows x64 · ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0.zip)** · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0.7z) · [源码包](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0-Source.zip) · [发布说明](https://github.com/zsbnt571/Game-AI-Translator/releases/tag/v1.3.0) · [多语言演示（英文）](https://youtu.be/U2oFn84pZU8)

Fusion 1.3.0 正式版。动图采用原创场景、示例译文和 Fusion 界面局部，操作过程经过剪辑。

## 第一次使用

1. ZIP 和 7z 任选一份，完整解压到新文件夹，运行 **GameTranslator.exe**。旧版用户先阅读[升级步骤](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.3.0/RELEASE-NOTES-1.3.0.md)并备份数据。
2. 选择目标语言。谷歌和必应的免费翻译无需密钥，也可以在「设置 → 翻译方案」里接入自己的 API 或本地模型。
3. 把游戏主程序拖进游戏库，打开游戏翻译页。支持的游戏可以点击「翻译并启动」，也可以先准备译文。

## 提前翻好，边玩边补

车站的目的地在预译时就读到了，玩到这里直接显示「星港，对吧？」。车票掉了以后，乘务员临时喊出的那句话，等游戏显示、Fusion 读到时再优先补翻。

![Fusion 预译表和游戏对白同步演示，预译没有读到的内容在游戏中实时补翻](assets/fusion-overview-zh.gif)

支持 Ren’Py、RPG Maker、Unity、Unreal Engine、Godot、GameMaker、WOLF RPG Editor 等引擎。每款游戏能用的功能以翻译页为准。遇到图片里的路牌或菜单，可以试试截图翻译。

## 每款游戏都可以单独设置

选翻译方案、换提示词、组合词库。想让一个地点始终用同一个译名，可以在游戏专属术语里修改，先看哪些对白会受影响。**游戏专属术语优先于词库。** 校对完的译文也可以导出分享。

界面语言和翻译目标可以分开选。游戏、笔记、截图和保存的译文都在同一个游戏库里。

使用在线服务时，待翻译文本会发送给服务商。免费服务可能限流，付费服务按服务商标准计费。本地模型需要自行准备并启动兼容服务。

## 操作演示

<details>
<summary>拖入游戏</summary>

![拖入游戏](assets/fusion-import-zh.gif)

</details>

<details>
<summary>翻译并启动，实时补翻新对白</summary>

![翻译并启动，实时补翻新对白](assets/fusion-launch-zh.gif)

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
<summary>免费翻译、自选 API 与本地模型</summary>

![免费翻译、自选 API 与本地模型](assets/fusion-models-zh.gif)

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
<summary>界面语言和目标语言分开选（英文演示）</summary>

![界面语言和目标语言分开选](assets/fusion-languages-en.gif)

</details>

## 1.3 更新与升级说明

- **界面**　新的游戏库和设置界面正式启用。可以在库中切换封面和列表视图，从设置侧栏搜索选项。
- **语言**　界面和翻译目标都能选择波兰语，两项可以分别设置。首次启动也能跟随波兰语系统。
- **角色**　调整角色性别后，可以只重翻相关句子。也可以先试翻，比较不同表达，试翻结果不会覆盖已保存的译文。使用收费方案试翻仍可能计费。
- **游戏文字**　改进数字与单词混排的识别。Unreal 交互提示中，已翻译的名字旁边仍可识别动作文字。Unity 离线预译可读到更多对白字段。WOLF RPG 能处理末尾带空行的部分单行提示。

**选过波兰语后，不要再用 1.2 Beta 或更早的版本打开同一份数据。** 旧版会把波兰语当成中文，导致两种译文混在一起。要回退，请使用升级前的独立备份。

[升级步骤与实测范围](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.3.0/RELEASE-NOTES-1.3.0.md) · [编译说明](https://github.com/zsbnt571/Game-AI-Translator/blob/main/docs/releases/1.3.0/BUILD.md) · [许可](https://github.com/zsbnt571/Game-AI-Translator/blob/main/LICENSE)

## 已知限制

- AI 工具暂未开放。游戏修改仍是实验功能，使用前请备份存档。
- 少数 Unity Mono 游戏退出时可能报错。测试中未发现已保存的译文受损，也未观察到存档损坏。退出前请先存档，未保存的进度无法保证。
- WOLF RPG 中部分图片上的字仍无法翻译。个别说明框需等游戏自行重画。
- 引擎识别成功不代表每页都能翻译。字体、图片文字、受保护资源和自定义绘制都会影响显示。

欢迎在 [Fusion Discord 社区](https://discord.gg/vZXQ5SYyQW) 分享游戏翻译设置、反馈兼容性问题或提出建议。

---

<p align="center">
  <a href="#fusion--免费开源的-windows-游戏翻译工具" title="返回顶部"><img src="assets/lang/zh-active.svg" alt="简体中文（当前语言）"></a>
  <a href="README.en.md" title="English"><img src="assets/lang/en.svg" alt="English"></a>
  <a href="README.ru.md" title="Русский"><img src="assets/lang/ru.svg" alt="Русский"></a>
</p>
