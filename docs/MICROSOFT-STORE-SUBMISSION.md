# Microsoft Store submission (MSIX)

How Mermaid Diagram is built, tested and submitted to the Microsoft Store from version 1.9.0 on. This replaces
`docs/WINDOWS_STORE_PUBLISHING.md`. The Store package is built from the single-project MSIX of
`MermaidDiagramApp/MermaidDiagramApp.csproj` with `scripts\build-msix.ps1`. The legacy `MermaidDiagramPackager\`
`.wapproj` (different identity, version 1.0.0.0) is not used for Store builds.

## Editions

| | Standalone edition | Microsoft Store edition |
|---|---|---|
| Distribution | Inno Setup installer / portable zip from GitHub releases | Microsoft Store (MSIX, also sideloaded MSIX builds) |
| App updates | Help > Check for App Updates… (GitHub releases, 24 h startup check) | The Store updates the app. Help shows **Updates from the Microsoft Store…** instead |
| Mermaid.js runtime updates | Optional download into `Data\Mermaid` | Off: new Mermaid versions ship with Store updates (Store policy 10.2.2) |
| Web (Tier 1) plugins | Yes | Yes (sandboxed web content) |
| Native (Tier 2, sidecar) plugins | Yes | No: listed as "Blocked (Store edition)", installs refused (Store policy 10.2.3) |
| Plugin Marketplace (v2.0) | Browse, install and update (download + SHA-256 check + permission review) | Browse only: **Install** becomes **Get plugin…**, which opens the plugin's https home page; the user installs the `.zip` with Install ▸ From ZIP. No plugin code is downloaded by the app (Store policy 10.2.2, `DistributionPolicy.AllowsMarketplaceInstall`) |
| About dialog | "Standalone edition" | "Microsoft Store edition" |

Every packaged install gets the Store policy (`DistributionPolicy`), whether it came from the Store or was sideloaded.

**Where data lives**

| Data | Standalone | Microsoft Store |
|---|---|---|
| `settings.json`, `session.json`, recent files, window state, themes, snippets, AI/publish config | `<exe folder>\Data\` (or `%LocalAppData%\MermaidDiagramApp\` when the install folder is read-only) | `%LocalAppData%\Packages\<PFN>\LocalState\` |
| Secrets (`ai-secrets.dat`, `publish-secrets.dat`, `plugin-secrets.dat`, DPAPI) | `Data\` | `LocalState\` |
| Logs | `Data\Logs\` | `LocalState\Logs\` |
| Plugins (`plugins\`, `plugin-data\`, `plugins-state.json`) | `Data\` | `LocalState\` |
| Bundled plugins (read-only: `drawio-interop`, `plantuml-interop`, `cloud-icons`) | `<exe folder>\bundled-plugins\` | `<install folder>\bundled-plugins\` (WindowsApps, read-only) |
| Marketplace cache (`marketplace-cache.json`) | `Data\` | `LocalState\` |
| WebView2 user data | `<exe>.WebView2` next to the exe (unchanged), or `Data\WebView2` in the read-only fallback | `LocalState\EBWebView\` |
| Temporary files (export, draw.io bridge) | `%TEMP%\MermaidDiagramApp\` | `%LocalAppData%\Packages\<PFN>\TempState\` |
| Downloaded Mermaid.js | `Data\Mermaid\` | never written or read |

Uninstalling the MSIX removes `LocalState` and `TempState`. Nothing is written under `WindowsApps`.

## One-time setup

1. Create (or sign in to) a **Microsoft Partner Center** developer account: <https://partner.microsoft.com/dashboard>.
2. **Apps and games > New product > MSIX or PWA app**, reserve the name **Mermaid Diagram**.
3. Open **Product management > Product identity** and copy the three values used by the build script:
   - `Package/Identity/Name` → `-IdentityName` (e.g. `12345Contoso.MermaidDiagram`)
   - `Package/Identity/Publisher` → `-Publisher` (e.g. `CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX`)
   - `Package/Properties/PublisherDisplayName` → `-PublisherDisplayName`
   These are **not** committed: `Package.appxmanifest` keeps the dev identity (`7b97c586-…`, `CN=leonw`) so F5 and
   sideload builds keep working. The script patches the three values for the duration of a Store build and restores
   the committed file afterwards (also on failure or Ctrl+C).
4. Install **Visual Studio 2022** (or Build Tools) with ".NET desktop development" and "Windows application
   development", the **.NET 8 SDK** and, for WACK, the **Windows SDK** feature "App Certification Kit".
   `makeappx.exe`/`signtool.exe` come from the `Microsoft.Windows.SDK.BuildTools` NuGet package the app already
   references (restored on the first build) or from an installed Windows SDK.
5. For sideload tests only, create a dev signing certificate whose subject matches the manifest publisher
   (`CN=leonw` for dev builds):
   ```powershell
   $cert = New-SelfSignedCertificate -Type Custom -Subject "CN=leonw" -KeyUsage DigitalSignature `
       -FriendlyName "Mermaid Diagram dev" -CertStoreLocation "Cert:\CurrentUser\My" `
       -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
   Export-PfxCertificate -Cert $cert -FilePath .\dev-cert.pfx -Password (Read-Host -AsSecureString "PFX password")
   # Trust it on the test machine (admin): Import-PfxCertificate -FilePath .\dev-cert.pfx -CertStoreLocation Cert:\LocalMachine\TrustedPeople -Password ...
   ```
   Never commit the `.pfx`. Never sign the Store upload: the Store signs it.

## Build

Run from the repo root in PowerShell 7 (or Windows PowerShell 5.1):

```powershell
# Dev build (committed sideload identity), x64 + ARM64
.\scripts\build-msix.ps1

# Store build with the Partner Center identity
.\scripts\build-msix.ps1 -IdentityName 12345Contoso.MermaidDiagram `
    -Publisher "CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX" -PublisherDisplayName "Contoso"

# Sideload test build (x64 only), signed copy for Add-AppxPackage
.\scripts\build-msix.ps1 -Platforms x64 -Sideload -CertificatePath .\dev-cert.pfx `
    -CertificatePassword (Read-Host -AsSecureString "PFX password")

# Same, plus the Windows App Certification Kit (run from an elevated PowerShell)
.\scripts\build-msix.ps1 -Platforms x64 -Sideload -CertificatePath .\dev-cert.pfx -RunWack
```

What the script does: preflight (MSBuild via `vswhere`, `makeappx.exe`, version consistency between the csproj,
`Package.appxmanifest` and `installer\MermaidDiagramApp.iss`, Store asset sizes via
`node scripts\generate-store-assets.mjs --check` or a PowerShell PNG check, no uncommitted manifest edits), then one
`msbuild` per platform with `UapAppxPackageBuildMode=StoreUpload`, `AppxPackageSigningEnabled=false`,
`WindowsAppSDKSelfContained=false` (the Store installs the Windows App Runtime framework; `-SelfContained` is the
fallback), `PublishTrimmed=false` and `GenerateAppInstallerFile=false`, then `makeappx bundle`.

Outputs in `artifacts\msix\`:

| File | Use |
|---|---|
| `MermaidDiagramApp_<ver>_x64_arm64.msixupload` | **Upload this to Partner Center** (bundle + symbols, unsigned) |
| `MermaidDiagramApp_<ver>_x64_arm64.msixbundle` | The unsigned bundle inside the upload |
| `MermaidDiagramApp_<ver>_<plats>.sideload.msixbundle` | `-Sideload` only: signed copy for local tests. Never upload it |
| `x64\`, `ARM64\` | Per-platform msbuild output (`.msix`, `.appxsym`) |
| `wack-report.xml` | `-RunWack` only |

The summary prints sizes, the SHA-256 of the upload file and the identity that was used.

**Store images** are generated, not hand-edited: `node scripts\generate-store-assets.mjs` (Node 22+, Chrome or
Edge, no npm packages) renders every PNG of the asset matrix from `MermaidDiagramApp\Assets\Branding\*.svg` at exact
pixel sizes, writes `MermaidDiagramApp\app.ico` (16–256 px) and the listing images in `docs\store\`. The PNGs are
committed, so builds don't need Node. Edit the SVG masters, re-run the script, commit the result.

## Local test before upload

1. Build with `-Sideload`, trust the dev certificate, then `Add-AppxPackage -Path artifacts\msix\<…>.sideload.msixbundle`.
2. Launch from Start. Check the tile, taskbar and Start icons at 100 %, 150 % and 200 % scaling, in light and dark
   mode, and the splash screen.
3. From Explorer, open a `.mmd`, a `.md` and a `.drawio` file with **Open with > Mermaid Diagram**. The `.drawio` file
   opens as an imported untitled tab; the source file is never changed.
4. In a terminal, `mermaid-diagram.exe --export <file or folder> …` and `--diff-pr` work through the execution alias (M10).
5. Check that settings, session, logs, `EBWebView` and plugins land in `%LocalAppData%\Packages\<PFN>\LocalState`
   and nothing is written next to the install folder.
6. Help shows **Updates from the Microsoft Store…** (not Check for App Updates…), no update InfoBars appear, About
   says "Microsoft Store edition", and installing a native (sidecar) plugin zip is refused.
7. Uninstall (Start > right-click > Uninstall) and confirm `LocalState` is gone. Reinstall the standalone edition
   and confirm its `Data\` folder is unaffected.
8. Go through the manual checks M1–M12 of the v1.9 design spec (§10.4): package identity, sandboxed plugin frame,
   draw.io bridge from `TempState`, DPAPI secrets, Narrator and keyboard pass, High Contrast.

## WACK checklist

Run `.\scripts\build-msix.ps1 -Sideload -CertificatePath … -RunWack` from an **elevated** PowerShell (or the Windows
App Cert Kit UI on the sideload bundle). The script fails when `OVERALL_RESULT` is `FAIL`. These tests must pass:

- **Package compliance**: manifest schema, identity, version (`x.y.z.0`).
- **App manifest resources**: every image referenced by the manifest exists at its declared size, with scale/targetsize
  variants and no default or placeholder images (the v1.8 Wide tile was the template placeholder; `StoreAssetsTests` pin it).
- **Branding**: no default Visual Studio images.
- **Debug configuration**: Release builds only (`-Configuration Release`, the default).
- **File encoding**: UTF-8 resources (HTML/JS/CSS in `Assets\` and `bundled-plugins\`).
- **Supported API test**: informational for desktop (full-trust) apps.
- **App launch / suspend performance**.
- **Crashes and hangs**.
- **High-DPI**: `PerMonitorV2` is declared in `app.manifest`.
- **Blocked executables**: the app never launches `cmd.exe` or `powershell.exe`. It starts the user's own `git`
  executable only when Git features are used, and (standalone only) native plugin sidecars. The Store edition never
  launches plugin executables.
- **Platform version launch**.

## Partner Center submission checklist

1. **Pricing and availability**: markets, price (free), visibility.
2. **Properties**: category **Developer tools**, no subcategory. Tick "This app has been tested to meet accessibility
   guidelines" only after the Narrator/keyboard pass (M11). Product declarations: the app doesn't depend on
   non-Microsoft drivers or NT services.
3. **Age ratings**: complete the IARC questionnaire. The app has no user-generated content sharing except optional
   LAN co-editing between people on the same network, no chat, no purchases, no location.
4. **Restricted capability justification for `runFullTrust`** (paste verbatim):

   > Desktop app built with the Windows App SDK (WinUI 3). Needs full trust to host WebView2, open and save user-chosen documents anywhere on disk, run the user's git executable for diagram history, and host optional LAN co-editing.

5. **Privacy policy URL** (required: the app can connect to AI providers, publish targets and LAN peers when the user
   configures them): publish [`docs/PRIVACY.md`](PRIVACY.md) on GitHub and use its URL,
   `https://github.com/leonwooster/MermaidDiagram/blob/main/docs/PRIVACY.md`. The app has no telemetry.
6. **Store listing** (English):
   - Description: "Edit Mermaid diagrams and Markdown with a live preview. Export SVG, PNG, PDF, Word, PowerPoint and
     slide decks, convert to and from draw.io, extend the editor with sandboxed plugins, and publish to Confluence,
     GitHub and Notion."
   - What's new in 2.1.0: visual git diff and diagram history (side-by-side / overlay, local versions, PR review export), Insights Dock, architecture linter with health score, multi-file workspace links and export, walkthroughs to PowerPoint, Confluence / Notion / Jira round-trip.
   - What's new in 1.9.0: plugins and the Plugin Manager, Command Palette, two-way draw.io conversion, Microsoft Store edition.
   - At least 4 screenshots at 1920×1080, light and dark (editor + preview, Plugin Manager, draw.io export, Markdown document).
   - Store logos: `docs/store/StoreLogo-300.png` (300×300), box art `docs/store/BoxArt-1080.png` / `BoxArt-2160.png`.
   - Search terms: `mermaid`, `diagram`, `markdown`, `drawio`, `flowchart`, `uml`.
7. **Notes for certification** (paste):

   > Sample files: open any .mmd or .md file, or use File > New > Flowchart. Web plugins run in a sandboxed WebView iframe without network access; native plugins are disabled in this edition; the app does not update itself. Optional features (AI Copilot, Publish & Sync, LAN Co-Edit) only connect after the user configures them.

8. **Packages**: upload `MermaidDiagramApp_<ver>_x64_arm64.msixupload`. Partner Center validates the identity against
   the reserved name; a mismatch means the build ran without `-IdentityName/-Publisher`.

   The complete v2.1 submission kit (listing text, product features, privacy policy in Markdown and HTML, Partner Center
   checklist with the IARC answers, screenshot plan and capture scripts) lives in [`store/`](../store/).

## Updating

1. Bump the version at every sync point: `MermaidDiagramApp.csproj` (`Version`, `AssemblyVersion`, `FileVersion`),
   `Package.appxmanifest` (`Identity Version="x.y.z.0"`), `installer\MermaidDiagramApp.iss` (`MyAppVersion`),
   `AppUpdateService.FallbackCurrentVersion`, `AppVersionInfo.FallbackVersion`, `MermaidDiagramCli\MermaidDiagramCli.csproj`, the readme "What's new" and the user guide section.
   `VersionConsistencyTests` and the script's preflight refuse mismatches.
2. Build with the Partner Center identity, run WACK on a sideload copy, then create a **new submission** in Partner
   Center and upload the new `.msixupload`.
3. Never reuse a version number: the Store rejects a package whose version isn't higher than the published one.

## Troubleshooting

- **PRI duplicate resources** ("Conflicting values for resource 'Files/Assets/StoreLogo.png'"): an unqualified image
  sits next to its `scale-*` variants. Re-run `node scripts\generate-store-assets.mjs` (it removes obsolete files) and
  check `Assets\` contains only generated variants.
- **Manifest identity mismatch** on upload: build with `-IdentityName`, `-Publisher` and `-PublisherDisplayName`
  exactly as shown in Partner Center > Product identity. If a build was interrupted hard (power loss), restore the
  committed manifest from `artifacts\msix\obj\Package.appxmanifest.bak` or `git checkout`.
- **"Package.appxmanifest has uncommitted changes"**: commit or revert manifest edits first; the script refuses to
  patch a modified manifest.
- **Missing Windows App Runtime dependency** on a sideload test machine: install the Windows App Runtime 1.7
  redistributable, or build with `-SelfContained`. Store installs pull the framework automatically.
- **WebView2 runtime missing** on old Windows 10: the Store doesn't install Evergreen WebView2. Windows 10 21H2+ and
  Windows 11 ship it; otherwise the app shows its existing "Error initializing diagram preview" message and the user
  installs the Evergreen runtime from Microsoft.
- **`makeappx.exe not found`**: run `dotnet restore MermaidDiagramApp\MermaidDiagramApp.csproj` (restores
  `Microsoft.Windows.SDK.BuildTools` into `%USERPROFILE%\.nuget\packages`) or install the Windows SDK.
- **WACK did not write a report**: run the script from an elevated PowerShell.
