param(
    [string]$BridgeDir,
    [switch]$LiveQr
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'platform.ps1')
$relative = Get-BridgeRelativePath (Get-ModPlatform)
if (!$BridgeDir) { $BridgeDir = Split-Path (Join-Path (Split-Path $PSScriptRoot) "dist/Modern Music/$relative") }
$exeName = Split-Path $relative -Leaf
$bridge = (Resolve-Path -LiteralPath $BridgeDir).Path
$work = Join-Path (Split-Path $PSScriptRoot) ('build/account-test/' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
& (Join-Path $PSScriptRoot 'qa/test-bridge.ps1') -Suite accounts -DataDir $work

foreach ($shared in @($false, $true)) {
    $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $bridge $exeName))
    $info.WorkingDirectory = $bridge
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($arg in @('--port', '0', '--data', (Join-Path $work "bridge-$shared"))) {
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
            if ($LiveQr) {
                foreach ($flow in @('netease/app','qq/qq','qq/wechat','kugou/app')) {
                    $source, $method = $flow.Split('/')
                    $challenge = Invoke-RestMethod "$base/account/qr?platform=$source&method=$method" -Method Post -Headers $headers -NoProxy
                    $png = [Convert]::FromBase64String($challenge.image)
                    if ($png.Length -lt 64 -or [Convert]::ToHexString($png, 0, 8) -ne '89504E470D0A1A0A') { throw "$flow QR image" }
                    $poll = Invoke-RestMethod "$base/account/poll?platform=$source&challenge=$($challenge.challenge)" -Method Post -Headers $headers -NoProxy
                    if ($poll.state -notin @('waiting', 'confirm','verify_required')) { throw "$flow QR poll: $($poll.state)" }
                    Write-Host "PASS $flow live QR image and initial poll."
                }
            }
        }
    }
    finally {
        $child.StandardInput.Close()
        if (!$child.WaitForExit(3000)) { $child.Kill() }
        $child.Dispose()
    }
}
Write-Host 'PASS: personal and shared bridge endpoint isolation.'
