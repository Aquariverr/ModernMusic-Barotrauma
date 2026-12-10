param([ValidateSet('accounts','playback')] [string]$Suite, [string]$DataDir)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'bridge-tests/ModernMusic.Bridge.Tests.csproj'
& dotnet run --project $project -c Release -- $Suite $DataDir
if ($LASTEXITCODE) { throw "$Suite music service regressions failed." }
