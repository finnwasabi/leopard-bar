# Installs into a scratch folder, upgrades while running and uninstalls. Refuses to run next to a real installation.
param([Parameter(Mandatory)][string]$Scratch)
$ErrorActionPreference = 'Stop'
$uninst = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{B0A4C2E1-6C0B-4B7E-9A55-3F1D7C92E916}_is1'
if ((Test-Path $uninst) -or (Get-Process LeopardBar, LeopardBar.Agent -ErrorAction SilentlyContinue)) { throw 'Leopard Bar is already installed or running' }
$setup = (Get-Item "$PSScriptRoot\..\artifacts\installer\LeopardBar-Setup-*.exe" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
$dir = Join-Path $Scratch 'app'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$link = "$([Environment]::GetFolderPath('Programs'))\Leopard Bar.lnk"
$config = "$env:APPDATA\LeopardBar\config.json"
$log = "$env:LOCALAPPDATA\LeopardBar\logs"
$bad = 0
function Check($what, $ok) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:bad++ } }
function Setup { (Start-Process $setup "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$dir`"" -PassThru -Wait).ExitCode }
function Agent { (Get-Process LeopardBar.Agent -ErrorAction SilentlyContinue).Id }
function Wait-For([scriptblock]$what, $seconds = 20) { for ($i = 0; $i -lt $seconds * 5; $i++) { if (& $what) { return $true }; Start-Sleep -Milliseconds 200 }; $false }

Check 'installs' ((Setup) -eq 0)
Check 'has both programs, themes and fonts' (-not ('LeopardBar.exe', 'LeopardBar.Agent.exe', 'libSkiaSharp.dll', 'turbojpeg.dll', 'battery-core.dll', 'themes\eyeshine\theme.json', 'fonts', 'LICENSE', 'THIRD_PARTY_NOTICES.md' | Where-Object { -not (Test-Path "$dir\$_") }))
Check 'starts with Windows' ((Get-ItemProperty $run).LeopardBar -eq "`"$dir\LeopardBar.Agent.exe`"")
Check 'is in the Start menu' (Test-Path $link)

Start-Process "$dir\LeopardBar.Agent.exe"
$pipe = $null
Check 'the agent answers' (Wait-For { [IO.Directory]::GetFiles('\\.\pipe\') -contains '\\.\pipe\LeopardBar' })
Start-Process "$dir\LeopardBar.exe"
Check 'the window opens' (Wait-For { (Get-Process LeopardBar -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0) })
Start-Sleep 3
Check 'the window stays open' ([bool](Get-Process LeopardBar -ErrorAction SilentlyContinue))

Remove-ItemProperty $run LeopardBar
$before = Agent
Check 'upgrades while running' ((Setup) -eq 0)
Check 'the agent comes back' (Wait-For { ($now = Agent) -and $now -ne $before })
Check 'the window comes back' (Wait-For { Get-Process LeopardBar -ErrorAction SilentlyContinue })
Check 'an upgrade leaves autostart off' ($null -eq (Get-ItemProperty $run).LeopardBar)
Set-ItemProperty $run LeopardBar "`"$dir\LeopardBar.Agent.exe`""
Start-Sleep 3

Start-Process "$dir\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES' -Wait
Check 'uninstall stops both' (Wait-For { -not (Get-Process LeopardBar, LeopardBar.Agent -ErrorAction SilentlyContinue) })
Check 'uninstall removes the files' (Wait-For { -not (Test-Path $dir) })
Check 'uninstall removes autostart' ($null -eq (Get-ItemProperty $run).LeopardBar)
Check 'uninstall removes the shortcut' (-not (Test-Path $link))
Check 'uninstall keeps the data' (Test-Path $log)
Check 'nothing crashed' (-not (Select-String -Path "$log\*" -Pattern 'fatal' -Quiet))
if ($bad) { Get-ChildItem $log -File | ForEach-Object { "--- $($_.Name)"; Get-Content $_ -Tail 40 } }
exit $bad
