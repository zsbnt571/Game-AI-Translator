# Fusion 1.2 Beta · Windows x64

[下载程序 / Download app](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/Fusion-1.2.0-beta.zip) · [完整源码包 / Full source package](https://github.com/zsbnt571/Game-AI-Translator/releases/download/v1.2.0-beta/Fusion-1.2.0-beta-Source.zip) · [更新说明 / Release notes](docs/releases/1.2.0-beta/release-body-1.2.0-beta.md)

构建请下载完整源码包，其中包含预编译组件和字体。To build the desktop app, download the full source package including its prebuilt components and fonts.

# Fusion 1.2 Beta source for Windows x64

在装有 Python 3 和 .NET SDK 10.0.103 的 Windows x64 上，从源码根目录运行 PowerShell 脚本 tools/Build-Desktop.ps1。首次还原需要 NuGet.org 或已有的同版本包缓存。Unreal 目录读取器用 CUE4Parse 1.2.2.202609、Microsoft.Bcl.Memory 9.0.14 和 .NET 10 对应架构的运行包。此源码包包含桌面应用、现成的互操作组件、所需字体和第三方许可。开发者构建输出在 Build/Publish；随包 Python、OCR 和去背景模型来自完整 Windows 程序包。

On Windows x64, install Python 3 and .NET SDK 10.0.103 and run tools/Build-Desktop.ps1 from the source root in PowerShell. Initial restore needs the matching NuGet packages online or already cached. The Unreal catalog reader requires CUE4Parse 1.2.2.202609, Microsoft.Bcl.Memory 9.0.14 and matching .NET 10 runtime packs. The archive includes the desktop source, prebuilt interoperability components, font assets and third-party notices. Build/Publish is the developer output. Get the Python runtime, OCR and inpainting models from the full Windows binary package.
