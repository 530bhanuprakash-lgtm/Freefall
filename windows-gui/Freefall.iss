#ifndef MyAppVersion
  #define MyAppVersion "0.3.1"
#endif
#ifndef StageDir
  #define StageDir "..\clients\windows\packaging\out\stage"
#endif
#ifndef OutDir
  #define OutDir "..\out"
#endif

[Setup]
AppId={{9A3F2B1C-4D5E-4F6A-8B7C-1D2E3F4A5B6C}
AppName=Freefall
AppVersion={#MyAppVersion}
AppPublisher=Freefall
DefaultDirName={autopf}\Freefall
DefaultGroupName=Freefall
AllowNoIcons=yes
LicenseFile={#StageDir}\LICENSE.txt
OutputDir={#OutDir}
OutputBaseFilename=Freefall-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Freefall"; Filename: "{app}\FreefallApp.exe"
Name: "{group}\Freefall (Console)"; Filename: "{app}\freefall.cmd"
Name: "{group}\{cm:UninstallProgram,Freefall}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Freefall"; Filename: "{app}\FreefallApp.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\FreefallApp.exe"; Description: "{cm:LaunchProgram,Freefall}"; Flags: nowait postinstall skipifsilent
