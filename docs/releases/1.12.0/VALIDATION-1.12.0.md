# Fusion 1.12.0 · Windows x64

程序 ZIP 和 7z 分别解压，8,768 份文件的路径和 SHA-256 逐一相符。公开源码包含 2,136 份文件。将源码包解压到空目录编译后，主程序集的 SHA-256 与便携程序包一致。公开版自动检查通过 184 项快速检查和 231 项完整检查。完整检查未使用私人游戏库。该结果仅描述本次测试范围。

Each portable archive was unpacked independently. All 8,768 paths and file hashes matched. Building a fresh extraction of the 2,136-file source ZIP reproduced the packaged main assembly with the same SHA-256. The public binary passed 184 quick and 231 full automated checks without using a private library. These checks do not establish game compatibility or cover a first launch of the extracted app.

[SHA-256](SHA256SUMS.txt) · [Source snapshot](https://github.com/zsbnt571/Game-AI-Translator/tree/d0bc308dd409f7d8b76f9a9771251e8d8e390141) · [Per-file manifests](manifests)

完整解压 Fusion 即可在支持的游戏中尝试吉里吉里和 Artemis 的实时内嵌。两份 Windows 程序包内的组件均与上游原包一致。使用本版组件检测代码独立测试，两份文件都能识别，缺失文件和同大小的损坏文件均未通过。程序源代码与 v1.12.0 标签一致。此次同步更新了发布分支和源码 ZIP 中的文档及校验清单。

Both Windows downloads include the original [LunaTranslator v12.1.4.12](https://github.com/HIllya51/LunaTranslator/releases/tag/v12.1.4.12) archive. The component check from Fusion's source accepted both copies and rejected a missing file and a same-size corrupted file. The source ZIP and release branch update the documentation and manifest only. The program code matches the v1.12.0 tag.

[组件源码 / Component source](https://github.com/HIllya51/LunaTranslator/tree/0266c8402cce6ea6d7e51d0398fb1cd1ddf9177b) · [校验记录 / Package details](PACKAGE-VERIFICATION.json)
