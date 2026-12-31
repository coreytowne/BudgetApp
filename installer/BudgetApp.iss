#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef SourceDir
  #define SourceDir "..\publish-win"
#endif

#ifndef OutputDir
  #define OutputDir ".."
#endif

[Setup]
AppId={{B7D5A4E2-8C43-4F6D-9B31-3E7C9C2A5F14}}
AppName=BudgetApp
AppVersion={#MyAppVersion}
AppPublisher=BudgetApp
AppPublisherURL=https://github.com/coreytowne/BudgetApp
AppSupportURL=https://github.com/coreytowne/BudgetApp/issues
DefaultDirName={autopf}\BudgetApp
DefaultGroupName=BudgetApp
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
SetupIconFile={#SourceDir}\appicon.ico
UninstallDisplayIcon={app}\BudgetApp.Maui.exe
OutputDir={#OutputDir}
OutputBaseFilename=BudgetApp-v{#MyAppVersion}-win-x64-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\BudgetApp"; Filename: "{app}\BudgetApp.Maui.exe"
Name: "{autodesktop}\BudgetApp"; Filename: "{app}\BudgetApp.Maui.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\BudgetApp.Maui.exe"; Description: "{cm:LaunchProgram,BudgetApp}"; Flags: nowait postinstall skipifsilent
