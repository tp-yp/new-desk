; NewDesk's installer (Inno Setup 6). CI builds it from the published folder:
;   iscc /DAppVersion=1.0.0 /DSourceDir=..\out\NewDesk /DSourceDirArm64=..\out\NewDesk-arm64 /DOutputName=NewDesk-1.0-Setup installer\NewDesk.iss
; Installs for this user only (no admin rights), like the rest of NewDesk.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\out\NewDesk"
#endif
#ifndef SourceDirArm64
  #define SourceDirArm64 "..\out\NewDesk-arm64"
#endif
#ifndef OutputName
  #define OutputName "NewDesk-Setup"
#endif

[Setup]
AppId={{6F1C2B4E-8C1D-4E1B-9C55-4E7A0B3D2A11}
AppName=NewDesk
AppVersion={#AppVersion}
AppVerName=NewDesk {#AppVersion}
AppPublisher=NewDesk
DefaultDirName={localappdata}\Programs\NewDesk
DefaultGroupName=NewDesk
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible or arm64
ArchitecturesInstallIn64BitMode=x64compatible or arm64
MinVersion=10.0.22000
OutputDir=..\out\installer
OutputBaseFilename={#OutputName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\assets\NewDesk.ico
UninstallDisplayName=NewDesk
UninstallDisplayIcon={app}\NewDesk.Shell.exe
; NewDesk is closed the clean way in [Code] below, not by Windows' Restart Manager (which would kill it).
CloseApplications=no
RestartApplications=no
; While this exists, a NewDesk that something starts (Explorer coming back and running the Startup folder) closes again.
SetupMutex=NewDeskSetup

[Languages]
Name: "hebrew"; MessagesFile: "compiler:Languages\Hebrew.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
hebrew.StartNow=הפעל את NewDesk עכשיו
english.StartNow=Start NewDesk now
hebrew.StillRunning=NewDesk עדיין פועל ולא נסגר. סגור אותו (או הפעל מחדש את המחשב) ונסה שוב.
english.StillRunning=NewDesk is still running and did not close. Close it (or restart the computer) and try again.
hebrew.StartAtSignIn=הפעל את NewDesk בכל כניסה למחשב
english.StartAtSignIn=Start NewDesk every time I sign in
hebrew.DesktopIcon=צור קיצור דרך בשולחן העבודה
english.DesktopIcon=Create a desktop shortcut
hebrew.RestoreTaskbar=שחזור שורת המשימות של Windows
english.RestoreTaskbar=Restore the Windows taskbar

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked
Name: "startup"; Description: "{cm:StartAtSignIn}"; Flags: unchecked

[Files]
; The native build for the PC's processor: ARM64 on Windows on ARM (Snapdragon), x64 everywhere else.
#if DirExists(SourceDirArm64)
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: not IsArm64
Source: "{#SourceDirArm64}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: IsArm64
#else
; A test build without the ARM64 package: the x64 build everywhere (ARM PCs run it under emulation).
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#endif

[Icons]
Name: "{autoprograms}\NewDesk"; Filename: "{app}\NewDesk.Shell.exe"
Name: "{autoprograms}\{cm:RestoreTaskbar}"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\restore-taskbar.ps1"""
Name: "{autodesktop}\NewDesk"; Filename: "{app}\NewDesk.Shell.exe"; Tasks: desktopicon
Name: "{userstartup}\NewDesk"; Filename: "{app}\NewDesk.Shell.exe"; Tasks: startup

[Run]
Filename: "{app}\NewDesk.Shell.exe"; Parameters: "--from-setup"; Description: "{cm:StartNow}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Gives this user's sign-in back to Explorer if NewDesk was made the shell, and closes NewDesk the clean
; way (Windows' taskbar comes back) before its files are removed.
Filename: "{app}\NewDesk.Shell.exe"; Parameters: "--uninstall"; Flags: waituntilterminated runhidden; RunOnceId: "NewDeskUninstall"

[Code]
function OpenEvent(Access: LongWord; Inherit: Boolean; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Boolean; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean; external 'CloseHandle@kernel32.dll stdcall';

// How many copies of one of NewDesk's programs run from the install folder; with Stop, ends them.
function Running(FileName: String; Stop: Boolean): Integer;
var
  Path: String;
  Locator, Service, Found: Variant;
  I: Integer;
begin
  Result := 0;
  Path := ExpandConstant('{app}\') + FileName;
  StringChangeEx(Path, '\', '\\', True);
  StringChangeEx(Path, '''', '\''', True);
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Found := Service.ExecQuery('SELECT * FROM Win32_Process WHERE ExecutablePath = ''' + Path + '''');
    Result := Found.Count;
    if Stop then
      for I := 0 to Result - 1 do
        Found.ItemIndex(I).Terminate(0);
  except
    Log('Could not check for ' + FileName + ': ' + GetExceptionMessage);
  end;
end;

function WaitUntilClosed(FileName: String; Seconds: Integer): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 0 to Seconds * 2 do
  begin
    Result := Running(FileName, False) = 0;
    if Result then Exit;
    Sleep(500);
  end;
  Log(FileName + ' is still running.');
end;

// Before files are replaced: a running NewDesk closes itself the clean way (as from its menu). Both of its
// programs hold the files, so both must be gone; one that is stuck is ended.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  Exe: String;
  Event: THandle;
begin
  Result := '';
  Exe := ExpandConstant('{app}\NewDesk.Shell.exe');
  if not FileExists(Exe) then Exit;
  Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if not WaitUntilClosed('NewDesk.Shell.exe', 5) then
  begin
    // Tells the watchdog that this is on purpose: it gives Windows back and does not start NewDesk again.
    Event := OpenEvent(2, False, 'Local\NewDesk.CleanExit');
    if Event <> 0 then
    begin
      SetEvent(Event);
      CloseHandle(Event);
    end;
    Running('NewDesk.Shell.exe', True);
  end;
  // The watchdog closes last: it brings Explorer back first when NewDesk was the only shell.
  if not WaitUntilClosed('NewDesk.Watchdog.exe', 30) then
    Running('NewDesk.Watchdog.exe', True);
  if not WaitUntilClosed('NewDesk.Shell.exe', 5) or not WaitUntilClosed('NewDesk.Watchdog.exe', 5) then
    Result := CustomMessage('StillRunning');
end;
