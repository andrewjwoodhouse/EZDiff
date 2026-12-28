; Copyright (c) 2026 Andrew Woodhouse.
; Licensed under the MIT License.
;
; Inno Setup 6 script for building a classic Windows Setup executable
; from the published single-file EZDiff.exe and Samples folder.
; Usage: ISCC.exe installer\EZDiff.iss

#define MyAppName "EZDiff"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Andrew Woodhouse"
#define MyAppExeName "EZDiff.exe"

[Setup]
AppId={{4B0F032A-762A-4E31-B2FB-1F9238E0C990}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=Copyright (c) 2026 Andrew Woodhouse
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE.md
OutputDir=..\publish
OutputBaseFilename=EZDiff-Setup-{#MyAppVersion}-x64
SetupIconFile=..\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "installsamples"; Description: "Install sample comparison files (.docx, .txt, .bin)"; GroupDescription: "Additional components:"

[Files]
Source: "..\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\Samples\*"; DestDir: "{app}\Samples"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: installsamples

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Sample Files"; Filename: "{app}\Samples"; Tasks: installsamples
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

