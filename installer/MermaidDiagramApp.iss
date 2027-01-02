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
; To package a publish output from another folder, override SourceDir on the command line:
;   ISCC.exe /DSourceDir="C:\path\to\publish" MermaidDiagramApp.iss
;
; Output: installer\Output\MermaidDiagramApp-Setup-<version>.exe

#define MyAppName "Mermaid Diagram App"
#define MyAppVersion "2.1.0"
#define MyAppPublisher "Mermaid Diagram App"
#define MyAppExeName "MermaidDiagramApp.exe"
; ProgId used for the optional .md file association (same as scripts\register-md-association.ps1).
#define MyProgId "MermaidDiagram.Markdown"
; Folder that contains the published portable build (the output of build-portable.ps1).
; Everything in it is packaged recursively, including the bundled Assets (mermaid.min.js,
; markdown-it.min.js, highlight.min.js, KaTeX, UnifiedRenderer.html, ...) and bundled-plugins\.
; Can be overridden with ISCC.exe /DSourceDir=...
#ifndef SourceDir
  #define SourceDir "D:\Tools\MermaidDiagram"
#endif
#if !FileExists(AddBackslash(SourceDir) + MyAppExeName)
  #error MermaidDiagramApp.exe was not found in SourceDir. Run build-portable.ps1 first or pass /DSourceDir=<publish folder>.
#endif

[Setup]
AppId={{8F3D2A14-6C5E-4B9A-9E21-MERMAIDDIAGRAM01}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#MyAppVersion}
; Default install location; the user can change it during setup.
DefaultDirName={autopf}\MermaidDiagramApp
DefaultGroupName={#MyAppName}
; Per-user install requires no admin rights; switch to "admin" for an all-users install.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=Output
OutputBaseFilename=MermaidDiagramApp-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The self-contained WinUI 3 build is 64-bit only.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=
; Refresh Explorer after (un)registering the .md association.
ChangesAssociations=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce
Name: "associatemd"; Description: "Associate .md files with {#MyAppName}"; GroupDescription: "File associations:"; Flags: checkedonce

[InstallDelete]
; v1.9: bundled plugins are read-only app content (shipped in {app}\bundled-plugins). Remove the old copy before
; installing so files dropped from a bundled plugin don't linger after an upgrade. User plugins live in Data\plugins
; and are never touched.
; bundled-plugins: drawio-interop, plantuml-interop, cloud-icons
Type: filesandordirs; Name: "{app}\bundled-plugins"

[Files]
; Recursively include the entire published portable build. The Data folder is excluded: it holds
; per-user state (settings.json with the Outline / panel layout toggles, theme, zoom and font size,
; session.json with the open tabs, recent files, logs) that
; appears in SourceDir if the build was ever run from there, and must never overwrite the
; installed user's own Data folder on upgrade.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "\Data,\Data\*"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
; Start Menu shortcut
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
; Desktop shortcut (optional task)
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
; .md file association (optional "associatemd" task). HKA resolves to HKCU for the default
; per-user install (and HKLM if the user chooses an all-users install).
; ProgId
Root: HKA; Subkey: "Software\Classes\{#MyProgId}"; ValueType: string; ValueName: ""; ValueData: "Markdown Document"; Flags: uninsdeletekey; Tasks: associatemd
Root: HKA; Subkey: "Software\Classes\{#MyProgId}"; ValueType: string; ValueName: "FriendlyTypeName"; ValueData: "Markdown Document"; Tasks: associatemd
Root: HKA; Subkey: "Software\Classes\{#MyProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"",0"; Tasks: associatemd
Root: HKA; Subkey: "Software\Classes\{#MyProgId}\shell\open"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#MyAppName}"; Tasks: associatemd
Root: HKA; Subkey: "Software\Classes\{#MyProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: associatemd
; .md -> ProgId. The default value is only removed on uninstall if it still points at us (see [Code]).
Root: HKA; Subkey: "Software\Classes\.md"; ValueType: string; ValueName: ""; ValueData: "{#MyProgId}"; Tasks: associatemd
Root: HKA; Subkey: "Software\Classes\.md\OpenWithProgids"; ValueType: none; ValueName: "{#MyProgId}"; ValueData: ""; Flags: uninsdeletevalue; Tasks: associatemd
; "Open with" list
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey; Tasks: associatemd
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"",0"; Tasks: associatemd
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: associatemd
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\SupportedTypes"; ValueType: string; ValueName: ".md"; ValueData: ""; Tasks: associatemd
; Settings > Default apps
Root: HKA; Subkey: "Software\MermaidDiagramApp\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey; Tasks: associatemd
Root: HKA; Subkey: "Software\MermaidDiagramApp\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "View and edit Markdown and Mermaid diagrams with live preview."; Tasks: associatemd
Root: HKA; Subkey: "Software\MermaidDiagramApp\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: """{app}\{#MyAppExeName}"",0"; Tasks: associatemd
Root: HKA; Subkey: "Software\MermaidDiagramApp\Capabilities\FileAssociations"; ValueType: string; ValueName: ".md"; ValueData: "{#MyProgId}"; Tasks: associatemd
Root: HKA; Subkey: "Software\MermaidDiagramApp"; Flags: uninsdeletekeyifempty; Tasks: associatemd
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "MermaidDiagramApp"; ValueData: "Software\MermaidDiagramApp\Capabilities"; Flags: uninsdeletevalue; Tasks: associatemd

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Remove the portable Data folder (logs/settings/recent files) on uninstall.
Type: filesandordirs; Name: "{app}\Data"

[Code]
// Remove the .md default only if it still points at our ProgId, so another app that took over
// the association after installation is not broken by uninstalling this one.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if RegQueryStringValue(HKA, 'Software\Classes\.md', '', Value) and (Value = '{#MyProgId}') then
      RegDeleteValue(HKA, 'Software\Classes\.md', '');
  end;
end;
