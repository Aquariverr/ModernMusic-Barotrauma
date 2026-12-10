param(
    [string]$BridgeDir = (Join-Path (Split-Path $PSScriptRoot) 'dist/Modern Music/Bridge'),
    [string]$Java
)
$ErrorActionPreference = 'Stop'
if (!$Java) {
    $Java = @((Join-Path $BridgeDir 'runtime/bin/java.exe'), "$env:ProgramFiles/Java/jdk-21/bin/java.exe",
        (Get-Command java -ErrorAction SilentlyContinue).Source) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
$javaCommand = (Get-Command $Java -CommandType Application | Select-Object -First 1).Source
$javac = Join-Path (Split-Path $javaCommand) 'javac.exe'
if (Test-Path -LiteralPath $javac) {
    $classes = Join-Path (Split-Path $PSScriptRoot) 'build/playback-test'
    New-Item -ItemType Directory -Force $classes | Out-Null
    $jar = Join-Path (Resolve-Path -LiteralPath $BridgeDir).Path 'bridge.jar'
    & $javac --release 21 -encoding UTF-8 -cp $jar -d $classes (Join-Path $PSScriptRoot 'qa/PcmBlocksSmoke.java')
    if ($LASTEXITCODE) { throw 'PCM storage regression test compilation failed' }
    & $Java -Xmx300m -cp "$classes;$jar" dev.modernmusic.client.audio.PcmBlocksSmoke
    if ($LASTEXITCODE) { throw 'PCM storage regression test failed' }
}
$info = [Diagnostics.ProcessStartInfo]::new()
$info.FileName = $Java
$info.WorkingDirectory = (Resolve-Path -LiteralPath $BridgeDir).Path
$info.Arguments = '-jar bridge.jar --port 0'
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.RedirectStandardInput = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$child = [Diagnostics.Process]::Start($info)
try {
    $child.BeginErrorReadLine()
    $line = $child.StandardOutput.ReadLineAsync().WaitAsync([timespan]::FromSeconds(15)).GetAwaiter().GetResult()
    if ($line -notmatch '^READY (\d+) (\S+)$') { throw 'Bridge did not become ready' }
    $base = 'http://127.0.0.1:' + $Matches[1]
    $headers = @{Authorization='Bearer ' + $Matches[2]}
    if (!(Invoke-RestMethod "$base/health" -Headers $headers).ok) { throw 'Health check failed' }
    # A two-second tone with a silent first half. All output controls use zero gain.
    $rate = 22050
    $samples = [byte[]]::new($rate * 2 * 2)
    for ($i = $rate; $i -lt $rate * 2; $i++) {
        $sample = [int16](16000 * [Math]::Sin(2 * [Math]::PI * 220 * $i / $rate))
        [BitConverter]::GetBytes($sample).CopyTo($samples, $i * 2)
    }
    $wav = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($wav)
    $writer.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
    $writer.Write([int](36 + $samples.Length))
    $writer.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
    $writer.Write([int]16)
    $writer.Write([int16]1)
    $writer.Write([int16]1)
    $writer.Write([int]$rate)
    $writer.Write([int]($rate * 2))
    $writer.Write([int16]2)
    $writer.Write([int16]16)
    $writer.Write([Text.Encoding]::ASCII.GetBytes('data'))
    $writer.Write([int]$samples.Length)
    $writer.Write($samples)
    $bytes = $wav.ToArray()
    $writer.Dispose()
    $wav.Dispose()
    function Control([int]$seq, [int]$seek, [int]$ms, [int]$paused) {
        Invoke-RestMethod "$base/player/sync?gen=1&seq=$seq&seek=$seek&ms=$ms&paused=$paused&gain=0&wave=1" -Method Post -Headers $headers
    }
    $load = Invoke-RestMethod "$base/player/load?gen=1&seq=1&seek=0&ms=0&paused=1&gain=0&fmt=wav" -Headers $headers -Method Post -Body $bytes -ContentType 'audio/wav'
    if ($load.durationMs -ne 2000) { throw "Unexpected decoded duration $($load.durationMs)" }
    $seq = 2
    function AwaitState([string]$state, [int]$seek, [int]$ms, [int]$paused) {
        $deadline = [DateTime]::UtcNow.AddSeconds(6)
        do {
            $script:seq++
            $status = Control $script:seq $seek $ms $paused
            if ($status.state -eq 'ERROR') { throw 'The decoded stream could not open the system output device' }
            if ($status.state -eq $state -and $status.positionMs -ge $ms) { return $status }
            Start-Sleep -Milliseconds 60
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "Timed out waiting for $state (last snapshot $status)"
    }
    $pausedStatus = AwaitState 'PAUSED' 0 0 1
    if ($pausedStatus.PSObject.Properties['waveform']) { throw 'Paused playback produced a waveform' }
    $quiet = AwaitState 'PLAYING' 0 0 0
    if ($quiet.waveform.Count -ne 64 -or ($quiet.waveform | Measure-Object -Maximum).Maximum -ne 0) {
        throw 'Silent PCM produced unexpected waveform levels'
    }
    $null = AwaitState 'PAUSED' 1 1000 1
    $null = AwaitState 'PLAYING' 1 1000 0
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        $script:seq++
        $tone = Control $script:seq 1 1000 0
        $peak = ($tone.waveform | Measure-Object -Maximum).Maximum
        if ($tone.waveform.Count -eq 64 -and $peak -gt 0.3 -and $peak -le 1) { break }
        Start-Sleep -Milliseconds 25
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$peak -or $peak -le 0.3 -or $peak -gt 1) { throw 'Tone was not visible in the waveform' }
    $null = AwaitState 'FINISHED' 1 1000 0
    $stopped = Invoke-RestMethod "$base/player/stop?gen=2" -Headers $headers -Method Post
    $late = [byte[]]::new(2 * 1024 * 1024 + 44)
    $bytes.CopyTo($late, 0)
    [BitConverter]::GetBytes([int]($late.Length - 8)).CopyTo($late, 4)
    [BitConverter]::GetBytes([int]($late.Length - 44)).CopyTo($late, 40)
    $stale = Invoke-RestMethod "$base/player/load?gen=1&seq=300&seek=0&ms=0&paused=0&gain=0&fmt=wav" -Headers $headers -Method Post -Body $late -ContentType 'audio/wav'
    if ($stopped.state -ne 'STOPPED' -or $stale.gen -ne 2 -or $stale.state -ne 'STOPPED') { throw 'Stale playback replaced a newer stop' }
    Write-Host 'PASS: WAV decoding, system audio device, silence/tone/paused waveforms, seek, resume, natural finish and stale request after stop.'
}
finally {
    $child.StandardInput.Close()
    if (!$child.WaitForExit(3000)) { $child.Kill() }
    $child.Dispose()
}
