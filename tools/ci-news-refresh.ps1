# CI only: checks that the headlines are read again every few minutes as set, not only once at start.
# Starts the packaged NewDesk with headlines read every 15 seconds, lets it run, and counts the readings
# in shell.log. Then closes it the clean way and removes the test settings.
param([Parameter(Mandatory)] [string] $Package, [int] $Seconds = 80)

$data = "$env:LOCALAPPDATA/NewDesk"
$logs = "$data/logs"
New-Item -ItemType Directory -Force $data | Out-Null
Remove-Item -Recurse -Force $logs -ErrorAction SilentlyContinue
$settings = "$data/settings.json"
$saved = if (Test-Path $settings) { Get-Content $settings -Raw } else { $null }
'{ "WidgetsOnline": true, "NewsMinutes": 0.25 }' | Set-Content $settings

$p = Start-Process "$Package/NewDesk.Shell.exe" -PassThru
Start-Sleep -Seconds $Seconds
$q = Start-Process "$Package/NewDesk.Shell.exe" -ArgumentList '--exit' -PassThru
$q.WaitForExit(30000) | Out-Null
Start-Sleep -Seconds 3
Get-Process NewDesk.Watchdog -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
if ($saved) { $saved | Set-Content $settings } else { Remove-Item $settings -ErrorAction SilentlyContinue }

"---- Widgets lines in shell.log"
$lines = Get-Content "$logs/shell.log" -ErrorAction SilentlyContinue | Where-Object { $_ -match 'Widgets:' }
$lines
$reads = ($lines | Where-Object { $_ -match 'Widgets: read \d+ headline' }).Count
"Headline readings in $Seconds s: $reads"
if ($reads -lt 3) { throw "The headlines were read $reads time(s) in $Seconds s with a 15 s interval; expected at least 3." }
