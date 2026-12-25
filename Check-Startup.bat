@echo off
rem Read-only: changes nothing in Windows or Pisonet. Writes Pisonet-report.txt next to this file.
net session >nul 2>&1
if errorlevel 1 if not "%~1"=="--no-admin" (
  powershell -NoProfile -Command "Start-Process -FilePath $env:ComSpec -ArgumentList '/c \"\"%~f0\" --no-admin\"' -Verb RunAs"
  exit /b
)
set "PISONET_CHECK=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "Invoke-Expression ([regex]::Split([IO.File]::ReadAllText($env:PISONET_CHECK), '(?m)^#PS#')[1])"
if not "%~2"=="--quiet" pause
exit /b
#PS#
$ErrorActionPreference = 'SilentlyContinue'
$exe = "$env:ProgramFiles\Pisonet\PisonetClient.exe"
$data = "$env:ProgramData\PisonetClient"
$flag = "$env:ProgramData\PisonetClient.session"
$os = Get-CimInstance Win32_OperatingSystem
$report = & {
  "PISONET STARTUP REPORT  $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
  "Windows: $($os.Caption) $($os.Version)   last boot: $($os.LastBootUpTime.ToString('yyyy-MM-dd HH:mm:ss'))"
  "Signed in: $((Get-CimInstance Win32_ComputerSystem).UserName)"
  ""
  "Program installed: $(Test-Path $exe)   date: $((Get-Item $exe).LastWriteTime)   size: $((Get-Item $exe).Length)"
  "Settings saved: $(Test-Path "$data\config.json")   date: $((Get-Item "$data\config.json").LastWriteTime)"
  "Stopped-with-PIN mark: $(Test-Path $flag)   date: $((Get-Item $flag).LastWriteTime)"
  "Fast Startup value (0 = off): $((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power').HiberbootEnabled)"
  "Running now: $((Get-Process PisonetClient | ForEach-Object { "$($_.Id) since $($_.StartTime)" }) -join ', ')"
  ""
  $task = Get-ScheduledTask -TaskName PisonetClient
  if ($task) {
    $info = $task | Get-ScheduledTaskInfo
    "Startup task: $($task.State)   last run: $($info.LastRunTime)   result: 0x$('{0:X}' -f $info.LastTaskResult)"
    "Trigger: $($task.Triggers[0].CimClass.CimClassName) enabled=$($task.Triggers[0].Enabled)   runs: $($task.Actions[0].Execute) $($task.Actions[0].Arguments)"
  } else { "Startup task: MISSING" }
  "Startup entry: $((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run').Pisonet)"
  Get-ChildItem "$env:SystemDrive\Users\*\AppData\Local\PisonetClient-start.txt" -Force | ForEach-Object { "$($_.FullName)"; Get-Content $_.FullName -Tail 20 }
  ""
  "Programs that undo changes on restart: $((Get-Service | Where-Object { $_.Name -match 'DFServ|DeepFreeze|ShadowDefender|RollbackRx|RebootRestore|ToolwizTimeFreeze' -or $_.DisplayName -match 'Deep Freeze|Shadow Defender|Rollback|Reboot Restore|Time Freeze' } | ForEach-Object { $_.DisplayName }) -join ', ')"
  "Antivirus: $((Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct).displayName -join ', ')"
  "Antivirus detections of Pisonet:"
  Get-MpThreatDetection | Where-Object { "$($_.Resources)" -match 'pisonet' } | Select-Object -First 5 | ForEach-Object { "  $($_.InitialDetectionTime) $($_.Resources -join '; ')" }
  ""
  "Pisonet crashes (last 3 days):"
  Get-WinEvent -FilterHashtable @{LogName='Application';ProviderName='.NET Runtime','Application Error';StartTime=(Get-Date).AddDays(-3)} | Where-Object Message -match 'PisonetClient' | Select-Object -First 3 | ForEach-Object { "$($_.TimeCreated)`r`n$($_.Message)" }
  Get-ChildItem "$env:SystemDrive\Users\*\AppData\Local\PisonetClient-error.txt" -Force | ForEach-Object { "$($_.FullName)"; Get-Content $_.FullName }
}
$out = Join-Path (Split-Path $env:PISONET_CHECK) 'Pisonet-report.txt'
$report | Out-File $out -Encoding utf8
$report
"`r`nSaved to $out"
