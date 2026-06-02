; Inno Setup script for Mermaid Diagram App (portable, self-contained WinUI 3 build)
;
; Prerequisites:
;   1. Install Inno Setup 6 (https://jrsoftware.org/isdl.php).
;   2. Publish the portable build first (see build-portable.ps1) so SourceDir below exists.
;
; Compile:
;   "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" MermaidDiagramApp.iss
;   (or open this file in the Inno Setup Compiler and press F9)
;
; Output: installer\Output\MermaidDiagramApp-Setup.exe

#define MyAppName "Mermaid Diagram App"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Mermaid Diagram App"
#define MyAppExeName "MermaidDiagramApp.exe"
; Folder that contains the published portable build (the output of build-portable.ps1).
#define SourceDir "D:\Tools\MermaidDiagram"

[Setup]
AppId={{8F3D2A14-6C5E-4B9A-9E21-MERMAIDDIAGRAM01}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
; Default install location; the user can change it during setup.
DefaultDirName={autopf}\MermaidDiagramApp
DefaultGroupName={#MyAppName}
; Per-user install requires no admin rights; switch to "admin" for an all-users install.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=Output
OutputBaseFilename=MermaidDiagramApp-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The self-contained WinUI 3 build is 64-bit only.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
; Recursively include the entire published portable build.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
; Start Menu shortcut
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
; Desktop shortcut (optional task)
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Remove the portable Data folder (logs/settings/recent files) on uninstall.
Type: filesandordirs; Name: "{app}\Data"
