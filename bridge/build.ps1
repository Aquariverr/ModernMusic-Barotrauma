param([ValidateSet('Windows','Linux')] [string]$Platform)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
. (Join-Path $root 'scripts/platform.ps1')
$Platform = Get-ModPlatform $Platform
$rid = if ($Platform -eq 'Linux') { 'linux-x64' } else { 'win-x64' }
$framework = if ($Platform -eq 'Linux') { 'net8.0' } else { 'net8.0-windows' }
$work = Join-Path $root 'build'
$publish = Join-Path $work "bridge-publish-$rid"
$package = Join-Path $root 'dist/Modern Music'
$relative = Get-BridgeRelativePath $Platform
$out = Split-Path (Join-Path $package $relative)
$exeName = Split-Path $relative -Leaf
$project = Join-Path $PSScriptRoot 'ModernMusic.Bridge.csproj'
& dotnet publish $project -c Release "-p:BridgePlatform=$Platform" -o $publish --nologo
if ($LASTEXITCODE) { throw 'Music service publication failed.' }
$exe = Join-Path $publish $exeName
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Published music service missing.' }

$files = @{ $exeName = $exe }
foreach ($file in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'licenses') -File -Filter '*.txt') {
    $files["licenses/$($file.Name)"] = $file.FullName
}
$assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'obj/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
$depsFile = Join-Path $PSScriptRoot "bin/Release/$framework/$rid/ModernMusic.Bridge.deps.json"
$deps = Get-Content -LiteralPath $depsFile -Raw | ConvertFrom-Json -AsHashtable
foreach ($entry in $deps.libraries.GetEnumerator()) {
    if ($entry.Value.type -eq 'runtimepack') { $path = $entry.Key.Substring('runtimepack.'.Length).ToLowerInvariant() }
    elseif ($entry.Value.type -eq 'package') { $path = $entry.Value.path }
    else { continue }
    foreach ($folder in $assets.packageFolders.Keys) {
        $dir = Join-Path $folder $path
        if (!(Test-Path -LiteralPath $dir)) { continue }
        foreach ($notice in Get-ChildItem -LiteralPath $dir -File | Where-Object { $_.Name -in @('LICENSE.txt','THIRD-PARTY-NOTICES.txt','THIRD_PARTY_NOTICES.txt') }) {
            $files["licenses/$($path.Split('/')[0])-$($notice.Name.ToUpperInvariant())"] = $notice.FullName
        }
        break
    }
}

# Preserve extra files from prior layouts outside the distributable. Repeated builds copy only current components.
if (Test-Path -LiteralPath $out) {
    $old = Get-Item -LiteralPath $out
    $parent = if ($Platform -eq 'Linux') { Join-Path $package 'Linux' } else { $package }
    if ($old.Parent.FullName -ne (Resolve-Path -LiteralPath $parent).Path -or
        $old.Parent.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        $old.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected bridge output path.' }
    $extra = Get-ChildItem -LiteralPath $out -File -Force -Recurse | Where-Object {
        !$files.ContainsKey([IO.Path]::GetRelativePath($out, $_.FullName).Replace('\','/'))
    } | Select-Object -First 1
    if ($extra) {
        $backup = [IO.Path]::GetFullPath((Join-Path $work ('previous-bridge-' + [guid]::NewGuid().ToString('N'))))
        if ([IO.Path]::GetDirectoryName($backup) -ne (Resolve-Path -LiteralPath $work).Path) { throw 'Unexpected backup path.' }
        [IO.Directory]::Move($old.FullName, $backup)
    }
}
New-Item -ItemType Directory -Force -Path (Join-Path $out 'licenses') | Out-Null
foreach ($file in $files.GetEnumerator()) {
    Copy-Item -LiteralPath $file.Value -Destination (Join-Path $out $file.Key) -Force
}
if ($IsLinux -and $Platform -eq 'Linux') {
    [IO.File]::SetUnixFileMode((Join-Path $out $exeName), [IO.UnixFileMode]493) # 0755
}
Write-Host "Built self-contained $Platform x64 music service in $out"
