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

[Languages]
Name: "hebrew"; MessagesFile: "compiler:Languages\Hebrew.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
hebrew.StartNow=הפעל את NewDesk עכשיו
english.StartNow=Start NewDesk now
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
Filename: "{app}\NewDesk.Shell.exe"; Description: "{cm:StartNow}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Gives this user's sign-in back to Explorer if NewDesk was made the shell, and closes NewDesk the clean
; way (Windows' taskbar comes back) before its files are removed.
Filename: "{app}\NewDesk.Shell.exe"; Parameters: "--uninstall"; Flags: waituntilterminated runhidden; RunOnceId: "NewDeskUninstall"

[Code]
// Before files are replaced: a running NewDesk closes itself the clean way (as from its menu).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  Exe: String;
begin
  Result := '';
  Exe := ExpandConstant('{app}\NewDesk.Shell.exe');
  if FileExists(Exe) then
    Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;
