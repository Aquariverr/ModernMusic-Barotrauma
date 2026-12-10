param(
    [string]$GameDir = 'E:\SteamLibrary\steamapps\common\Barotrauma',
    [string]$ModDir = (Join-Path (Split-Path $PSScriptRoot) 'dist/Modern Music'),
    [switch]$LiveVideo
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = Join-Path $root 'build/client-test'
New-Item -ItemType Directory -Force $work | Out-Null
$refs = Get-Content -LiteralPath (Join-Path $root 'build/compile-Client.rsp') | Where-Object { $_ -like '-r:*' }
$rsp = Join-Path $work 'test.rsp'
$out = Join-Path $work 'ClientTest.dll'
$lines = @('-nologo','-nostdlib+','-target:exe',('-out:"'+$out+'"')) + $refs + @('"'+(Join-Path $PSScriptRoot 'qa/ClientSmoke.cs')+'"')
[IO.File]::WriteAllLines($rsp,[string[]]$lines,[Text.UTF8Encoding]::new($false))
$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$sdk = Get-ChildItem (Join-Path (Split-Path $dotnet) 'sdk') -Directory |
    Sort-Object { [version]($_.Name.Split('-')[0]) } -Descending | Select-Object -First 1
& $dotnet (Join-Path $sdk.FullName 'Roslyn/bincore/csc.dll') "@$rsp"
if ($LASTEXITCODE) { throw 'Client smoke test compilation failed' }
$data = Join-Path $work ([guid]::NewGuid().ToString('N'))
$config = Join-Path $work 'ClientTest.runtimeconfig.json'
[IO.File]::WriteAllText($config, '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}')
$testArgs = @($GameDir, $ModDir, $data)
if ($LiveVideo) { $testArgs += '--live-video' }
& $dotnet exec --runtimeconfig $config $out @testArgs
if ($LASTEXITCODE) { throw 'Client smoke test failed' }
