param([string]$FontDirectory = (Join-Path $PSScriptRoot 'FontAssets'))
$ErrorActionPreference = 'Stop'
$index = Get-Content -LiteralPath (Join-Path $FontDirectory 'font-index.json') -Encoding UTF8 -Raw | ConvertFrom-Json
if (-not $index.pages -or -not $index.glyphs) { throw 'Missing TMP font index pages or glyphs.' }
for ($i = 0; $i -lt $index.pages.Count; $i++) {
    $page = $index.pages[$i]
    $expectedName = 'page-{0:00}.sdf.gz' -f $i
    if ($page.file -cne $expectedName) { throw "Unexpected TMP font page name: $($page.file)" }
    $file = Join-Path $FontDirectory $expectedName
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing TMP font page: $file" }
    $stream = [IO.File]::OpenRead($file)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
    finally { $sha.Dispose(); $stream.Dispose() }
    if ($digest -ne $page.sha256) {
        throw "TMP font page checksum mismatch: $file"
    }
}
