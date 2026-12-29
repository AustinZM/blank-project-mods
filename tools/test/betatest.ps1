# "Show beta versions": which versions are listed, how they are named, which one is offered first, what is saved. Works on
# the real window, off the screen and without taking the focus, on a stand-in launcher folder and settings of its own.
#     powershell -File tools/test/betatest.ps1 <scratch folder>
param([string]$Work, [string]$Exe = 'C:\Claude Workspace\BP Mod Manager\src\bin\Release\net48\Blank Project Mod Manager.exe')
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Work | Out-Null; Remove-Item "$Work\hide-betas.txt" -ErrorAction SilentlyContinue
$asm = [Reflection.Assembly]::LoadFrom($Exe); Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Copy-Item $Exe "$Work\manager.dll" -Force   # Add-Type can't take a path with spaces or an .exe
[AppDomain]::CurrentDomain.add_AssemblyResolve({ param($s, $e) if ($e.Name -like 'Blank Project Mod Manager,*') { return $asm } })
Add-Type -ReferencedAssemblies "$Work\manager.dll", System.Windows.Forms, System.Drawing 'public class QuietForm : BPModManager.MainForm { protected override bool ShowWithoutActivation { get { return true; } } protected override System.Windows.Forms.CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000; return p; } } }'
$any = [Reflection.BindingFlags]'Instance,Static,NonPublic,Public'; $form = [BPModManager.MainForm]; $src = [BPModManager.ModSource]
$form.GetField('SettingsPath', $any).SetValue($null, "$Work\launcher-folder.txt"); $form.GetField('BetaPath', $any).SetValue($null, "$Work\hide-betas.txt")
$Copy = "$Work\Launcher"; New-Item -ItemType Directory -Force "$Copy\Game", "$Copy\Mod Backup", "$Copy\Blank Project Launcher_Data\Patching" | Out-Null
Remove-Item "$Copy\Mod Backup\install-state.json" -ErrorAction SilentlyContinue
[IO.File]::WriteAllText("$Copy\Game\BlankProject.exe", ''); [IO.File]::WriteAllText("$Copy\Blank Project Launcher_Data\Patching\game.version", '{"Version":"1.0.32","Files":[]}')
[IO.File]::WriteAllText("$Work\launcher-folder.txt", $Copy)
if ($form.GetField('BetaPath', $any).GetValue($null) -ne "$Work\hide-betas.txt") { throw 'still the real settings' }
$script:bad = 0
function Is($what, $got, $want) { if ("$got" -ceq "$want") { "ok   $what : $got" } else { $script:bad++; "BAD  $what : '$got', not '$want'" } }
# "0.4.0 b" beta by title, "p" GitHub pre-release, "s" stable; "@1.0.31" another game version; "m1.6.0" its manager
function Json($list) {
    '[' + (($list | ForEach-Object {
        $v, $kind, $more = $_ -split ' '; $game = '1.0.32'; $man = ''
        foreach ($m in $more) { if ($m[0] -eq '@') { $game = $m.Substring(1) } else { $man = ',{"name":"Blank.Project.Mod.Manager-' + $m.Substring(1) + '.zip","browser_download_url":"http://x/m.zip","size":1}' } }
        '{"tag_name":"v' + $v + '","name":"Mod ' + $v + $(if ($kind -eq 'b') { ' (Beta)' }) + '","draft":false,"prerelease":' + ($kind -eq 'p').ToString().ToLower() + ',"body":"notes",' +
        '"assets":[{"name":"M-' + $v + '-game-' + $game + '.bpdata","browser_download_url":"http://x/d","size":5},{"name":"M-' + $v + '-game-' + $game + '.parts.json","browser_download_url":"http://x/p","size":5}' + $man + ']}' }) -join ',') + ']'
}
function Read($list) { , $src::Read((Json $list), '1.0.32') }
function Names($r) { ($r | ForEach-Object { "$($_.ModVersion)" }) -join ' ' }
'# list logic'
$onlyBeta = Read '0.3.11.1 b', '0.3.11 b'; $mixed = Read '0.5.0 p m1.7.0', '0.4.1 b', '0.4.0 s m1.6.0', '0.3.11 b'; $otherGame = Read '0.5.0 b', '0.4.0 s @1.0.31'
Is 'manager not taken from a pre-release' $src::Manager.Version ''
$null = Read '0.5.0 p m1.7.0', '0.4.0 s m1.6.0'; Is 'manager from the newest normal release' $src::Manager.Version '1.6.0'
$null = Read '0.5.0 p m1.7.0'; Is 'manager when all are pre-releases' $src::Manager.Version '1.7.0'
Is 'listed, off' (Names $src::Listed($mixed, $false)) '0.4.0'
Is 'listed, on' (Names $src::Listed($mixed, $true)) '0.5.0 0.4.1 0.4.0 0.3.11'
'# the window'
$w = New-Object QuietForm; $w.StartPosition = 'Manual'; $w.Location = New-Object Drawing.Point(-4000, -4000); $w.ShowInTaskbar = $false
function F($n) { $form.GetField($n, $any).GetValue($w) }
function Call($n, $a = @()) { [void]$form.GetMethod($n, $any).Invoke($w, $a) }
function Pump($ms) { $until = (Get-Date).AddMilliseconds($ms); while ((Get-Date) -lt $until) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 20 } }
function Shot($n) { Pump 100; $b = New-Object Drawing.Bitmap $w.Width, $w.Height; $w.DrawToBitmap($b, (New-Object Drawing.Rectangle 0, 0, $w.Width, $w.Height)); $b.Save("$Work\$n.png"); $b.Dispose() }
function Click { [Windows.Forms.CheckBox].GetMethod('OnClick', $any).Invoke((F 'betaBox'), @([EventArgs]::Empty)) | Out-Null; Pump 50 }
function Feed($list) { $form.GetField('all', $any).SetValue($w, $list); $form.GetField('betas', $any).SetValue($w, $null); Call 'ListReleases'; Call 'RefreshState' }
function State { "$((F 'betaBox').Checked) | $((F 'versionBox').Items -join '; ') | $((F 'versionBox').Text) | $((F 'installButton').Text) $((F 'installButton').Enabled)" }
function Fresh($list) { $form.GetField('filling', $any).SetValue($w, $true); (F 'versionBox').SelectedIndex = -1; Feed $list }   # as at a start: nothing chosen yet
function Have($version) { $f = "$Copy\Mod Backup\install-state.json"; if ($version) { [IO.File]::WriteAllText($f, '{"ModName":"Mod","ModVersion":"' + $version + '","BaseVersion":"1.0.32","InstalledAt":"today"}') } else { Remove-Item $f } }
Is 'on before GitHub answers' (F 'betaBox').Checked 'True'
$w.Show(); $t = Get-Date; while (-not (F 'looked') -and ((Get-Date) - $t).TotalSeconds -lt 20) { Pump 100 }; Pump 500
"live list: $(State)"; Is 'live: on' (F 'betaBox').Checked 'True'; Is 'nothing saved' (Test-Path "$Work\hide-betas.txt") 'False'; Shot '1_live'
$names = '0.5.0 Beta (latest); 0.4.1 Beta; 0.4.0 Stable (latest); 0.3.11 Beta'
Fresh $mixed; Is 'no mod: stable offered' (State) "True | $names | 0.4.0 Stable (latest) | Install Latest Mod True"
(F 'versionBox').SelectedIndex = 0; Is 'the beta is a choice' (State) "True | $names | 0.5.0 Beta (latest) | Install 0.5.0 True"
Click; Is 'unticked' (State) 'False | 0.4.0 Stable (latest) | 0.4.0 Stable (latest) | Install Latest Mod True'; Is 'saved' (Test-Path "$Work\hide-betas.txt") 'True'
Fresh $mixed; Is 'next start stays off' (F 'betaBox').Checked 'False'
Fresh $onlyBeta; Is 'off, only betas' (State) 'False |  |  | Install Latest Mod False'; (F 'versionLabel').Text; Shot '2_unticked'
Click; Is 'ticked again' (State) 'True | 0.3.11.1 Beta (latest); 0.3.11 Beta | 0.3.11.1 Beta (latest) | Install Latest Mod True'; Is 'no longer saved' (Test-Path "$Work\hide-betas.txt") 'False'
Have '0.4.0'; Fresh $mixed; Is 'has the stable' (State) "True | $($names.Replace('Stable (latest)', 'Stable (latest, installed)')) | 0.4.0 Stable (latest, installed) | Reinstall 0.4.0 True"; Shot '3_stable'
Have '0.4.1'; Fresh $mixed; Is 'has a beta' (State) "True | $($names.Replace('0.4.1 Beta', '0.4.1 Beta (installed)')) | 0.5.0 Beta (latest) | Update Mod True"; Shot '4_beta'
$two = Read '0.5.0 b', '0.4.1 s', '0.4.0 s'; Have '0.4.0'; Fresh $two
Is 'has an older stable' (State) 'True | 0.5.0 Beta (latest); 0.4.1 Stable (latest); 0.4.0 Stable (installed) | 0.4.1 Stable (latest) | Update Mod True'
$new = Read '4.10 p', '4.9 b', '3.14 s', '3.13 s', '0.4.0 p', '0.3.12.1 s'; Have '3.13'; Fresh $new
Is 'two numbers, on stable' (State) 'True | 4.10 Beta (latest); 4.9 Beta; 3.14 Stable (latest); 3.13 Stable (installed); 0.4.0 Beta; 0.3.12.1 Stable | 3.14 Stable (latest) | Update Mod True'
Have '0.4.0'; Fresh $new; Is 'old beta goes to the new beta' "$((F 'versionBox').Text) | $((F 'installButton').Text)" '4.10 Beta (latest) | Update Mod'
Have '0.3.12.1'; Fresh $new; Is 'old stable goes to the new stable' "$((F 'versionBox').Text) | $((F 'installButton').Text)" '3.14 Stable (latest) | Update Mod'
Have $null; Fresh (New-Object 'Collections.Generic.List[BPModManager.ModRelease]'); (F 'versionLabel').Text; Shot '5_none'
$w.Close(); "$script:bad bad"
