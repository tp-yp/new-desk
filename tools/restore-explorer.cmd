@echo off
rem NewDesk: gives this user's sign-in back to Explorer and starts Explorer now.
rem Run it from Task Manager (Ctrl+Shift+Esc, "Run new task") if NewDesk ever leaves you without a taskbar.
reg delete "HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon" /v Shell /f
del "%LOCALAPPDATA%\NewDesk\shell-backup.json" 2>nul
taskkill /im NewDesk.Watchdog.exe /f 2>nul
taskkill /im NewDesk.Shell.exe /f 2>nul
rem Windows' app host (started by NewDesk for apps from the Store) would keep Explorer from becoming the shell.
taskkill /im ShellAppRuntime.exe /f 2>nul
start "" "%WINDIR%\explorer.exe"
