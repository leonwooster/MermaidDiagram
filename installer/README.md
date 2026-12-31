# Mermaid Diagram App — Portable Build & Installer

This folder contains everything needed to publish the app as a **standalone portable exe**
and to install it (shortcuts + Apps & features entry) — with two installer options.

## What "portable" means here

The app is published **self-contained and unpackaged**:

- No .NET runtime or Windows App SDK install is required on the target machine.
- It runs as a plain `MermaidDiagramApp.exe`.
- All per-user state (logs, settings, recent files, AI config, window state, downloaded
  Mermaid.js) is stored in a `Data\` folder **next to the exe**. If the install directory
  is read-only (e.g. `Program Files`), it automatically falls back to
  `%LocalAppData%\MermaidDiagramApp`.

> The code detects packaged vs unpackaged at runtime (`AppEnvironment`), so the same
> codebase still works as an MSIX package.

## 1. Build the portable exe

From this `installer` folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\build-portable.ps1
```

This publishes to `D:\Tools\MermaidDiagram` by default (override with `-OutputDir`).
It also copies the install/uninstall scripts into the output folder. If the .NET 8 SDK is
not on `PATH`, point the script at it with `-DotnetPath`, e.g.
`-DotnetPath "$env:LOCALAPPDATA\dotnet-sdk8\dotnet.exe"`.

The equivalent raw command:

```powershell
dotnet publish MermaidDiagramApp\MermaidDiagramApp.csproj -c Release -r win-x64 `
  --self-contained true -p:Platform=x64 -p:WindowsPackageType=None `
  -p:WindowsAppSDKSelfContained=true -p:PublishTrimmed=false `
  -p:PublishReadyToRun=false -p:GenerateAppInstallerFile=false `
  -o "D:\Tools\MermaidDiagram"
```

## 2a. Install — PowerShell (no extra tools, works now)

From the published folder (e.g. `D:\Tools\MermaidDiagram`):

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-MermaidDiagram.ps1
```

Creates:
- A **Desktop** shortcut.
- A **Start Menu** shortcut (under "Mermaid Diagram App").
- An **Apps & features** uninstall entry (per-user, no admin needed).

To uninstall:

```powershell
powershell -ExecutionPolicy Bypass -File .\Uninstall-MermaidDiagram.ps1
# add -RemoveData to also delete the portable Data folder
```

## 2b. Install — Inno Setup (a real Setup.exe installer)

If you want a distributable single-file installer:

1. Install [Inno Setup 6](https://jrsoftware.org/isdl.php).
2. Make sure the portable build exists at the path in `MermaidDiagramApp.iss`
   (`SourceDir`, default `D:\Tools\MermaidDiagram`), or pass another publish folder with
   `/DSourceDir="C:\path\to\publish"`. Compilation stops with an error if
   `MermaidDiagramApp.exe` is not in that folder.
3. Compile:

   ```powershell
   & "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" .\MermaidDiagramApp.iss
   ```

   (or open `MermaidDiagramApp.iss` in the Inno Setup Compiler and press **F9**)

Output: `installer\Output\MermaidDiagramApp-Setup-<version>.exe` (version from `MyAppVersion`). The installer bundles the whole
portable build, lets the user pick the install folder, offers a desktop-icon checkbox,
creates Start Menu + (optional) Desktop shortcuts, and provides a proper uninstaller that
also removes the `Data` folder.

## Files

| File | Purpose |
|---|---|
| `build-portable.ps1` | Publishes the self-contained portable exe. |
| `Install-MermaidDiagram.ps1` | Creates Desktop + Start Menu shortcuts and an uninstall entry. |
| `Uninstall-MermaidDiagram.ps1` | Removes shortcuts and the uninstall entry (optionally the Data folder). |
| `MermaidDiagramApp.iss` | Inno Setup script to build a real `Setup.exe`. |
| `register-md-association.ps1` / `unregister-md-association.ps1` | Copied from `scripts\` into the portable folder: associate / un-associate `.md` files with the app (per-user). |
