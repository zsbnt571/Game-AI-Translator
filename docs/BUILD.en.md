# Fusion 1.3.0 · Build

Use Windows x64, PowerShell 7, Python 3.11 or later and .NET SDK 10.0.103 as pinned in global.json. Run the command below in a fresh source extraction. NuGet restores packages including CUE4Parse, Microsoft.Bcl.Memory and .NET runtime packs. Missing packages require NuGet access. The desktop and helper outputs are Build/Publish and Build/Helpers. The source includes selected prebuilt components. This script does not assemble the OCR environment or rebuild every dependency. Proprietary game and engine references are excluded.

~~~powershell
pwsh -NoProfile -File ./tools/Build-Desktop.ps1
~~~
