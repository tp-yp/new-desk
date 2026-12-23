# CI only: installs NewDesk, then installs again over a running NewDesk that is stuck, while something
# keeps starting it again until the installer is ready to copy. The second install must replace the files without an error.
param([Parameter(Mandatory)] [string] $Setup)

Add-Type -Name P -Namespace N -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h);'
$dir = "$env:TEMP/newdesk-install-over"
$args1 = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=$dir"
function Install($log) {
  $s = Start-Process $Setup -ArgumentList ($args1 + "/LOG=$log") -PassThru
  if (-not $s.WaitForExit(150000)) { $s.Kill(); Get-Content $log -Tail 40; throw 'the installer did not finish' }
  if ($s.ExitCode -ne 0) { Get-Content $log -Tail 40; throw "the installer failed with exit code $($s.ExitCode)" }
}
Install "$env:TEMP/install-1.log"
$shell = Start-Process "$dir/NewDesk.Shell.exe" -PassThru
Start-Sleep 12
if ($shell.HasExited) { throw 'NewDesk did not stay up' }
[N.P]::NtSuspendProcess($shell.Handle) | Out-Null
$again = Start-Job { param($exe) 1..9 | ForEach-Object { Start-Process $exe; Start-Sleep 2 } } -ArgumentList "$dir/NewDesk.Shell.exe"
try { Install "$env:TEMP/install-2.log" } finally { Stop-Job $again }
Select-String "$env:TEMP/install-2.log" -Pattern 'still running|DeleteFile|in use|Could not check' | ForEach-Object Line
if (-not $shell.HasExited) { throw 'the stuck NewDesk is still running' }
if (Select-String "$env:TEMP/install-2.log" -Pattern 'DeleteFile failed|Could not check' -Quiet) { throw 'files were in use' }
Start-Process "$dir/NewDesk.Shell.exe" -ArgumentList '--exit' -Wait
Get-Process NewDesk* -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Process "$dir/unins000.exe" -ArgumentList '/VERYSILENT' -Wait
'Installed over a stuck NewDesk without an error.'
