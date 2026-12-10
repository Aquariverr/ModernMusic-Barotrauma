param(
    [string]$GameDir,
    [string]$PreviousRelease
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'platform.ps1')
if (!$GameDir) { $GameDir = Get-DefaultGameDir }
$platform = Get-ModPlatform
$src = (Resolve-Path -LiteralPath (Join-Path (Split-Path $PSScriptRoot) 'dist/Modern Music')).Path
$game = (Resolve-Path -LiteralPath $GameDir).Path
$suffix = if ($IsWindows) { '.exe' } else { '' }
$required = @('filelist.xml', 'PluginInfo.xml', (Get-BridgeRelativePath $platform),
    'Assets/fonts/ui_sans.ttf', 'Assets/icons-pixel.png', 'Assets/icons-smooth.png')
$client = Test-Path -LiteralPath (Join-Path $game "Barotrauma$suffix") -PathType Leaf
$server = Test-Path -LiteralPath (Join-Path $game "DedicatedServer$suffix") -PathType Leaf
if (!$client -and !$server) { throw "Barotrauma or DedicatedServer executable not found in $game." }
if ($client) { $required += "$platform/Client/ModernMusic.dll" }
$required += "$platform/Server/ModernMusic.dll"
foreach ($theme in @('create', 'ae2', 'astral_sorcery', 'ars_nouveau')) {
    $required += "Assets/themes/$theme/panel.png"
    $required += "Assets/themes/$theme/panel.png.mcmeta"
}
foreach ($f in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $src $f) -PathType Leaf)) { throw "Incomplete build: $f" }
}
$mods = [IO.Directory]::CreateDirectory((Join-Path $game 'LocalMods')).FullName
$target = Join-Path $mods 'Modern Music'
$backup = $null
if (Test-Path -LiteralPath $target) {
    $same = $true
    foreach ($file in Get-ChildItem -LiteralPath $src -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath($src, $file.FullName)
        $existing = Join-Path $target $relative
        if (!(Test-Path -LiteralPath $existing -PathType Leaf) -or
            (Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $existing).Hash) {
            $same = $false
            break
        }
    }
    if ($same) { Write-Host "Already installed in $target"; return }
    if (!$PreviousRelease) { throw "To upgrade an existing installation, pass -PreviousRelease with its original ZIP." }
    if ((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected linked installation directory.' }
    $entries = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PreviousRelease).Path)
    try {
        $expected = @{}
        $releasePrefix = 'Modern Music/'
        foreach ($entry in $entries.Entries) {
            if (!$entry.Name) { continue }
            $name = $entry.FullName.Replace('\','/')
            if (!$name.StartsWith($releasePrefix)) { throw 'Unexpected previous release structure.' }
            $stream = $entry.Open()
            try { $expected.Add($name.Substring($releasePrefix.Length), [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))) }
            finally { $stream.Dispose() }
        }
        foreach ($installed in Get-ChildItem -LiteralPath $target -File -Force -Recurse) {
            $name = [IO.Path]::GetRelativePath($target, $installed.FullName).Replace('\','/')
            # Roslyn can retain a mapped, superseded assembly as a hidden GUID-prefixed file.
            # Older loose installs may contain it even though Compress-Archive omitted it from the ZIP.
            if (!$expected.ContainsKey($name) -and ($installed.Attributes -band [IO.FileAttributes]::Hidden) -and
                $name -match '^(Windows|Linux)/(Client|Server)/[a-f\d]{8}-([a-f\d]{4}-){3}[a-f\d]{12}_ModernMusic\.dll$') {
                Write-Host "Retaining compiler backup in the previous release directory: $name"
                continue
            }
            if (!$expected.ContainsKey($name) -or $expected[$name] -ne (Get-FileHash -LiteralPath $installed.FullName).Hash) {
                throw "Preserving a locally modified or unrecognized installation: $name"
            }
            $expected.Remove($name)
        }
        if ($expected.Count) { throw 'Installed files do not match the previous release.' }
    } finally { $entries.Dispose() }
    $backup = Join-Path $game ('ModernMusic-backups/' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N'))
}
$stage = Join-Path $mods ('.modernmusic-install-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    foreach ($entry in Get-ChildItem -LiteralPath $src) {
        Copy-Item -LiteralPath $entry.FullName -Destination $stage -Recurse
    }
    $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
    if ([IO.Path]::GetDirectoryName($resolvedStage) -ne $mods -or [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($target)) -ne $mods) {
        throw 'Unexpected installation path.'
    }
    if ($IsLinux) {
        $helper = Join-Path $resolvedStage (Get-BridgeRelativePath $platform)
        [IO.File]::SetUnixFileMode($helper, [IO.UnixFileMode]493)
    }
    if ($backup) {
        $backupRoot = [IO.Path]::GetDirectoryName($backup)
        if ([IO.Path]::GetDirectoryName($backupRoot) -ne $game -or [IO.Path]::GetFileName($backupRoot) -ne 'ModernMusic-backups') {
            throw 'Unexpected backup directory.'
        }
        New-Item -ItemType Directory -Force -Path $backupRoot | Out-Null
        if ((Get-Item -LiteralPath $backupRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected linked backup directory.' }
        [IO.Directory]::Move((Resolve-Path -LiteralPath $target).Path, $backup)
    }
    try { [IO.Directory]::Move($resolvedStage, $target) }
    catch {
        if ($backup -and !(Test-Path -LiteralPath $target)) { [IO.Directory]::Move($backup, $target) }
        throw
    }
    if ($backup) { Write-Host "Previous release saved in $backup" }
    Write-Host "Installed in $target"
} finally {
    if (Test-Path -LiteralPath $stage) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
        if ([IO.Path]::GetDirectoryName($resolvedStage) -eq $mods -and
            [IO.Path]::GetFileName($resolvedStage) -match '^\.modernmusic-install-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        }
    }
}
