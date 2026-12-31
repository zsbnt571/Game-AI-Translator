# Windows x64. Run with PowerShell 7 in the same SDK environment used for publish.
# Embed the relative DLL name in the official native .NET apphost. No wrapper process.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Published,
    [Parameter(Mandatory)] [string] $Destination,
    [string] $RuntimeVersion = '8.0.33'
)
$ErrorActionPreference = 'Stop'
$folder = (Resolve-Path -LiteralPath $Published).ProviderPath
$dll = Join-Path $folder 'GameTranslator.dll'
$version = (& dotnet --version).Trim()
$sdk = Join-Path (Split-Path -Parent (Get-Command dotnet.exe).Source) "sdk\$version"
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
$hostFile = Join-Path $packages "microsoft.netcore.app.host.win-x64\$RuntimeVersion\runtimes\win-x64\native\apphost.exe"
$publishedHost = Join-Path $folder 'GameTranslator.exe'
foreach ($file in @($hostFile, $dll, $publishedHost)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing build prerequisite $file" }
}
$output = [IO.Path]::GetFullPath($Destination)
if ([IO.Path]::GetFileName($output) -ne 'Fusion.exe' -or (Test-Path -LiteralPath $output)) { throw 'Choose a new Fusion.exe destination' }
$null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
$null = [Reflection.Assembly]::LoadFrom((Join-Path $sdk 'Microsoft.NET.HostModel.dll'))
[Microsoft.NET.HostModel.AppHost.HostWriter]::CreateAppHost($hostFile,$output,'app\GameTranslator.dll',$true,$dll)
if ((Get-Item -LiteralPath $output).VersionInfo.FileVersion -ne (Get-Item -LiteralPath $publishedHost).VersionInfo.FileVersion) {
    throw 'Launcher version does not match the published program'
}
(Get-Item -LiteralPath $output).VersionInfo | Select-Object FileVersion, ProductName, ProductVersion
