param([string]$GameDir = 'E:\SteamLibrary\steamapps\common\Barotrauma')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'build/room-tests'
New-Item -ItemType Directory -Force $out | Out-Null
$game = (Resolve-Path -LiteralPath $GameDir).Path
$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$sdk = Get-ChildItem (Join-Path (Split-Path $dotnet) 'sdk') -Directory |
    Sort-Object { [version]($_.Name.Split('-')[0]) } -Descending | Select-Object -First 1
$refPack = Get-ChildItem (Join-Path (Split-Path $dotnet) 'packs/Microsoft.NETCore.App.Ref') -Filter '8.*' -Directory |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$refs = @(Get-ChildItem (Join-Path $refPack.FullName 'ref/net8.0/*.dll') | ForEach-Object { '-r:' + $_.FullName })
$refs += @('DedicatedServer','BarotraumaCore','XNATypes','MonoGame.Framework.Windows.NetStandard',
    'Lidgren.NetStandard','Facepunch.Steamworks.Win64','OneOf') | ForEach-Object { '-r:' + (Join-Path $game "$_.dll") }
$sources = @(Get-ChildItem (Join-Path $root 'CSharp/Server'),(Join-Path $root 'CSharp/Shared') -Filter '*.cs' |
    ForEach-Object FullName) + @(Get-Item -LiteralPath (Join-Path $PSScriptRoot 'qa/RoomsSmoke.cs'),
    (Join-Path $PSScriptRoot 'qa/SharedAudioSmoke.cs'), (Join-Path $PSScriptRoot 'qa/SharedAccountsSmoke.cs') | ForEach-Object FullName)
$binary = Join-Path $out 'RoomTests.dll'
& $dotnet (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') -nologo -nostdlib+ -target:exe -langversion:12 '-define:SERVER' "-out:$binary" $refs $sources
if ($LASTEXITCODE) { throw 'Room smoke-test compilation failed' }
$runtime = Join-Path $out 'RoomTests.runtimeconfig.json'
[IO.File]::WriteAllText($runtime, '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}')
& $dotnet $binary $game $out
if ($LASTEXITCODE) { throw 'Room smoke test failed' }
