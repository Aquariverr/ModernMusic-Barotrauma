param(
    [string]$BridgeDir = (Join-Path (Split-Path $PSScriptRoot) 'dist/Modern Music/Bridge'),
    [string]$JdkHome = "$env:ProgramFiles/Java/jdk-21"
)
$ErrorActionPreference = 'Stop'
$bridge = (Resolve-Path -LiteralPath $BridgeDir).Path
$work = Join-Path (Split-Path $PSScriptRoot) ('build/account-test/' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
$java = Join-Path $JdkHome 'bin/java.exe'
$classpath = "$(Join-Path $bridge 'bridge.jar');$(Join-Path $bridge 'lib/*');$(Join-Path (Split-Path $PSScriptRoot) 'bridge/lib/*')"
& (Join-Path $JdkHome 'bin/javac.exe') -encoding UTF-8 -cp $classpath -d $work (Join-Path $PSScriptRoot 'qa/SharedBridgeSmoke.java') (Join-Path $PSScriptRoot 'qa/AvatarTransportSmoke.java')
if ($LASTEXITCODE) { throw 'Account regression test compilation failed.' }
& $java -cp "$work;$classpath" dev.modernmusic.provider.AvatarTransportSmoke
if ($LASTEXITCODE) { throw 'Avatar transport regression test failed.' }
& $java -cp "$work;$classpath" dev.modernmusic.port.SharedBridgeSmoke (Join-Path $work 'fixture')
if ($LASTEXITCODE) { throw 'Account regression test failed.' }

foreach ($shared in @($false, $true)) {
    $info = [Diagnostics.ProcessStartInfo]::new($java)
    $info.WorkingDirectory = $bridge
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($arg in @('-jar', 'bridge.jar', '--port', '0', '--data', (Join-Path $work "bridge-$shared"))) {
        $info.ArgumentList.Add($arg)
    }
    if ($shared) { $info.ArgumentList.Add('--shared') }
    $child = [Diagnostics.Process]::Start($info)
    try {
        $child.BeginErrorReadLine()
        $ready = $child.StandardOutput.ReadLineAsync().WaitAsync([timespan]::FromSeconds(15)).GetAwaiter().GetResult()
        if ($ready -notmatch '^READY (\d+) (\S+)$') { throw 'Bridge could not start.' }
        $base = 'http://127.0.0.1:' + $Matches[1]
        $headers = @{ Authorization = 'Bearer ' + $Matches[2] }
        $profile = Invoke-RestMethod "$base/account?platform=netease" -Headers $headers -NoProxy
        if ($profile.loggedIn) { throw 'Account regression test was not isolated.' }
        if ($shared) {
            if ($profile.PSObject.Properties['avatar'] -or $profile.PSObject.Properties['nickname']) {
                throw 'Shared mode exposed profile metadata.'
            }
            $avatar = Invoke-RestMethod "$base/account/avatar?platform=netease&avatar=fixture" -Headers $headers -NoProxy -SkipHttpErrorCheck -StatusCodeVariable status
            if ($status -ne 404 -or $avatar.error -ne 'unknown_route') { throw 'Shared mode accepted an avatar request.' }
            $resolve = Invoke-RestMethod "$base/resolve?platform=netease&id=42" -Headers $headers -NoProxy -SkipHttpErrorCheck -StatusCodeVariable status
            if ($status -ne 400 -or $resolve.error -ne 'shared_expired') { throw 'Shared mode allowed guest resolution.' }
        }
        else {
            if (!$profile.PSObject.Properties['avatar']) { throw 'Personal profile was missing the avatar field.' }
            $result = Invoke-RestMethod "$base/account/normalize?platform=netease" -Headers $headers -NoProxy -Method Post -Body 'MUSIC_U=synthetic; unrelated=private'
            if ($result.cookie -ne 'MUSIC_U=synthetic') { throw 'Cookie enrollment did not filter unrelated fields.' }
        }
    }
    finally {
        $child.StandardInput.Close()
        if (!$child.WaitForExit(3000)) { $child.Kill() }
        $child.Dispose()
    }
}
Write-Host 'PASS: personal and shared bridge endpoint isolation.'
