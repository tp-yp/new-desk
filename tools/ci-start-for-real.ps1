# CI only: starts a packaged NewDesk for real, as a user would on a fresh PC, lets it run, prints its logs
# and fails if it did not stay up (the watchdog logs every crash). Then closes it the clean way.
param([Parameter(Mandatory)] [string] $Package)

$data = "$env:LOCALAPPDATA/NewDesk"
$logs = "$data/logs"
Remove-Item -Recurse -Force $logs, "$data/NewDesk-crash-report.txt" -ErrorAction SilentlyContinue

$p = Start-Process "$Package/NewDesk.Shell.exe" -PassThru
Start-Sleep -Seconds 45
$alive = -not $p.HasExited
"---- shell.log"; Get-Content "$logs/shell.log" -ErrorAction SilentlyContinue | Select-Object -Last 150
"---- watchdog.log"; Get-Content "$logs/watchdog.log" -ErrorAction SilentlyContinue
$q = Start-Process "$Package/NewDesk.Shell.exe" -ArgumentList '--exit' -PassThru
$q.WaitForExit(30000) | Out-Null
Start-Sleep -Seconds 3
# A crash report means the watchdog gave up and is showing its message: close it.
Get-Process NewDesk.Watchdog -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
$crashed = Select-String -Path "$logs/watchdog.log" -Pattern 'crashed|could not start' -Quiet -ErrorAction SilentlyContinue
if (-not $alive -or $crashed) { throw "NewDesk did not stay up (alive: $alive, crashed: $crashed)" }
