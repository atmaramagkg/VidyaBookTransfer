; Inno Setup script for Vidya Book Transfer.
; Build the app first:
;   dotnet publish src\VidyaTransfer.App\VidyaTransfer.App.csproj -p:PublishProfile=win-x64
; Then compile this file with Inno Setup 6 (ISCC.exe).

#define AppName "Vidya Book Transfer"
#define AppExe "VidyaTransfer.exe"
#define AppVersion "1.2.0"
#define AppPublisher "Vidya Book Transfer"
#define SourceExe "..\publish\win-x64\VidyaTransfer.exe"

[Setup]
AppId={{6E24C0B5-8D2A-4A0F-9F5C-3D8B6A1E7F42}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\Vidya Book Transfer
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\publish\installer
OutputBaseFilename=VidyaBookTransfer-{#AppVersion}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName={#AppName}
MinVersion=10.0

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: {#SourceExe}; DestDir: {app}; DestName: {#AppExe}; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
