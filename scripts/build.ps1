param(
    [string]$GameDir = 'E:\SteamLibrary\steamapps\common\Barotrauma',
    [string]$ReferenceDir,
    [string]$JdkHome,
    [switch]$BundleRuntime,
    [switch]$SkipBridge,
    [ValidateSet('Both','Client','Server')] [string]$Target = 'Both'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$game = (Resolve-Path -LiteralPath $GameDir).Path
$output = Join-Path $root 'dist/Modern Music'
$work = Join-Path $root 'build'
$gameVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $game 'Barotrauma.dll')).Version
if (!$ReferenceDir) { $ReferenceDir = $game }
$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$dotnetDir = Split-Path $dotnet
$sdk = Get-ChildItem (Join-Path $dotnetDir 'sdk') -Directory | Where-Object {
    Test-Path -LiteralPath (Join-Path $_.FullName 'Roslyn/bincore/csc.dll')
} | Sort-Object { [version]($_.Name.Split('-')[0]) } -Descending | Select-Object -First 1
$refPack = Get-ChildItem (Join-Path $dotnetDir 'packs/Microsoft.NETCore.App.Ref') -Directory -Filter '8.*' |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$refPack -or !$sdk) { throw 'Install .NET 8 SDK with its targeting pack.' }
New-Item -ItemType Directory -Force $output, $work | Out-Null
foreach ($side in @('Client','Server')) {
    if ($Target -ne 'Both' -and $Target -ne $side) { continue }
    $out = Join-Path $output "Windows/$side"
    $compiled = Join-Path $work "compiled-$side"
    New-Item -ItemType Directory -Force $out, $compiled | Out-Null
    $framework = @(Get-ChildItem (Join-Path $refPack.FullName 'ref/net8.0/*.dll') -File | ForEach-Object FullName)
    $mainAssembly = if ($side -eq 'Client') { 'Barotrauma.dll' } else { 'DedicatedServer.dll' }
    $refs = $framework + @((Join-Path $ReferenceDir $mainAssembly), (Join-Path $ReferenceDir 'BarotraumaCore.dll'))
    foreach ($lib in @('0Harmony','MonoGame.Framework.Windows.NetStandard','XNATypes','Lidgren.NetStandard','Facepunch.Steamworks.Win64','Farseer.NetStandard','OneOf')) {
        $refs += Join-Path $game "$lib.dll"
    }
    $sources = @((Join-Path $root 'CSharp/AssemblyInfo.cs')) + @(Get-ChildItem -Path (Join-Path $root "CSharp/$side"),(Join-Path $root 'CSharp/Shared') -Filter '*.cs' -File -Recurse | ForEach-Object FullName)
    $argsFile = Join-Path $work "compile-$side.rsp"
    $lines = @('-nologo','-nostdlib+','-target:library','-optimize+','-deterministic+','-langversion:12',
        "-define:$($side.ToUpperInvariant())", ('-out:"' + (Join-Path $compiled 'ModernMusic.dll') + '"')) +
        @($refs | ForEach-Object { '-r:"' + $_ + '"' }) + @($sources | ForEach-Object { '"' + $_ + '"' })
    [IO.File]::WriteAllLines($argsFile,[string[]]$lines,[Text.UTF8Encoding]::new($false))
    & $dotnet (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') "@$argsFile"
    if ($LASTEXITCODE) { throw "$side compilation failed" }
    Copy-Item -LiteralPath (Join-Path $compiled 'ModernMusic.dll') -Destination $out -Force
}
Copy-Item -LiteralPath (Join-Path $root 'package/filelist.xml'),(Join-Path $root 'package/PluginInfo.xml'),(Join-Path $root 'package/PreviewImage.png'),(Join-Path $root 'LICENSE'),(Join-Path $root 'README.md') -Destination $output
Copy-Item -LiteralPath (Join-Path $root 'package/Assets') -Destination $output -Recurse -Force
if (!$SkipBridge) {
    & (Join-Path $root 'bridge/build.ps1') -JdkHome $JdkHome -BundleRuntime:$BundleRuntime
    if (!(Test-Path (Join-Path $root 'bridge/build/dist/bridge.jar'))) { throw 'Bridge JAR missing' }
    $bridgeOut = Join-Path $output 'Bridge'
    New-Item -ItemType Directory -Force $bridgeOut | Out-Null
    Copy-Item -Path (Join-Path $root 'bridge/build/dist/*') -Destination $bridgeOut -Recurse -Force
}
Write-Host "Built $Target for Barotrauma $gameVersion in $output"
