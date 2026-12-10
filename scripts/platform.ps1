function Get-ModPlatform ([string]$Platform) {
    if ($Platform -eq 'Linux' -or (!$Platform -and $IsLinux)) { return 'Linux' }
    if ($Platform -eq 'Windows' -or (!$Platform -and $IsWindows)) { return 'Windows' }
    throw 'Modern Music supports Windows x64 and Linux x64.'
}
function Get-DefaultGameDir {
    if ($IsLinux) { return (Join-Path $HOME '.local/share/Steam/steamapps/common/Barotrauma') }
    return 'E:\SteamLibrary\steamapps\common\Barotrauma'
}
function Get-BridgeRelativePath ([string]$Platform) {
    if ($Platform -eq 'Linux') { return 'Linux/Bridge/ModernMusic.Bridge' }
    return 'Bridge/ModernMusic.Bridge.exe'
}
function Get-DotnetSdk {
    # Linux often exposes dotnet through /usr/bin/dotnet, a symlink outside the SDK tree.
    $sdks = foreach ($line in (& dotnet --list-sdks)) {
        if ($line -match '^(\S+) \[(.+)\]$') {
            Get-Item -LiteralPath (Join-Path $Matches[2] $Matches[1])
        }
    }
    $sdk = $sdks | Sort-Object { [version]($_.Name.Split('-')[0]) } -Descending | Select-Object -First 1
    if (!$sdk) { throw 'Install the .NET SDK and .NET 8 targeting pack.' }
    return $sdk
}
