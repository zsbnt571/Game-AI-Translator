# Fusion 1.1.241 · 发布包核验 / Release verification

| 文件 / File | 字节 / Bytes | 包内文件 / Files |
|---|---:|---:|
| Fusion-1.1.241.zip | 1,204,171,423 | 21,377 |
| Fusion-1.1.241-Source.zip | 215,042,623 | 1,940 |

## 中文

从筛选后的源码重新编译了 Windows x64 桌面程序。复用了前一公开版的第三方运行环境和许可证。公开源码和二进制已去除本机专属的版本后缀与诊断路径。桌面程序集的 82 项嵌入资源均已核对，其中两项的差异来自引擎组件的构建路径脱敏。

逐项解压了两个 ZIP，并对每个文件核对大小和 SHA-256。将 Windows 包完整解压到独立目录，用合成数据执行首次写入和再次启动读回，两次均通过，翻译接口请求为零。另行核对了默认便携数据和 AI 对话目录的解析。

压缩包通过文件清单和内容检查，范围包括嵌套 ZIP 和嵌入组件。第三方组件中的示例证书、测试字符串和原作者构建标记已对照前一公开发布的文件核实。发布包中未发现本机用户资料、游戏库、游戏文件、存档、私人译文、聊天记录、个人 API 密钥或私人仓库历史。本次验包使用无界面测试，游戏内表现仍取决于具体引擎与游戏。

## English

The Windows x64 desktop application was rebuilt from the filtered source snapshot. The package retains third-party runtimes and licenses from the previous public release. Machine-specific version suffixes and diagnostic paths were removed from the public source and binaries. All 82 embedded resources were checked. Two engine resources differ because local build paths were removed.

Both ZIPs were decompressed entry by entry. File lengths and SHA-256 hashes were checked against the manifests. The Windows archive was also extracted to an isolated folder. A first-run write and a second-run readback passed using synthetic data, with zero translation requests. Default portable data and chat path resolution were checked separately.

Checks covered archive paths, contents, nested ZIPs and embedded components. Example certificates, test strings and upstream build markers in third-party dependencies were matched against the previous public assets. The archives showed no local user profile, personal game library, game files, saves, private translations, chat history, personal API keys or private repository history. Package tests were headless. In-game behavior depends on the game and its engine.
