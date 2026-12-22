# Installs, reinstalls and uninstalls RogControl-Setup.exe silently and checks the result. For the build machine
# (.github/workflows/release.yml) only: it changes C:\Program Files and the logon tasks. RogControl itself is never started.
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$PublishDir)
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for the build machine: it installs and removes RogControl.' }

$app = Join-Path $env:ProgramFiles 'RogControl'
$un = "$app.uninstall"
$key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RogControl_is1'
$link = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'RogControl.lnk'
$data = Join-Path $env:ProgramData 'RogControl'

function Check($ok, $what) { if (-not $ok) { throw "FAILED: $what" }; Write-Host "ok: $what" }
function Install($extra) {
  $p = Start-Process $Setup -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$env:RUNNER_TEMP\setup.log") + $extra) -Wait -PassThru
  if ($p.ExitCode -ne 0) { Get-Content "$env:RUNNER_TEMP\setup.log" | Select-Object -Last 15 | Write-Host }
  $p.ExitCode
}
function Uninstall {
  # The uninstaller goes on in a copy of itself, so wait for its registry entry and folder to go.
  Start-Process "$un\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
  for ($i = 0; $i -lt 60 -and ((Test-Path $key) -or (Test-Path $un)); $i++) { Start-Sleep -Milliseconds 500 }
}
function Names($dir) { (Get-ChildItem $dir -Recurse -File | ForEach-Object { $_.FullName.Substring((Resolve-Path $dir).Path.Length) } | Sort-Object) -join "`n" }

# Exit code 7: PrepareToInstall refused. Another folder is refused.
Check ((Install @('/DIR=C:\RogControlElsewhere')) -eq 7 -and -not (Test-Path 'C:\RogControlElsewhere')) 'another folder is refused'

# Over an older copy unzipped by hand: its left-over build files go, a file of the user stays.
New-Item -ItemType Directory "$app\runtimes\old" -Force | Out-Null
Set-Content "$app\Old.Library.dll" 'x'; Set-Content "$app\runtimes\old\x.dll" 'x'
Set-Content "$app\my-notes.txt" 'x'
Check ((Install @()) -eq 0) 'install'
Check (Test-Path "$app\my-notes.txt") 'a file of the user is kept'
Remove-Item "$app\my-notes.txt"
Check ((Names $app) -eq (Names $PublishDir)) 'the program folder holds exactly the release'
Check (Test-Path "$un\unins000.exe") 'the uninstaller is outside the program folder'
Check (Test-Path $link) 'Start menu shortcut'
$want = (Get-Item "$app\RogControl.App.exe").VersionInfo
$r = Get-ItemProperty $key
Check ($r.DisplayVersion -eq ('{0}.{1}.{2}.{3}' -f $want.FileMajorPart, $want.FileMinorPart, $want.FileBuildPart, $want.FilePrivatePart)) "version in Installed apps is $($r.DisplayVersion)"
Check ($r.InstallLocation.TrimEnd('\') -eq $app) 'install location in the registry'

# Refused while RogControl runs (a harmless program under its name stands in for it).
$fake = Join-Path $env:RUNNER_TEMP 'RogControl.App.exe'
Copy-Item "$env:SystemRoot\System32\ping.exe" $fake
$p = Start-Process $fake -ArgumentList '-n', '600', '127.0.0.1' -PassThru -WindowStyle Hidden
try { Check ((Install @()) -eq 7) 'refused while RogControl runs' } finally { Stop-Process -Id $p.Id -Force; $p.WaitForExit() }

Check ((Install @()) -eq 0) 'install again over itself'

# Uninstall after an in-app update that added a file and kept a backup; the task of this copy goes, the settings stay.
Set-Content "$app\Added.By.Update.dll" 'x'
New-Item -ItemType Directory "$app.previous" -Force | Out-Null; Set-Content "$app.previous\a.dll" 'x'
New-Item -ItemType Directory $data -Force | Out-Null; Set-Content "$data\settings.json" '{}'
# Like Services/StartupService.cs writes it: the path without quotes.
Register-ScheduledTask -TaskName RogControl -Action (New-ScheduledTaskAction -Execute "$app\RogControl.Autostart.exe" -Argument '--unattended') -Trigger (New-ScheduledTaskTrigger -AtLogOn) | Out-Null
Uninstall
foreach ($x in $app, $un, "$app.previous", $link, $key) { Check (-not (Test-Path $x)) "removed: $x" }
Check (-not (Get-ScheduledTask -TaskName RogControl -ErrorAction SilentlyContinue)) 'autostart task removed'
Check (Test-Path "$data\settings.json") 'settings kept'

# A task whose path is in quotes goes too.
Check ((Install @()) -eq 0) 'install after uninstall'
schtasks /Create /TN RogControl /SC ONCE /ST 00:00 /TR "'$app\RogControl.exe' --unattended" /F | Out-Null
Check ($LASTEXITCODE -eq 0) 'task with a quoted path created'
Uninstall
Check (-not (Get-ScheduledTask -TaskName RogControl -ErrorAction SilentlyContinue)) 'autostart task with a quoted path removed'

# A task that starts another copy is left alone.
Check ((Install @()) -eq 0) 'install once more'
schtasks /Create /TN RogControl /SC ONCE /ST 00:00 /TR 'C:\Other\RogControl.exe' /F | Out-Null
Uninstall
Check ([bool](Get-ScheduledTask -TaskName RogControl -ErrorAction SilentlyContinue)) 'task of another copy kept'
Unregister-ScheduledTask -TaskName RogControl -Confirm:$false
Remove-Item $data -Recurse -Force
Write-Host 'Installer test passed.'
