# Fusion 1.12.0 · 编译

在 Windows x64 准备 PowerShell 7、Python 3.11 或更高版本，以及 global.json 指定的 .NET SDK 10.0.103。完整解压本次源码包，在新的源码目录执行以下命令。

~~~powershell
pwsh -NoProfile -File ./tools/Build-Desktop.ps1
~~~

依赖由 NuGet 还原。主程序位于 Build/Publish，三个独立辅助程序位于 Build/Helpers。部分组件为预编译输入。开发输出不含完整 OCR 环境及所有便携版资源。使用成品请下载发布页的 Windows x64 程序包。可选的 Galgame 组件另行获取，参见[版本说明](RELEASE-NOTES-1.12.0.md)。
