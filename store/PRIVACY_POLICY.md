# Privacy policy: Mermaid Diagram

_Last updated: 2027-01-02 (version 2.1.0). Applies to the Standalone edition (GitHub, installer or portable), the
Microsoft Store edition and the `mermaid-diagram-cli` command-line tool._

This is the Microsoft Store submission copy. The canonical policy is
[docs/PRIVACY.md](https://github.com/leonwooster/MermaidDiagram/blob/main/docs/PRIVACY.md); both state the same facts.

## Summary

Mermaid Diagram is a desktop editor for Mermaid diagrams and Markdown. It has **no telemetry, analytics, advertising
or tracking**, no user accounts, and no server operated by the developer. Your documents stay on your computer
unless you choose to send them somewhere with one of the features below.

## Data stored locally

- Your documents, wherever you save them.
- App settings, open tabs, recent files, window layout, themes, snippets and logs:
  - Standalone edition: the `Data` folder next to the app (or `%LocalAppData%\MermaidDiagramApp` when that folder
    is read-only).
  - Microsoft Store edition: the app's private folder `%LocalAppData%\Packages\<package>\LocalState`, removed when
    you uninstall the app.
- **Local versions** (new in 2.1): earlier versions of your diagrams, saved automatically when you save and before
  automatic fixes, restores and wiki pulls, in the `diagram-versions` folder of the data folder above
  (Microsoft Store edition: `LocalState\diagram-versions`, removed on uninstall). They are never uploaded. Turn them
  off in settings or use **Clear local versions…** in the History bar.
- Plugins you install and their data (`plugins`, `plugin-data`, `plugins-state.json`).
- Secrets you enter (see **Secrets** below), encrypted with Windows DPAPI.
- Log files record app events and errors. Secrets, tokens and document text are redacted before anything is logged.

Nothing in these folders is uploaded by the app.

## Network connections

The app only connects to a service when you use a feature that needs it:

| Feature | Connects to | What is sent |
|---|---|---|
| App update check (Standalone edition only; not in the Store edition) | `api.github.com` | A request for the latest release information. No personal data |
| Mermaid.js update check (Standalone edition only) | `registry.npmjs.org`, `cdn.jsdelivr.net` | A request for the latest Mermaid version and, if you accept, its download. No personal data |
| AI Copilot (only after you configure a provider) | The provider you choose: OpenAI, Anthropic, Google Gemini, or an Ollama or LM Studio server you run (local or on your network) | Your prompt and the diagram or text you ask about, with your API key (LM Studio and Ollama get no key). The **Offline (built-in rules)** provider sends nothing anywhere |
| Plugin Marketplace (only when you open or refresh the Marketplace tab, or install/update a plugin) | `raw.githubusercontent.com`, `github.com` and GitHub's release download hosts | A request for the plugin catalog (cached for 24 h) and, when you choose Install or Update in the Standalone edition, the plugin's `.zip`. No personal data. Never at startup |
| Publish & Sync (only after you configure a target) | Confluence, GitHub, Notion or Jira Cloud, as configured | The diagram you publish (source and rendered image) with your token |
| Wiki round-trip (new in 2.1; only after you configure a Confluence, Notion or Jira target) | The Confluence, Notion or Jira site you configured (https only, no redirects) | Push: the diagram source, a one-line round-trip header and the rendered image. Pull: a request for the page, block or issue content to compare with your local diagram. Pull never changes anything remotely |
| LAN Co-Edit (only while you host or join) | Other computers on your network (or only this computer) | The shared document and cursor positions, to the peers in the session |
| Open in draw.io (web) | Your browser opens `app.diagrams.net` | The diagram, inside the URL fragment (`#R…`), which browsers don't send to the server; draw.io's own privacy policy applies in the browser |
| Links you click (help, release notes, "Get draw.io") | Your default browser | A normal web page request |

These features **never** connect to the network:

| Feature (2.1) | What happens locally |
|---|---|
| Git history and visual diff | The app runs your own `git` executable with read-only commands (log, show, rev-parse, for-each-ref, merge-base). It never fetches, pulls or pushes |
| Architecture linter and workspace link checks | Reads your files and `.mermaidlint.json`; writes a config only when you choose **Create .mermaidlint.json** |
| PowerPoint, PR review and workspace export | Writes files only where you choose |
| Command-line tool (`mermaid-diagram-cli`) | The CLI never connects to the network. For SVG/PNG export it can start a local headless Chrome or Edge with networking blocked (DNS mapped to nothing, strict page security policy, temporary profile deleted afterwards) |

Each provider's or service's own privacy policy applies to data you send to it.

## Secrets

Mermaid Diagram is "bring your own key" (BYOK): you supply provider keys and tokens yourself (AI provider keys,
Confluence/Notion/GitHub/Jira tokens, native plugin secrets). They are encrypted with Windows DPAPI for your Windows
account (`ai-secrets.dat`, `publish-secrets.dat`, `plugin-secrets.dat`), are never written to settings files or logs,
and are only sent to the service they belong to. Jira tokens use the same `publish-secrets.dat` store.

## No telemetry

There is no telemetry, no analytics, no crash upload and no advertising identifier in either edition or in the CLI.
Crash details are written to the local log file only.

## Plugins

- **Web plugins** run in a sandboxed frame with **no network access** and only the permissions you grant.
- **Native plugins** (Standalone edition only; disabled in the Microsoft Store edition) run as separate programs with
  the permissions you grant; network access goes through the app, which blocks local-network and loopback addresses.
- The bundled draw.io, PlantUML Interop and Cloud Architecture Icons plugins work offline.

## Children

The app doesn't collect personal information from anyone, including children.

## Your choices

- Don't configure AI, publish/wiki targets or co-editing, and the app makes no connections except the Standalone
  edition's update checks.
- Turn off local versions, or clear them from the History bar.
- Delete the data folder listed above (or uninstall the Store edition) to remove all app data.

## Changes

We update this policy when a feature changes what is stored or sent. The "Last updated" line and the version show
when; the release notes list the change.

## Contact

Questions or concerns: open an issue at <https://github.com/leonwooster/MermaidDiagram/issues>.
