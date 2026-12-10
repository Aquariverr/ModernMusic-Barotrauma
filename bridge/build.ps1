param(
    [string] $JdkHome,
    [switch] $BundleRuntime
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$build = Join-Path $root 'build'
$dist = Join-Path $build 'dist'
if (!$JdkHome) {
    $choices = @($env:JAVA_HOME)
    if ($env:ProgramFiles) {
        $choices += Join-Path $env:ProgramFiles 'Java/jdk-21'
        $choices += @(Get-ChildItem (Join-Path $env:ProgramFiles 'Java') -Directory -Filter 'jdk-*' -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending | ForEach-Object FullName)
    }
    $javac = Get-Command javac -ErrorAction SilentlyContinue
    if ($javac) { $choices += Split-Path (Split-Path $javac.Source) }
    $JdkHome = $choices | Where-Object {
        $_ -and (Test-Path -LiteralPath (Join-Path $_ 'jmods/java.base.jmod')) -and
        (Select-String -LiteralPath (Join-Path $_ 'release') -Pattern '^JAVA_VERSION="(2[1-9]|[3-9][0-9])([."]|$)' -Quiet)
    } | Select-Object -First 1
}
if (!$JdkHome) { throw 'Set JAVA_HOME or supply -JdkHome with a JDK 21 or newer.' }
$tools = Join-Path $JdkHome 'bin'
$stage = Join-Path $build ("compile-" + [Guid]::NewGuid().ToString('N'))
$classes = Join-Path $stage 'classes'
New-Item -ItemType Directory -Force -Path $classes,(Join-Path $dist 'lib'),(Join-Path $dist 'licenses') | Out-Null
try {
    $sources = @(Get-ChildItem -Path (Join-Path $root 'src'),(Join-Path $root '../playback/src') -Recurse -File -Filter '*.java')
    $sourceList = Join-Path $stage 'sources.txt'
    [IO.File]::WriteAllLines($sourceList, [string[]]@($sources | ForEach-Object { '"' + $_.FullName.Replace('\','/') + '"' }), [Text.UTF8Encoding]::new($false))
    & (Join-Path $tools 'javac') -encoding UTF-8 --release 21 -classpath (Join-Path $root 'lib/*') -d $classes ("@" + $sourceList)
    if ($LASTEXITCODE) { throw 'Bridge compilation failed.' }
    $dependencies = @(Get-ChildItem (Join-Path $root 'lib') -File -Filter '*.jar' | Where-Object Name -NotLike 'jsr305-*' | Sort-Object Name)
    $manifest = Join-Path $stage 'manifest.mf'
    # Manifest continuation lines start with one space, and must preserve one separator between classpath entries.
    $entries = @($dependencies | ForEach-Object { 'lib/' + $_.Name })
    $manifestText = "Manifest-Version: 1.0`nMain-Class: dev.modernmusic.port.MusicBridge`nClass-Path: " + ($entries -join "`n  ") + "`n`n"
    [IO.File]::WriteAllText($manifest, $manifestText, [Text.Encoding]::ASCII)
    & (Join-Path $tools 'jar') --create --file (Join-Path $stage 'bridge.jar') --manifest $manifest -C $classes .
    if ($LASTEXITCODE) { throw 'Bridge archive creation failed.' }
    Copy-Item -LiteralPath (Join-Path $stage 'bridge.jar') -Destination $dist -Force
    $dependencies | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $dist 'lib') -Force }
    Get-ChildItem (Join-Path $root 'licenses') -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $dist 'licenses') -Force }
    if ($BundleRuntime) {
        $runtime = Join-Path $dist 'runtime'
        if (Test-Path -LiteralPath $runtime) { throw "The runtime already exists at $runtime. Reuse it or choose a fresh build folder." }
        & (Join-Path $tools 'jlink') --add-modules 'java.base,java.desktop,java.logging,java.net.http,jdk.httpserver,jdk.crypto.ec,jdk.unsupported' --strip-debug --no-header-files --no-man-pages --compress=2 --output $runtime
        if ($LASTEXITCODE) { throw 'Runtime image creation failed.' }
    }
    Write-Output "Built $dist"
} finally {
    $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
    $resolvedBuild = (Resolve-Path -LiteralPath $build).Path
    if ((Split-Path -Parent $resolvedStage) -eq $resolvedBuild -and (Split-Path -Leaf $resolvedStage) -match '^compile-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
