# Game AI Translator · Fusion 1.3

[简体中文](README.md) · [English](README.en.md) · [Русский](README.ru.md)

[Windows x64 · ZIP](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0.zip) · [7z](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0.7z) · [Source](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.3.0/Fusion-1.3.0-Source.zip)

当前公开版本：Fusion 1.3 · 正式版

Fusion 在 Windows 上管理游戏、翻译游戏内对白，也能对截图做文字识别和翻译。

## 开始使用

1. 任选一个程序包，完整解压到新目录，运行 `GameTranslator.exe`。
2. 在设置里选择界面语言，配置翻译方案和目标语言。使用在线服务前请核对服务商的费用和数据处理方式。
3. 在游戏库添加游戏并查看支持情况。也可以直接使用截图翻译。

- **界面**　新的游戏库和设置界面正式启用。可以在库中切换封面和列表视图，从设置侧栏搜索选项。
- **语言**　界面和翻译目标都能选择波兰语，两项可以分别设置。首次启动也能跟随波兰语系统。
- **角色**　调整角色性别后，可以只重翻相关句子。也可以先试翻，比较不同表达，试翻结果不会覆盖已保存的译文。使用收费方案试翻仍可能计费。
- **游戏文字**　改进数字与单词混排的识别。Unreal 交互提示中，已翻译的名字旁边仍可识别动作文字。Unity 离线预译可读到更多对白字段。WOLF RPG 能处理末尾带空行的部分单行提示。

**选过波兰语后，不要再用 1.2 Beta 或更早的版本打开同一份数据。** 旧版会把波兰语当成中文，导致两种译文混在一起。要回退，请使用升级前的独立备份。

[升级步骤与实测范围](docs/releases/1.3.0/RELEASE-NOTES-1.3.0.md) · [编译说明](docs/releases/1.3.0/BUILD.md) · [许可](LICENSE)

## 已知限制

- AI 工具暂未开放。游戏修改仍是实验功能，使用前请备份存档。
- 少数 Unity Mono 游戏（例如旧版 TaffyTales）退出时可能报错。测试中未发现已保存的译文受损，也未观察到存档损坏。退出前请先存档，未保存的进度无法保证。
- WOLF RPG 中部分图片上的字仍无法翻译。个别说明框需等游戏自行重画。
- 引擎识别成功不代表每页都能翻译。字体、图片文字、受保护资源和自定义绘制都会影响显示。
