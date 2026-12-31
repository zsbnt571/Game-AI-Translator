param(
    [Parameter(Mandatory=$true)][string]$ComponentSource,
    [Parameter(Mandatory=$true)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$budget = [IO.Compression.CompressionLevel]::Optimal
$pluginPath = 'BepInEx/plugins/FusionUnityEmbedded/FusionUnityEmbedded.dll'
$payloadDir = Join-Path $ComponentSource 'Plugin\UnityEmbedded\Resources'
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
function Read-Part($archive, $name) {
    $entry = $archive.GetEntry($name)
    $inputStream = $entry.Open()
    $bytes = New-Object IO.MemoryStream
    try { $inputStream.CopyTo($bytes); return ,$bytes.ToArray() }
    finally { $bytes.Dispose(); $inputStream.Dispose() }
}
function Get-Digest([byte[]]$bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') }
    finally { $sha.Dispose() }
}
# The unchanged section contains the embedded font assets from the previous
# compiled plugin. Only the compiler output before and after that section travels
# in the update. Both complete assembly hashes are checked before packaging.
$updates = [IO.Compression.ZipFile]::OpenRead((Join-Path $PSScriptRoot 'DisplayAssemblies.zip'))
try {
    $manifest = [Text.Encoding]::UTF8.GetString((Read-Part $updates 'assemblies.json')) | ConvertFrom-Json
    foreach ($item in $manifest) {
        # Both IL2CPP loaders carry the same AnyCPU plugin. Older display updates
        # only list the x64 archive. Verify both base and output hashes below.
        $targets = @($item.archives)
        if ($targets -contains 'UnityEmbeddedIl2Cpp64.zip' -and $targets -notcontains 'UnityEmbeddedIl2Cpp32.zip') {
            $targets += 'UnityEmbeddedIl2Cpp32.zip'
        }
        foreach ($name in $targets) {
            $original = Join-Path $payloadDir $name
            if ($name -in @('UnityEmbeddedMono64.zip','UnityEmbeddedMono32.zip')) { $original = Join-Path "$PSScriptRoot\Resources" $name }
            $destination = [IO.Path]::GetFullPath((Join-Path $OutputDirectory $name))
            if ($destination -eq [IO.Path]::GetFullPath($original)) { throw 'Payload outputs require a separate build directory.' }
            $temporary = $destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
            [IO.File]::Copy($original, $temporary)
            $archive = [IO.Compression.ZipFile]::Open($temporary,[IO.Compression.ZipArchiveMode]::Update)
            try {
                $prior = Read-Part $archive $pluginPath
                if ((Get-Digest $prior) -ne $item.original) { throw "Unexpected base assembly in $name" }
                $image = New-Object IO.MemoryStream
                try {
                    $head = Read-Part $updates ($item.runtime + '/head.bin')
                    $tail = Read-Part $updates ($item.runtime + '/tail.bin')
                    $image.Write($head,0,$head.Length)
                    $image.Write($prior,$item.offset,$item.count)
                    $image.Write($tail,0,$tail.Length)
                    if ((Get-Digest $image.ToArray()) -ne $item.compiled) { throw "Compiled assembly mismatch in $name" }
                    $entry = $archive.GetEntry($pluginPath)
                    $timestamp = $entry.LastWriteTime
                    $entry.Delete()
                    $entry = $archive.CreateEntry($pluginPath,$budget)
                    $entry.LastWriteTime = $timestamp
                    $output = $entry.Open()
                    try { $image.Position = 0; $image.CopyTo($output) } finally { $output.Dispose() }
                } finally { $image.Dispose() }
            } finally { $archive.Dispose() }
            if ([IO.File]::Exists($destination)) { [IO.File]::Replace($temporary,$destination,[NullString]::Value) }
            else { [IO.File]::Move($temporary,$destination) }
        }
    }
} finally { $updates.Dispose() }

# Index the finished archives, including the already verified display update.
# The desktop validates the exact archive identity before using these digests.
$packages = @{}
foreach ($name in 'UnityEmbeddedIl2Cpp32.zip','UnityEmbeddedIl2Cpp64.zip','UnityEmbeddedMono32.zip','UnityEmbeddedMono64.zip','UnityEmbeddedMono6.zip') {
    $path = Join-Path $OutputDirectory $name
    $entries = @{}
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $inputFile = [IO.File]::OpenRead($path)
        try {
            $key = [BitConverter]::ToString($hash.ComputeHash($inputFile)).Replace('-','')
            $inputFile.Position = 0
            $pack = [IO.Compression.ZipArchive]::new($inputFile,[IO.Compression.ZipArchiveMode]::Read,$true)
            try {
                foreach ($entry in $pack.Entries) {
                    if ($entry.FullName.EndsWith('/')) { continue }
                    if ($entries.ContainsKey($entry.FullName) -or $entry.Length -gt 96MB) { throw "Invalid package in $name" }
                    $content = $entry.Open()
                    try { $entries[$entry.FullName] = [BitConverter]::ToString($hash.ComputeHash($content)).Replace('-','') }
                    finally { $content.Dispose() }
                }
            } finally { $pack.Dispose() }
        } finally { $inputFile.Dispose() }
    } finally { $hash.Dispose() }
    $packages[$key] = $entries
}
$index = Join-Path $OutputDirectory 'UnityPackageIndex.json'
$temporaryIndex = $index + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
[IO.File]::WriteAllText($temporaryIndex,($packages | ConvertTo-Json -Depth 4 -Compress),[Text.UTF8Encoding]::new($false))
if ([IO.File]::Exists($index)) { [IO.File]::Replace($temporaryIndex,$index,[NullString]::Value) }
else { [IO.File]::Move($temporaryIndex,$index) }
