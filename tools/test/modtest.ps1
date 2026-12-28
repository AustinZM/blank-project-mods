param([string]$Mode, [string]$Copy = 'C:\Claude Workspace\BP Mod Test\Blank Project Launcher', [string]$Version = '0.3.4', [string]$GameVersion = "1.0.33", [string]$BaseUrl = 'http://127.0.0.1:8734/',
    [string]$Exe = 'C:\Claude Workspace\BP Mod Manager\src\bin\Release\net48\Blank Project Mod Manager.exe',
    [string]$Cache = 'C:\Claude Workspace\BP Mod Test\Manager Cache\Downloads')   # never the real one
$ErrorActionPreference = 'Stop'
$out = 'C:\Claude Workspace\BP Mod Manager\out'
$asm = [Reflection.Assembly]::LoadFrom($Exe)
[BPModManager.ModSource]::CacheFolder = $Cache
Add-Type 'public static class Quiet { public static System.Action<string,double> Go = (t, f) => {}; }'
$game = New-Object BPModManager.GameInstall $Copy
$name = "BlankProject-MFF-Mod-$Version-game-$GameVersion"
function New-Release {
    $r = New-Object BPModManager.ModRelease
    $r.Tag = "v$Version"; $r.AssetName = "$name.bpdata"; $r.DownloadUrl = "$BaseUrl$name.bpdata"
    $r.Size = (Get-Item "$out\$name.bpdata").Length; $r.IndexUrl = "$BaseUrl$name.parts.json"; $r.Small = $true
    $r
}
$t = Get-Date
switch ($Mode) {
    'install' { [BPModManager.ModInstaller]::Install($game, "$out\$name.bpmod", [Quiet]::Go) }
    'installsmall' { [BPModManager.ModUpdater]::Install($game, (New-Release), [Quiet]::Go) }
    'update' { [BPModManager.ModUpdater]::Update($game, (New-Release), [Quiet]::Go) }
    'restore' { [BPModManager.ModInstaller]::Restore($game, [Quiet]::Go) }
}
"$Mode done in {0:N0} s, mod installed: {1}" -f ((Get-Date) - $t).TotalSeconds, $game.ModInstalled
