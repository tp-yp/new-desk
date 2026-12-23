param($Package)
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class W {
 [DllImport("user32.dll")] static extern bool EnumWindows(P p, IntPtr l); delegate bool P(IntPtr h, IntPtr l);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int p);
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
 [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
 [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, IntPtr e);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
 public struct R { public int L,T,Rt,B; }
 public static List<string> Of(int pid) { var o = new List<string>(); EnumWindows((h,l)=>{ int p; GetWindowThreadProcessId(h,out p); if(p==pid&&IsWindowVisible(h)){ R r; GetWindowRect(h,out r); var s=new StringBuilder(200); GetWindowText(h,s,200); o.Add(r.L+","+r.T+","+r.Rt+","+r.B+","+s);} return true; }, IntPtr.Zero); return o; }
}
'@
[W]::SetProcessDPIAware() | Out-Null
New-Item -ItemType Directory -Force shots | Out-Null
$log = "$env:LOCALAPPDATA/NewDesk/logs/shell.log"
function Shot($n) { $b=[Windows.Forms.Screen]::PrimaryScreen.Bounds; $i=New-Object Drawing.Bitmap $b.Width,$b.Height; $g=[Drawing.Graphics]::FromImage($i); $g.CopyFromScreen(0,0,0,0,$i.Size); $j="$pwd/shots/$n.jpg"; $i.Save($j,[Drawing.Imaging.ImageFormat]::Jpeg); "IMG $n " + [Convert]::ToBase64String([IO.File]::ReadAllBytes($j)) }
function MoveTo($x,$y) { [W]::SetCursorPos($x-3,$y) | Out-Null; [W]::mouse_event(1,2,0,0,0); Start-Sleep -m 60; [W]::mouse_event(1,1,0,0,0) }
function Link($name) { $exe="$env:TEMP\$name.exe"; Copy-Item C:\Windows\System32\notepad.exe $exe; $s=(New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Programs')+"\$name.lnk"); $s.TargetPath=$exe; $s.Save() }
Set-Content "$([Environment]::GetFolderPath('Desktop'))\Report.txt" ('hello ' * 3000)
foreach ($mode in 'explorer','alone') {
  "######## $mode"
  Remove-Item $log -ErrorAction SilentlyContinue
  if ($mode -eq 'alone') {
    Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' AutoRestartShell 0
    Stop-Process -Name explorer -Force; Start-Sleep 2
    $p = Start-Process "$Package/NewDesk.Shell.exe" -ArgumentList '--as-shell' -PassThru
  } else { $p = Start-Process "$Package/NewDesk.Shell.exe" -PassThru }
  Start-Sleep 15
  Link "Fresh$mode"; Start-Sleep 9
  "-- after install"; Select-String $log -Pattern 'Start: ' | % Line
  Remove-Item "$([Environment]::GetFolderPath('Programs'))\Fresh$mode.lnk","$env:TEMP\Fresh$mode.exe"; Start-Sleep 4
  "-- after uninstall"; Select-String $log -Pattern 'Start: ' | % Line | Select -Last 2
  Get-Process | ? MainWindowTitle | % { "win: $($_.Name) $($_.MainWindowTitle)" }
  $n = Start-Process C:\Windows\System32\notepad.exe -PassThru; Start-Sleep 3
  $before = [W]::Of($p.Id); $before
  $b=[Windows.Forms.Screen]::PrimaryScreen.Bounds; $y=$b.Height-20; $found=$null
  for ($x=[int]($b.Width*0.75); $x -gt $b.Width*0.25 -and -not $found; $x-=22) {
    MoveTo $x $y; Start-Sleep -m 750
    $new = [W]::Of($p.Id) | ? { $before -notcontains $_ -and ($_ -split ',')[3] -as [int] -and [int]($_ -split ',')[3]-[int]($_ -split ',')[1] -gt 100 }
    if ($new) { $found=@($new)[0] }
  }
  "preview: $found"; Shot "$mode-preview"
  if ($found) {
    $r=$found -split ','; MoveTo ([int]$r[2]-29) ([int]$r[1]+29); Start-Sleep -m 200
    [W]::mouse_event(2,0,0,0,0); [W]::mouse_event(4,0,0,0,0); Start-Sleep -m 400
    "still there after X: $([bool]([W]::Of($p.Id) | ? { $_ -eq $found })); notepad exited: $($n.WaitForExit(2000))"; Shot "$mode-after-x"
  }
  Get-Process WindowsTerminal -ErrorAction SilentlyContinue | % { [W]::ShowWindow($_.MainWindowHandle, 6) | Out-Null }; Start-Sleep 1
  # Rest on each desktop icon place in the first column until something pops up.
  $before = [W]::Of($p.Id); $tip=$null
  foreach ($x in 45,140,985) { foreach ($iy in 40,130,220,310) { if (-not $tip) { MoveTo $x $iy; Start-Sleep -m 1400; $tip=[W]::Of($p.Id) | ? { $before -notcontains $_ } } } }
  "tip: $tip"; Shot "$mode-tip"
  Start-Process "$Package/NewDesk.Shell.exe" -ArgumentList '--exit' -Wait; Start-Sleep 2
  Get-Process NewDesk* -ErrorAction SilentlyContinue | Stop-Process -Force
}
Select-String $log -Pattern 'fail|error|exception' | % Line | Select -First 20
