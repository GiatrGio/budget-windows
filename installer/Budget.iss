; Builds the installer people download. Installs for the current user only, so
; Windows never asks for an administrator.
;   iscc /DAppVersion=1.0.0 /DSource=..\dist\app installer\Budget.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef Source
  #define Source "..\dist\app"
#endif

[Setup]
AppId={{7D0B1C52-6B0E-4F0B-9E44-2F2B6C1E9A31}
AppName=Budget
AppVersion={#AppVersion}
AppVerName=Budget {#AppVersion}
AppPublisher=Giorgos Giatrakis
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Budget
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=Budget-Setup-{#AppVersion}
SetupIconFile=..\src\Budget\Assets\Budget.ico
UninstallDisplayIcon={app}\Budget.exe
UninstallDisplayName=Budget
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel2=This installs [name/ver] on your PC.%n%nWhen it opens for the first time, a short guide helps you connect your bank.

[Tasks]
Name: "desktopicon"; Description: "Put Budget on the desktop"; Flags: unchecked

[InstallDelete]
; An update leaves nothing of the previous version behind.
Type: filesandordirs; Name: "{app}\*"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{userprograms}\Budget"; Filename: "{app}\Budget.exe"
Name: "{userdesktop}\Budget"; Filename: "{app}\Budget.exe"; Tasks: desktopicon

[Registry]
; The bank's reply comes back as a budgetapp:// address, which opens the app.
Root: HKCU; Subkey: "Software\Classes\budgetapp"; ValueType: string; ValueData: "URL:Budget bank sign-in"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\budgetapp"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\budgetapp\DefaultIcon"; ValueType: string; ValueData: """{app}\Budget.exe"",0"
Root: HKCU; Subkey: "Software\Classes\budgetapp\shell\open\command"; ValueType: string; ValueData: """{app}\Budget.exe"" ""%1"""

[Run]
Filename: "{app}\Budget.exe"; Description: "Open Budget"; Flags: nowait postinstall skipifsilent
