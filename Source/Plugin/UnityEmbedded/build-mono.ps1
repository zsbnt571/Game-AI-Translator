param([string]$OutputDirectory = "$PSScriptRoot\..\..\..\Build\UnityEmbedded\Mono",[string]$FrameworkReferenceRoot = '',[string]$UnityReferencePath = '')
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'VerifyFontAssets.ps1')
$pluginRoot=Split-Path $PSScriptRoot
$compiler='C:\Program Files\dotnet\sdk\10.0.103\Roslyn\bincore\csc.dll'
$referenceRoot=Join-Path $pluginRoot 'References'
$frameworkRoot=if($FrameworkReferenceRoot){$FrameworkReferenceRoot}else{$referenceRoot}
$references=@('mscorlib.dll','System.dll','System.Core.dll') | ForEach-Object {Join-Path $frameworkRoot $_}
$references+=if($UnityReferencePath){$UnityReferencePath}else{Join-Path $referenceRoot 'UnityEngine.dll'}
$references+=Join-Path $referenceRoot 'BepInEx.dll'
$references+=Join-Path $pluginRoot 'CloudMeadow\References\0Harmony.dll'
foreach($reference in $references){if(-not(Test-Path -LiteralPath $reference)){throw "Missing reference: $reference"}}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$arguments=@($compiler,'-nologo','-target:library','-langversion:latest','-nostdlib+','-optimize+','-deterministic+',"-out:$OutputDirectory\FusionUnityEmbedded.dll")
$arguments+=@($references | ForEach-Object {"-reference:$_"})
$arguments+=@('BridgeJson.cs','DisplayFields.cs','TextLookup.cs','UnityPipeStream.cs','UnityLaunchBootstrap175.cs','UnityBridgeRuntime.cs','UnityCharacterRuntime.cs','LegacyTextProjection.cs','BufferedTmpProjection.cs','CjkTextLayout.cs','LegacyTextRegion.cs','StaticTmpFonts.cs','FontGlyphs.cs','NativeTmpPreprocessor.cs','IncrementalTextState.cs','DisplaySourceHooks.cs','MonoPlugin.cs') | ForEach-Object {Join-Path $PSScriptRoot $_}
$arguments+=Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'FontAssets') -File | ForEach-Object {"-resource:$($_.FullName),Fusion.UnityEmbedded.FontAssets.$($_.Name)"}
& 'C:\Program Files\dotnet\dotnet.exe' @arguments
if($LASTEXITCODE -ne 0){throw 'Unity embedded Mono compilation failed.'}
