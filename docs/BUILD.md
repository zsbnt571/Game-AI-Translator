# Fusion 1.3.0 · Build

在 Windows x64 安装 PowerShell 7、Python 3.11 或更高版本和 global.json 指定的 .NET SDK 10.0.103。在完整源码包根目录运行下方命令。构建需要 NuGet 还原，包括 CUE4Parse、Microsoft.Bcl.Memory 和 .NET 运行时包。缺少缓存时需要连接 NuGet。主程序和辅助程序分别输出到 Build/Publish 与 Build/Helpers。源码包包含经过筛选的预编译组件。此脚本不组装 OCR 环境，也不从头重编全部第三方依赖。游戏和引擎专有引用文件不随包分发。

~~~powershell
pwsh -NoProfile -File ./tools/Build-Desktop.ps1
~~~
