# Fusion 1.3.0 · Validation / 验收

Windows x64 · 4e1bb946df0ce9c6ba6e666d128a03cf2f62833e

## 中文

- 快速测试 99/99，完整测试 149/149。124 条识别与参照版一致。467,736 句旧译回放无变化或缺失，没有发送翻译服务请求。
- 10 种界面语言各离屏验收 126 个页面与尺寸组合。150% 缩放，输出 2160×1320 和 3840×2160。未检出未翻译的简中控件或文本溢出。语言自称、已安装字体名、字体样文按原样显示。
- 另按三种引擎占位状态核对 180 个画面，读回 3,550 条实际绘制文本，覆盖首页、列表、侧栏、搜索和标签筛选。设置分组使用名词，操作按钮保留动词。
- 扫描嵌套资源和调试元数据，还原源文件路径后未发现开发机目录。主程序和三个助手均通过无窗口参数校验。
- ZIP 和 7z 完整展开，各 8,768 个文件，逐文件大小和 SHA-256 相同。源码包 1,975 个文件逐项通过。发布包隐私与文档版本检查无命中。
- 通过无窗口读取器直接加载解压的程序集，使用合成数据检查新写入、重启和升级。分别从 1.1.241、1.2 Beta 的原版程序生成数据，整份复制到新的 data，读回设置、方案及测试密钥、游戏库和手改译文。
- 在源码包的独立副本中，以本机离线 NuGet 源和已有缓存编译主程序及三个辅助程序。新环境需按编译说明准备 SDK 和下载缺少的包。此验证未从源代码重建所有外部组件。
- 本次打包没有启动游戏。版本说明中的游戏范围来自开发阶段的测试记录。

## English

- Quick checks passed 99/99 and full checks 149/149. Recognition was unchanged for 124 entries. All 467,736 cached lines replayed without changes, missing entries or new provider requests.
- Each of ten interface languages was checked off screen across 126 page and size combinations at 150% scaling. No untranslated UI or text overflow was detected. Language names, font names and multilingual samples retain their original text.
- A further 180 renderings covered three engine states and 3,550 drawn strings in the library, sidebar, search and filters. Translation headings use nouns and action buttons retain verbs.
- Nested resources and reconstructed debug paths contained no local development directories. The main program and three helpers passed headless argument checks.
- Extracted ZIP and 7z contents matched by size and SHA-256 across 8,768 files. All 1,975 source files matched their manifest. No privacy or guide-version findings remained.
- A headless reader loaded the extracted application assembly to verify fresh writes, restarts and migration from 1.1.241 and 1.2 Beta in separate folders. Settings, profiles with a dummy credential, the library and a manual correction survived.
- The desktop program and three helpers compiled using a local NuGet feed and cached dependencies. A clean environment needs the SDK and missing packages. External components were not all rebuilt from source.
- No games were launched during packaging. The release notes describe earlier development tests.
