param(
    [string]$GameDir = 'E:\SteamLibrary\steamapps\common\Barotrauma',
    [string]$ModDir = (Join-Path (Split-Path $PSScriptRoot) 'dist/Modern Music'),
    [ValidateRange(1280, 3840)] [int]$Width = 1440,
    [ValidateRange(720, 2160)] [int]$Height = 900
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = if ($Width -eq 1440 -and $Height -eq 900) { Join-Path $root 'build/ui-test' }
    else { Join-Path $root "build/ui-test-${Width}x${Height}" }
$game = (Resolve-Path -LiteralPath $GameDir).Path
$mod = (Resolve-Path -LiteralPath $ModDir).Path
New-Item -ItemType Directory -Force $work | Out-Null
$content = Join-Path $work 'Content'
New-Item -ItemType Directory -Force $content | Out-Null
foreach ($folder in @('UI','Fonts')) {
    $assetDir = Join-Path $content $folder
    if (!(Test-Path -LiteralPath $assetDir)) {
        Copy-Item -LiteralPath (Join-Path $game "Content/$folder") -Destination $assetDir -Recurse
    }
}
$style = [xml](Get-Content -LiteralPath (Join-Path $game 'Content/UI/style.xml') -Raw)
$textures = $style.SelectNodes('//*[@texture]') | ForEach-Object { $_.GetAttribute('texture') } | Sort-Object -Unique
foreach ($texture in $textures) {
    if (!$texture.StartsWith('Content/', [StringComparison]::OrdinalIgnoreCase)) { continue }
    $original = Join-Path $game $texture
    $local = Join-Path $work $texture
    if (!(Test-Path -LiteralPath $local) -and (Test-Path -LiteralPath $original -PathType Leaf)) {
        New-Item -ItemType Directory -Force (Split-Path $local) | Out-Null
        Copy-Item -LiteralPath $original -Destination $local
    }
}
$refs = Get-Content (Join-Path $root 'build/compile-Windows-Client.rsp') | Where-Object { $_ -like '-r:*' }
$binary = Join-Path $work 'UiTest.dll'
$opts = @('-nologo','-nostdlib+','-debug:embedded','-target:exe','-langversion:12',('-out:"' + $binary + '"')) + $refs +
    ('-r:"' + (Join-Path $mod 'Windows/Client/ModernMusic.dll') + '"') +
    ('"' + (Join-Path $PSScriptRoot 'qa/UiTest.cs') + '"')
$rsp = Join-Path $work 'compile.rsp'
[IO.File]::WriteAllLines($rsp,[string[]]$opts,[Text.UTF8Encoding]::new($false))
$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$sdk = Get-ChildItem (Join-Path (Split-Path $dotnet) 'sdk') -Directory |
    Sort-Object { [version]($_.Name.Split('-')[0]) } -Descending | Select-Object -First 1
& $dotnet (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') "@$rsp"
if ($LASTEXITCODE) { throw 'UI test compilation failed' }
[IO.File]::WriteAllText((Join-Path $work 'UiTest.runtimeconfig.json'), '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}')
& $dotnet $binary $game $mod $work $Width $Height
if ($LASTEXITCODE) { throw 'Offscreen UI test failed' }
