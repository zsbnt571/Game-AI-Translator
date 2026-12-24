param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$sourceRoot = Split-Path -Parent $PSScriptRoot
$docs = Join-Path $sourceRoot 'docs'
$project = [xml](Get-Content -LiteralPath (Join-Path $sourceRoot 'Source/Screenshot/ScreenshotTranslationUiTester.csproj') -Raw)
$version = [string]($project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
if ($version -notmatch '^\d+\.\d+\.\d+(?:-beta)?$') { throw 'Missing release version' }
$files = @(Get-Content -LiteralPath (Join-Path $docs 'release-documents.txt') | Where-Object { $_ } | ForEach-Object { $_.Replace('{version}', $version) })
$releaseDocs = Join-Path $sourceRoot "packaging/$version/docs"
if (Test-Path -LiteralPath (Join-Path $sourceRoot 'packaging') -PathType Container) {
    $docs = $releaseDocs
}
foreach ($name in $files) {
    if ([IO.Path]::GetFileName($name) -ne $name -or !(Test-Path -LiteralPath (Join-Path $docs $name) -PathType Leaf)) {
        throw "Invalid release document $name"
    }
    if (!(Get-Content -LiteralPath (Join-Path $docs $name) -Raw).Contains($version)) {
        throw "Mismatched release document $name"
    }
}
$target = [IO.Directory]::CreateDirectory((Join-Path $Destination 'docs')).FullName
$unexpected = @(Get-ChildItem -LiteralPath $target -Force | Where-Object { $_.Name -notin $files })
if ($unexpected.Count) { throw 'The documentation staging directory contains unlisted files. Assemble in a clean output directory.' }
foreach ($name in $files) { Copy-Item -LiteralPath (Join-Path $docs $name) -Destination (Join-Path $target $name) }
