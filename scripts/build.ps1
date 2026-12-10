param(
    [string]$GameDir,
    [string]$ReferenceDir,
    [string]$LibraryDir,
    [ValidateSet('Windows','Linux')] [string]$Platform,
    [switch]$SkipBridge,
    [ValidateSet('Both','Client','Server')] [string]$Target = 'Both'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'platform.ps1')
$Platform = Get-ModPlatform $Platform
if (!$GameDir) { $GameDir = Get-DefaultGameDir }
$root = Split-Path $PSScriptRoot
$game = (Resolve-Path -LiteralPath $GameDir).Path
$output = Join-Path $root 'dist/Modern Music'
$work = Join-Path $root 'build'
if (!$ReferenceDir) { $ReferenceDir = $game }
if (!$LibraryDir) { $LibraryDir = $game }
$ReferenceDir = (Resolve-Path -LiteralPath $ReferenceDir).Path
$LibraryDir = (Resolve-Path -LiteralPath $LibraryDir).Path
$sdk = Get-DotnetSdk
$dotnetDir = $sdk.Parent.Parent.FullName
$refPack = Get-ChildItem (Join-Path $dotnetDir 'packs/Microsoft.NETCore.App.Ref') -Directory -Filter '8.*' |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$refPack -or !$sdk) { throw 'Install .NET 8 SDK with its targeting pack.' }
New-Item -ItemType Directory -Force $output, $work | Out-Null
foreach ($side in @('Client','Server')) {
    if ($Target -ne 'Both' -and $Target -ne $side) { continue }
    $out = Join-Path $output "$Platform/$side"
    $compiled = Join-Path $work "compiled-$Platform-$side"
    New-Item -ItemType Directory -Force $out, $compiled | Out-Null
    $framework = @(Get-ChildItem (Join-Path $refPack.FullName 'ref/net8.0/*.dll') -File | ForEach-Object FullName)
    $mainAssembly = if ($side -eq 'Client') { 'Barotrauma.dll' } else { 'DedicatedServer.dll' }
    $gameVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $ReferenceDir $mainAssembly)).Version
    $refs = $framework + @((Join-Path $ReferenceDir $mainAssembly), (Join-Path $ReferenceDir 'BarotraumaCore.dll'))
    $steam = if ($Platform -eq 'Linux') { 'Facepunch.Steamworks.Posix64' } else { 'Facepunch.Steamworks.Win64' }
    foreach ($lib in @("MonoGame.Framework.$Platform.NetStandard",'XNATypes','Lidgren.NetStandard',$steam,'Farseer.NetStandard')) {
        $refs += Join-Path $LibraryDir "$lib.dll"
    }
    $refs += Join-Path $game 'OneOf.dll'
    if ($side -eq 'Client') { $refs += Join-Path $game '0Harmony.dll' }
    $sources = @((Join-Path $root 'CSharp/AssemblyInfo.cs')) + @(Get-ChildItem -Path (Join-Path $root "CSharp/$side"),(Join-Path $root 'CSharp/Shared') -Filter '*.cs' -File -Recurse | ForEach-Object FullName)
    $argsFile = Join-Path $work "compile-$Platform-$side.rsp"
    $lines = @('-nologo','-nostdlib+','-target:library','-optimize+','-deterministic+','-langversion:12',
        "-define:$($side.ToUpperInvariant())", ('-out:"' + (Join-Path $compiled 'ModernMusic.dll') + '"')) +
        @($refs | ForEach-Object { '-r:"' + $_ + '"' }) + @($sources | ForEach-Object { '"' + $_ + '"' })
    [IO.File]::WriteAllLines($argsFile,[string[]]$lines,[Text.UTF8Encoding]::new($false))
    & dotnet (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') "@$argsFile"
    if ($LASTEXITCODE) { throw "$side compilation failed" }
    Copy-Item -LiteralPath (Join-Path $compiled 'ModernMusic.dll') -Destination $out -Force
}
Copy-Item -LiteralPath (Join-Path $root 'package/filelist.xml'),(Join-Path $root 'package/PluginInfo.xml'),(Join-Path $root 'package/PreviewImage.png'),(Join-Path $root 'LICENSE'),(Join-Path $root 'README.md') -Destination $output
Copy-Item -LiteralPath (Join-Path $root 'package/Assets') -Destination $output -Recurse -Force
if (!$SkipBridge) { & (Join-Path $root 'bridge/build.ps1') -Platform $Platform }
Write-Host "Built $Platform $Target for Barotrauma $gameVersion in $output"
