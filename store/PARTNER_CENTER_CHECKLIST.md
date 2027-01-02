# Partner Center submission checklist: Mermaid Diagram 2.1.0

Step-by-step for submitting the Microsoft Store (MSIX) edition. The build details behind each step are in
[docs/MICROSOFT-STORE-SUBMISSION.md](../docs/MICROSOFT-STORE-SUBMISSION.md); the listing text is in
[STORE_LISTING.md](STORE_LISTING.md) and the privacy policy in [PRIVACY_POLICY.md](PRIVACY_POLICY.md).

## 1. Account and name reservation

- [ ] Sign in to Partner Center with the developer account (individual or company).
- [ ] **Apps and games → New product → MSIX or PWA app**, reserve the name **Mermaid Diagram**.
- [ ] Note the product's **Product identity** page values (next step).

## 2. Product identity → build parameters

From **Product management → Product identity**, copy these values into the `build-msix.ps1` parameters (they are
patched into `Package.appxmanifest` only for the duration of the Store build; the committed dev identity stays):

| Partner Center field | `build-msix.ps1` parameter |
|---|---|
| Package/Identity/Name | `-IdentityName` |
| Package/Identity/Publisher | `-Publisher` |
| Package/Properties/PublisherDisplayName | `-PublisherDisplayName` |

## 3. Build & verify commands

Run from the repository root in PowerShell 7 on Windows:

```powershell
# Store images must exist at their exact sizes
node scripts\generate-store-assets.mjs --check

# Unsigned Store upload package (.msixupload) for x64 + ARM64
.\scripts\build-msix.ps1 -IdentityName <Package/Identity/Name> -Publisher "CN=<Publisher GUID>" -PublisherDisplayName "<Publisher display name>"

# Local sideload test with your own test certificate, plus the Windows App Certification Kit (admin)
.\scripts\build-msix.ps1 -Sideload -CertificatePath .\test-cert.pfx -RunWack

# Install and inspect the sideloaded package
Add-AppxPackage .\artifacts\msix\<package>.msix
Get-AppxPackage *MermaidDiagram*

# Consistency tests for the Store kit, packaging scripts and versions
dotnet test MermaidDiagramApp.Tests --filter "FullyQualifiedName~StoreAssetsTests|FullyQualifiedName~BuildScriptsTests|FullyQualifiedName~StoreKitTests|FullyQualifiedName~VersionConsistencyTests"
```

- [ ] WACK report: all tests pass (see the WACK checklist in the submission doc).
- [ ] Launch the sideloaded app, open `store\screenshots\scenes`, check git history, linting and export work.

## 4. Capability declarations

The package declares exactly these capabilities (from `MermaidDiagramApp/Package.appxmanifest`). **v2.1 adds no
capability.**

| Capability | Why |
|---|---|
| `internetClient` | AI providers, Publish & Sync / wiki round-trip targets and the plugin marketplace, all only when the user configures or opens them |
| `privateNetworkClientServer` | Optional LAN co-editing between people on the same network |
| `runFullTrust` (restricted) | Desktop app built with the Windows App SDK (see the justification below) |

**Restricted capability justification for `runFullTrust`** (paste verbatim):

> Desktop app built with the Windows App SDK (WinUI 3). Needs full trust to host WebView2, open and save user-chosen documents anywhere on disk, run the user's git executable for diagram history, and host optional LAN co-editing.

## 5. Age rating (IARC)

Recommended answers (the submitter confirms each one in the questionnaire):

| Question | Answer |
|---|---|
| Violence, fear, sexuality, language, controlled substances, gambling, crude humour | No |
| Does the app allow users to interact or exchange content? | **Yes**: optional LAN co-editing and publishing to the user's own Confluence, Notion, Jira or GitHub. Content goes only to the user's own services or LAN peers the user invites; there is no public sharing |
| Does the app share the user's location? | No |
| Digital purchases | No |
| Unrestricted internet / web browsing | No (the preview blocks navigation; links open in the default browser after confirmation) |
| Collects personal information | No (no accounts, no telemetry) |

Expected result: **IARC 3+ / ESRB Everyone / PEGI 3** with the interactive element "Users Interact".

## 6. Properties

- [ ] Category: **Developer tools**, subcategory none.
- [ ] Privacy policy URL: `https://github.com/leonwooster/MermaidDiagram/blob/main/docs/PRIVACY.md`.
- [ ] Support contact: `https://github.com/leonwooster/MermaidDiagram/issues`.
- [ ] Accessibility: claim "accessible" only after the Narrator pass (Windows manual check M11/M9) is done.
- [ ] Product declarations: no NT services, no drivers; the app doesn't depend on non-Microsoft drivers.

## 7. Pricing and availability

- [ ] Free, no in-app purchases, all markets, public visibility, no free trial needed.

## 8. Store listing fields

| Partner Center field | Source |
|---|---|
| Product name | `STORE_LISTING.md` → Product name |
| Description | `STORE_LISTING.md` → Description |
| What's new in this version | `STORE_LISTING.md` → What's new in 2.1.0 |
| Product features | `STORE_LISTING.md` → Product features |
| Short description | `STORE_LISTING.md` → Short description |
| Search terms | `STORE_LISTING.md` → Search keywords |
| Screenshots (desktop, 1920×1080 PNG, up to 10) | `store/screenshots/NN-*.png`, captions from `STORE_LISTING.md` → Screenshot captions |
| Store logos (300×300, 1:1 box art 1080×1080 and 2160×2160) | `docs/store/StoreLogo-300.png`, `docs/store/BoxArt-1080.png`, `docs/store/BoxArt-2160.png` |
| Copyright and trademark info | `STORE_LISTING.md` → Copyright and trademark |
| System requirements | `STORE_LISTING.md` → System requirements |

## 9. Certification notes

Paste into **Submission options → Notes for certification**:

```
Mermaid Diagram is an offline desktop editor for Mermaid diagrams and Markdown. No account or sign-in is needed.
Sample files: open any .md or .mmd file, or File > Open Folder on a folder of Markdown files.
Offline by default: the app makes no network connections unless the user configures an AI provider, a publish/wiki
target (Confluence, Notion, Jira, GitHub) or opens the plugin marketplace. These need the user's own tokens; none
are included, so those features show a setup prompt during testing.
Git is optional: diagram history uses the user's installed git (read-only commands); without git, local versions
are shown instead.
Native (executable) plugins are disabled in the Store edition. The app does not update itself (Store updates only).
The CI/CD command-line tool (mermaid-diagram-cli) is distributed separately and is not included in this package.
```

## 10. Packages upload

- [ ] Upload the `.msixupload` from `artifacts\msix` (x64 + ARM64). Let Partner Center validate it.
- [ ] **Identity mismatch** errors ("The package identity name / publisher doesn't match"): rebuild with the exact
      `-IdentityName` / `-Publisher` values from step 2 (copy-paste, including `CN=`).
- [ ] **Version must be higher**: the package version is `<Version>.0` from `MermaidDiagramApp.csproj`; bump the app
      version for every resubmission.
- [ ] Device family: Windows.Desktop, minimum 10.0.17763.0.

## 11. After submission

- [ ] Optional: package flighting for a test group before public release.
- [ ] Monitor the certification report; respond to WACK or policy items in the submission's notes and resubmit.
- [ ] After release, install from the Store on a clean machine and repeat the smoke check from step 3.
