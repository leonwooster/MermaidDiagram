# MermaidDiagram Plugin SDK (version 1)

MermaidDiagram 1.9.0 and later can be extended with **plugins**: importers, exporters, linters, commands, preview
overlays, diagram themes and icon packs. This document is the reference for plugin authors. The bundled
[draw.io Interop plugin](../MermaidDiagramApp/bundled-plugins/drawio-interop/) is the worked example
([§13](#13-worked-example-the-drawio-interop-plugin)).

- [1. Two tiers](#1-two-tiers)
- [2. Quick start](#2-quick-start)
- [3. The plugin folder](#3-the-plugin-folder)
- [4. plugin.json reference](#4-pluginjson-reference)
- [5. Permissions](#5-permissions)
- [6. Lifecycle, consent and states](#6-lifecycle-consent-and-states)
- [7. JavaScript API (Tier 1)](#7-javascript-api-tier-1)
- [8. The sandbox and its limits](#8-the-sandbox-and-its-limits)
- [9. Overlays](#9-overlays)
- [10. Native sidecar plugins (Tier 2)](#10-native-sidecar-plugins-tier-2)
- [11. Packaging and installing](#11-packaging-and-installing)
- [12. Debugging](#12-debugging)
- [13. Worked example: the draw.io Interop plugin](#13-worked-example-the-drawio-interop-plugin)
- [14. Validation messages](#14-validation-messages)

---

## 1. Two tiers

| | Tier 1 — **web** plugin | Tier 2 — **sidecar** plugin |
|---|---|---|
| Written in | JavaScript (ES2020, no modules) | any language, compiled to a Windows `.exe` |
| Runs | in a sandboxed worker inside the preview (WebView2) | as a separate process speaking JSON-RPC 2.0 over stdio |
| Can reach | nothing but the `mermaidApp` host API | the host API **and**, being native code, anything your Windows account can |
| Editions | Microsoft Store and standalone | **standalone only** (the Store edition lists them as "Blocked (Store edition)") |
| Use it for | conversions, linters, commands, overlays, themes, icon packs | integrations that need a native toolchain or a network service |

Prefer Tier 1. It is contained: a Tier 1 plugin can't read files, touch the network or see secrets, and every
capability it has is declared in its manifest and approved by the user.

## 2. Quick start

Create a folder `hello-plugin` with two files.

`plugin.json`:

```json
{
  "$schema": "https://mermaiddiagram.app/schemas/plugin-manifest-v1.json",
  "manifestVersion": 1,
  "id": "example.hello",
  "name": "Hello",
  "version": "0.1.0",
  "publisher": "Example",
  "tier": "web",
  "entry": "main.js",
  "minAppVersion": "1.9.0",
  "permissions": ["document.read", "ui.notify"],
  "contributes": {
    "commands": [ { "id": "count-lines", "title": "Count diagram lines", "category": "Hello", "when": "diagram" } ]
  }
}
```

`main.js`:

```js
mermaidApp.registerCommand('count-lines', async (ctx) => {
  const lines = ctx.activeDiagram ? ctx.activeDiagram.source.split('\n').length : 0;
  await mermaidApp.host.notify(`The diagram has ${lines} lines.`, 'info');
});
```

Then open **Tools ▸ Plugins…** (`Ctrl+Shift+X`) ▸ **Install ▸ From folder…**, review the permissions, choose
**Approve & Enable**, and run **Hello: Count diagram lines** from the Command Palette (`Ctrl+Shift+P`) or
**Tools ▸ Plugin Commands**.

The JSON schema (`MermaidDiagramApp/Assets/plugin-manifest.schema.json`, copied next to the app) gives editor
completion. It is never fetched by the app; the built-in validator is authoritative.

## 3. The plugin folder

```
my-plugin/
  plugin.json        required, ≤ 64 KB, UTF-8
  main.js            the entry (Tier 1: .js ≤ 2 MB; Tier 2: .exe)
  themes/…           optional declarative theme files
  icons/…            optional declarative icon pack folders
  README.md, LICENSE optional
```

- User plugins live in `<data folder>\plugins\<id>\` (the Plugin Manager's **Open plugin folder** shows it). The data
  folder is `Data\` next to the portable app, `%LocalAppData%\MermaidDiagramApp` for a read-only install, and the
  package's `LocalState` in the Microsoft Store edition.
- Bundled plugins live in `<install folder>\bundled-plugins\` and are **read-only**: they can be disabled, never
  uninstalled or edited.
- A plugin's own data (`storage`, temp files) lives in `<data folder>\plugin-data\<id>\`, never inside the plugin
  folder.
- Limits: 200 MB, 5,000 files, 16 levels. Folders starting with `.` and symbolic links/junctions are skipped.

## 4. plugin.json reference

| Field | Required | Rules |
|---|---|---|
| `manifestVersion` | yes | `1`. A higher number marks the plugin "Made for a newer MermaidDiagram". |
| `id` | yes | 3–64 characters, lowercase reverse-DNS: `^[a-z0-9]+(?:-[a-z0-9]+)*(?:\.[a-z0-9]+(?:-[a-z0-9]+)*)+$` (e.g. `acme.plantuml-import`). `com.mermaiddiagram.*` is reserved for bundled plugins; `mdd`, `app`, `host`, `builtin` can't be the first segment; no segment may be a Windows device name (`con`, `nul`, `com1`, …). |
| `name` | yes | 1–60 characters, no control or text-direction-override characters. |
| `version` | yes | Semantic version (`1.2.0`, `2.0.0-beta.1`), ≤ 32 characters. |
| `publisher` | yes | 1–60 characters. |
| `description` | no | ≤ 500 characters (newlines allowed). |
| `license` | no | ≤ 60 characters (SPDX id suggested). |
| `homepage` | no | `https://` URL, ≤ 300 characters. |
| `icon` | no | relative `.svg` or `.png` ≤ 64 KB (validated; v1.9 shows a monogram tile). |
| `tier` | yes | `"web"` or `"sidecar"`. |
| `entry` | when the plugin has code | Relative path inside the folder (`/` or `\`), ≤ 200 characters, no `..`, no drive/UNC/`:`. Web: `.js` ≤ 2 MB. Sidecar: `.exe` ≤ 200 MB. Required when `contributes` has importers, exporters, linters, commands or overlays, and for every sidecar. |
| `activation` | no | `"onUse"` (default: started on first use) or `"startup"` (web only; needed for render-time linters and overlays). |
| `minAppVersion` | yes | Semantic version; the app must be at least this version. |
| `maxAppVersion` | no | Semantic version, inclusive, ≥ `minAppVersion`. |
| `permissions` | yes | Array (may be empty) of unique names from [§5](#5-permissions) valid for the tier; ≤ 16. |
| `contributes` | yes | Object (may be `{}`), see below. |
| `sidecar` | sidecar only | `{ "args": [...], "protocolVersion": 1, "requestTimeoutMs": 15000, "secrets": [{ "name", "label" }] }`, see [§10](#10-native-sidecar-plugins-tier-2). |

Unknown properties produce a warning and are ignored, so a manifest written for a newer version still loads.

### Contributions

Every kind is an array of at most 20 items. Item ids match `^[a-z0-9][a-z0-9-]{0,39}$` and are unique within their
kind; labels and titles are 1–60 characters. **A plugin can only register the ids it declares here**, so the Plugin
Manager shows every capability before any plugin code runs.

| Kind | Fields | Needs |
|---|---|---|
| `importers` | `id`, `label`, `extensions` (1–8, lowercase, e.g. `".puml"`, `".drawio.svg"`), `sniff` (may be offered for `.xml`/`.svg` after sniffing the content), `binary` (deliver bytes as base64 instead of UTF-8 text) | `files.import`, `document.write` |
| `exporters` | `id`, `label`, `extension`, `diagramTypes` (see below), `binary` | `files.export`, `document.read` |
| `linters` | `id`, `label`, `diagramTypes`, `runOn`: `"check"` (Check Mermaid Syntax, F7; default) or `"render"` (also after every render, debounced; requires `"activation": "startup"`) | `document.read` |
| `commands` | `id`, `title`, `category` (≤ 30), `when`: `"always"`, `"diagram"` (the active document has a diagram) or `"bridgeActive"` | — (only what its host calls need) |
| `overlays` | `id`, `label`, `diagramTypes` | `document.read`, `ui.overlay` |
| `themes` | `id`, `label`, `file` (relative `.json` ≤ 64 KB, the same shape as one preset in `themes.json`: `mode`, `look`, `fontFamily`, `light{primary,secondary,tertiary,line,background}`, `dark{…}`) | — (declarative) |
| `iconPacks` | `id`, `label`, `folder` (a relative folder in the icon-pack format, ≤ 2,000 icons) | — (declarative) |

`diagramTypes` values: `flowchart sequence er class state gantt pie mindmap timeline gitgraph architecture block c4
quadrant sankey xychart journey requirement kanban packet radar treemap`, or `"*"` for all.

Themes and icon packs need no code. A plugin that only contributes them can omit `entry`. Plugin themes appear in the
Theme Studio as `plugin:<pluginId>:<themeId>`; icon packs get the id `plg-<8 hex>` and the display name
"<Pack> (<Plugin>)".

Commands appear as **"<Plugin name>: <title>"** in the Command Palette and under **Tools ▸ Plugin Commands**. Plugins
can't bind keyboard shortcuts in version 1.

## 5. Permissions

| Permission | Tier | What the user sees | Risk |
|---|---|---|---|
| `document.read` | both | Read the active document and its diagrams | medium |
| `document.write` | both | Change the active document (each change can be undone) | medium |
| `files.import` | both | Open files you choose for import | low |
| `files.export` | both | Save exports to files you choose | low |
| `clipboard.write` | both | Copy text to the clipboard when you run its commands | low |
| `ui.notify` | web | Show notifications | low |
| `ui.overlay` | web | Add badges to the preview | low |
| `ui.theme` | web | Add diagram themes (from code) | low |
| `ui.iconPack` | web | Add icon packs (from code) | low |
| `storage` | both | Store its own settings | low |
| `host.drawio` | web | Use the built-in draw.io converter and open draw.io | low |
| `fs.workspace.read` | sidecar | Read files in the open workspace folder | **high** |
| `fs.workspace.write` | sidecar | Write files in the open workspace folder (asks each time) | **high** |
| `network.mediated` | sidecar | Connect to the internet | **high** |
| `secrets` | sidecar | Use secrets you enter for this plugin | **high** |
| `host.plantuml` | web | Use the built-in PlantUML converter | low |

Permissions are enforced by the app (the preview pre-checks them for fast errors; the host re-checks every request).
Importers only ever receive the **bytes and name** of a file the user picked, never a path; exporter output is
written only to a path the user picked.

## 6. Lifecycle, consent and states

1. **Discovery** (at startup and on Reload): folders are read and validated; no plugin code runs.
2. **Consent**: a newly installed plugin is *Needs review* until the user approves its permissions. Approval is bound
   to the plugin's **content hash**: an update that only changes files keeps the approval; an update that **adds** a
   permission disables the plugin until the user reviews it again ("New: network.mediated"). Bundled plugins start
   enabled with their manifest permissions.
3. **Activation** is lazy: a web plugin starts on first use (`onUse`) or when the preview is ready (`startup`).
   Activation runs your top-level code, which must register every contribution synchronously. It must finish within
   **3 seconds**.
4. **Faults**: a timeout, crash or protocol violation stops the plugin (state *Faulted*, retried on next use). Three
   faults within 10 minutes → *Suspended* until the user presses **Reload** or restarts the app.
5. **Reload** (Plugin Manager ▸ Reload, Developer Mode auto-reload) unloads the plugin, re-reads its folder,
   re-validates, and activates it again if it was running.

| State | Meaning |
|---|---|
| Enabled | valid, approved, running or ready to start |
| Disabled | turned off by the user |
| Needs review | permissions not (or no longer) approved |
| Invalid | the manifest has errors ([§14](#14-validation-messages)) |
| Incompatible | outside `minAppVersion`/`maxAppVersion`, or a newer `manifestVersion` |
| Conflict | another plugin (or a bundled one) already uses the id |
| Blocked (Store edition) | sidecar plugin in the Microsoft Store edition |
| Faulted / Suspended | see above |

## 7. JavaScript API (Tier 1)

Your `entry` file runs in a dedicated worker with one global, `mermaidApp` (frozen). Register contributions at the
top level; the callbacks may be `async`.

```ts
interface MermaidAppApi {
  readonly apiVersion: 1;
  readonly plugin: { id: string; version: string; permissions: readonly string[] };   // granted permissions
  registerImporter(id: string, impl: { import(ctx: ImportContext): Promise<ImportResult> | ImportResult }): void;
  registerExporter(id: string, impl: { export(ctx: ExportContext): Promise<ExportResult> | ExportResult }): void;
  registerLinter(id: string, impl: { lint(ctx: LintContext): Promise<Diagnostic[]> | Diagnostic[] }): void;
  registerCommand(id: string, run: (ctx: CommandContext) => Promise<void> | void): void;
  registerOverlay(id: string, impl: { render(ctx: OverlayContext): Promise<Decoration[]> | Decoration[] }): void;
  registerTheme(theme: ThemeDefinition): Promise<void>;          // needs ui.theme
  registerIconPack(pack: IconPackDefinition): Promise<void>;     // needs ui.iconPack
  host: {
    invoke(service: 'drawio', method: string, params: object): Promise<any>;   // needs host.<service>
    notify(message: string, tone?: 'info' | 'success' | 'warning' | 'error'): Promise<void>;   // ui.notify, ≤ 300 chars, ≤ 5 per 10 s
    getActiveDocument(): Promise<ActiveDocument>;                              // document.read
    replaceDiagram(edit: { docId: string; diagramIndex: number; expectedSource: string; newSource: string }): Promise<EditResult>;  // document.write
    insertDiagram(req: { docId: string; source: string; at: 'caret' | 'end' }): Promise<EditResult>;                             // document.write
    openNewDocument(req: { source: string; suggestedName: string }): Promise<void>;                                              // document.write
    copyText(text: string): Promise<void>;           // clipboard.write, only while one of your commands runs
    storage: { get(key: string): Promise<any>; set(key: string, value: any): Promise<void>; delete(key: string): Promise<void> };  // storage
  };
  log: { info(msg: string): void; warn(msg: string): void; error(msg: string): void };
}

interface ImportContext  { fileName: string; extension: string; text?: string; bytesBase64?: string; }
interface ImportResult   { mermaid: string; suggestedName?: string; warnings?: string[]; }
interface DiagramInfo    { index: number; type: string; source: string; }
interface LayoutHint     { type: string; viewBox: [number, number, number, number];
                           nodes: { id: string; x: number; y: number; w: number; h: number }[];
                           clusters: { id: string; x: number; y: number; w: number; h: number; parent?: string }[];
                           edges: { from: string; to: string; ordinal: number; points: [number, number][] }[]; }
interface ExportContext  { diagram: DiagramInfo; svg: string; layout: LayoutHint | null; isDark: boolean; }
interface ExportResult   { content: string; encoding?: 'utf8' | 'base64'; warnings?: string[]; }
interface LintContext    { diagram: DiagramInfo; }
interface Diagnostic     { line: number; column?: number; severity: 'info' | 'warning' | 'error'; message: string; code?: string; }
interface CommandContext { invocationId: string; activeDiagram: DiagramInfo | null; docId: string | null; }
interface OverlayContext { diagram: DiagramInfo; layout: LayoutHint | null; }
interface Decoration     { target: { kind: 'node' | 'edge' | 'cluster'; id: string };
                           badge?: { text: string; tone: 'info' | 'warning' | 'error' | 'success' };
                           outline?: 'info' | 'warning' | 'error' | 'success'; tooltip?: string; }
interface ActiveDocument { docId: string; fileName: string; isMarkdown: boolean; text: string; diagrams: DiagramInfo[]; }
interface EditResult     { applied: boolean; message: string; }
```

Notes:

- **Importers** always open their result in a **new untitled tab** (never saved automatically). If the text doesn't
  start with a Mermaid diagram keyword the user gets a warning, but the tab still opens.
- **Exporters** get the preview's SVG of that diagram (decorations removed, ≤ 8 MB) and a **layout hint**: node,
  subgraph and edge geometry in SVG user units, taken from the rendered diagram (`null` when the diagram isn't
  rendered). Return `encoding: 'base64'` for binary formats.
- **Linter** lines are 1-based **within the diagram source**; the app maps them to document lines and merges them
  into Check Mermaid Syntax (F7) tagged with your plugin's name. At most 200 diagnostics per call are kept.
- **Document writes** are one undoable edit each. `replaceDiagram` is refused with `stale` ("The diagram changed. Try
  again.") unless `expectedSource` still equals the diagram; only the active document can be changed.
- `DiagramInfo.source` and `ActiveDocument.text` are only filled when the plugin has `document.read`.
- Host calls reject with an `Error` whose `code` is one of `permission-denied`, `invalid-params`, `too-large`,
  `stale`, `not-allowed`, `rate-limited`, `unknown-method`, `unknown-service`, `host-error`, `timeout`, `busy`,
  `cancelled`.
- `copyText` only works while one of your **commands** is running (the request carries that command's invocation and
  is valid for 10 seconds); from a timer or an importer it fails with `not-allowed`.
- `storage` keeps JSON values per plugin: keys ≤ 100 characters, values ≤ 16 KB, ≤ 256 KB in total.
- Registering after activation (for example from a `setTimeout`), registering an undeclared id, or registering an id
  twice stops the plugin.
- Uncaught errors are logged (first line only). If one happens while a call is running, that call fails with
  `plugin-error`; the plugin stays loaded.

## 8. The sandbox and its limits

Each web plugin gets its own sandboxed frame (`sandbox="allow-scripts"`, opaque origin, a per-frame nonce
Content-Security-Policy with `default-src 'none'; connect-src 'none'`) and its own worker. Your code arrives as text
and runs only in the worker, where it can reach nothing but a message channel to the app:

- no DOM, no `window`, `parent` or `top`, no `chrome.webview`;
- no network: `fetch`, `XMLHttpRequest`, `WebSocket`, `EventSource`, `importScripts` are blocked (by the policy, and
  replaced by stubs that throw "Plugins can't use the network or storage directly. Use the mermaidApp host API.");
- no storage: `indexedDB`, `caches`, cookies and `localStorage` are unavailable;
- no `eval` / `new Function`, no nested workers, no navigation, no pop-ups.

Watchdogs (the app enforces the same limits on its side):

| Limit | Value | When exceeded |
|---|---|---|
| Activation (top-level code) | 3 s | activation fails, the plugin is stopped |
| Command / linter / overlay call | 5 s | call fails with `timeout`, the plugin is stopped |
| Importer / exporter call | 15 s | same |
| Host request round trip | 10 s | the host call rejects with `timeout` |
| Concurrent calls per plugin | 4 running + 32 queued | further calls fail with `busy` |
| Message size | 1 MB (16 MB for importer input and importer/exporter output) | the plugin is stopped (`protocol`) |
| Log lines | 20 per second, 500 characters each | dropped, with one "… logs throttled" line |
| Linter diagnostics | 200 per call | the rest are dropped with a warning |
| Overlay decorations | 500 per diagram | the rest are dropped |

A plugin fault never affects rendering, exports or other plugins.

## 9. Overlays

Overlays add **declarative** decorations to the rendered preview. You return data; the app draws its own badges
(rounded, ≤ 12 characters, with a tone glyph `i` `!` `×` `✓` so colour is never the only signal), outlines (dashed
for `info`) and tooltips (≤ 200 characters). Text is always shown as text, never interpreted as markup.

```js
mermaidApp.registerOverlay('todo-badges', {
  render(ctx) {
    return ctx.layout.nodes
      .filter(n => /TODO/.test(ctx.diagram.source.split('\n').find(l => l.includes(n.id)) || ''))
      .map(n => ({ target: { kind: 'node', id: n.id }, badge: { text: 'TODO', tone: 'warning' }, tooltip: 'Unfinished step' }));
  }
});
```

Targets use Mermaid ids: nodes (`A`; sequence participants), subgraphs/composite states (`sub1`) and edges
(`"A>B"`, or `"A>B#2"` for the second `A → B` edge). Overlays of plugins with `"activation": "startup"` are
recomputed after every render; they are never part of copies, exports, snapshots or printouts.

## 10. Native sidecar plugins (Tier 2)

> **Native plugins run with your Windows account's rights. MermaidDiagram can't stop them from reading files or
> using the network directly. Install only plugins you trust.** (The Plugin Manager shows this line for every sidecar.)

Sidecars are available in the **standalone edition only**. The Microsoft Store edition never installs or starts them.

### Launch

- `entry` is the `.exe`; `sidecar.args` are passed **verbatim** (≤ 16 literal strings; no placeholders, nothing is
  appended). The working directory is the plugin folder. No shell is involved.
- The environment is **scrubbed**: only `SystemRoot`, `windir`, `SystemDrive`, `PATHEXT`, `NUMBER_OF_PROCESSORS`,
  `PROCESSOR_ARCHITECTURE`, `TEMP`/`TMP` (= `plugin-data\<id>\temp`), a minimal `PATH`, and `MDD_PLUGIN_ID`,
  `MDD_PLUGIN_DATA`, `MDD_PROTOCOL=1`, `MDD_APP_VERSION`.
- The process belongs to a Windows Job Object: it (and its children) end when the app exits or crashes, when the
  plugin is disabled, uninstalled or reloaded, after 5 minutes idle, and on any protocol violation.

### JSON-RPC 2.0 over stdio

One UTF-8 JSON object per line (`\n`, `\r\n` tolerated; lines ≤ 4 MB; responses ≤ 16 MB; no batches). stderr is
kept in a 64 KB ring buffer and logged (redacted) when the process crashes.

Host → sidecar:

| Method | Params | Result |
|---|---|---|
| `initialize` | `{protocolVersion: 1, appVersion, pluginId, grantedPermissions[], locale, isDark}` | `{protocolVersion: 1, capabilities: {importers[], exporters[], linters[], commands[]}}` (must be a subset of the manifest) |
| `importer/import` | `{id, fileName, extension, text?, bytesBase64?}` | `ImportResult` |
| `exporter/export` | `{id, diagram: {index, type, source}, svg, layout}` | `ExportResult` |
| `linter/lint` | `{id, diagram}` | `Diagnostic[]` |
| `command/run` | `{id, invocationId, docId, activeDiagram}` | `null` |
| `shutdown` | `{}` | `null`, followed by the notification `exit` |
| `$/cancelRequest` (notification) | `{id}` | — |

Sidecar → host (each checked against the granted permissions):

| Method | Permission | Notes |
|---|---|---|
| `host/log` (notification) | — | level + message ≤ 500, 20/s, redacted |
| `host/notify` | — | ≤ 5 per 10 s |
| `host/getActiveDocument` | `document.read` | as in Tier 1 |
| `host/replaceDiagram`, `host/insertDiagram`, `host/openNewDocument` | `document.write` | as in Tier 1 |
| `host/copyText` | `clipboard.write` | only during a command invocation |
| `host/readWorkspaceFile` | `fs.workspace.read` | `{relativePath}` inside the open workspace folder, ≤ 2 MB |
| `host/writeWorkspaceFile` | `fs.workspace.write` | the user confirms every write |
| `host/httpFetch` | `network.mediated` | https only, no loopback/private/link-local addresses, no redirects, 15 s, body ≤ 1 MB, response ≤ 4 MB; `Authorization` only as a `{{secret:name}}` token |
| `host/getSecret` | `secrets` | only names declared in `sidecar.secrets`, entered by the user in the Plugin Manager, approved once per session |

Error codes: the JSON-RPC standard codes plus `-32001 permission-denied`, `-32002 too-large`, `-32003 stale`,
`-32004 not-allowed`, `-32005 rate-limited`, `-32006 no-workspace`, `-32007 user-denied`, `-32008 timeout`.

Secrets are stored encrypted for the current Windows user (DPAPI, `plugin-secrets.dat`) and are redacted from every
log line.

## 11. Packaging and installing

Distribute a plugin as a **folder** or a **.zip**. The zip may have `plugin.json` at its root or inside exactly one
top-level folder (the GitHub "Download ZIP" layout).

Zip rules: ≤ 50 MB archive, ≤ 2,000 entries, ≤ 200 MB uncompressed (≤ 50 MB per entry, compression ratio ≤ 100 for
entries over 1 MB); no absolute paths, `..`, drive letters, `:` , device names, symbolic links, duplicate names
(compared case-insensitively) or password-protected entries.

Install with **Tools ▸ Plugins… ▸ Install ▸ From folder… / From .zip…**. The Plugin Manager validates the plugin,
shows its permissions (high-risk ones marked) and what it contributes, and installs it into
`<data folder>\plugins\<id>`. Installing a plugin whose id is already installed upgrades it (a lower version is allowed
with a warning). Nothing is downloaded from the internet by the app.

## 12. Debugging

- Turn on **Developer Mode** in the Plugin Manager: user plugins reload automatically when their files change.
- `mermaidApp.log.*` lines go to the app log (Help ▸ Open Log Folder), prefixed with your plugin id.
- Validation problems are listed in the plugin's details with the JSON path (`$.contributes.exporters[0].extension`).
- In the standalone edition, WebView2 DevTools (`Ctrl+Shift+I` in the preview) show the plugin frame and its worker;
  the worker's source appears as `mdd-plugin://<id>/<entry>`.

## 13. Worked example: the draw.io Interop plugin

`com.mermaiddiagram.drawio-interop` ([source](../MermaidDiagramApp/bundled-plugins/drawio-interop/)) ships with the
app and goes through exactly the same discovery, consent, sandbox and activation as any web plugin.

**Division of labour.** The XML conversion engine is part of the app (C#, unit-tested) and is exposed to plugins as the
host service `drawio` (permission `host.drawio`). The plugin declares the contributions, sniffs files, runs a pure
JavaScript compatibility linter and orchestrates the commands.

Its manifest (abridged):

```json
{
  "id": "com.mermaiddiagram.drawio-interop",
  "tier": "web", "entry": "main.js", "activation": "onUse", "minAppVersion": "1.9.0",
  "permissions": ["document.read", "document.write", "files.import", "files.export", "clipboard.write", "ui.notify", "host.drawio"],
  "contributes": {
    "importers": [{ "id": "drawio", "label": "draw.io Diagram", "extensions": [".drawio", ".drawio.xml", ".drawio.svg", ".xml"], "sniff": true }],
    "exporters": [{ "id": "drawio", "label": "draw.io Diagram", "extension": ".drawio", "diagramTypes": ["flowchart", "sequence", "er", "class", "state"] },
                  { "id": "drawio-svg", "label": "Editable SVG for draw.io", "extension": ".drawio.svg", "diagramTypes": ["flowchart", "sequence", "er", "class", "state"] }],
    "linters":   [{ "id": "drawio-compat", "label": "draw.io compatibility", "diagramTypes": ["*"], "runOn": "check" }],
    "commands":  [{ "id": "open-desktop", "title": "Open in draw.io", "category": "draw.io", "when": "diagram" },
                  { "id": "open-web", "title": "Open in draw.io (web)", "category": "draw.io", "when": "diagram" },
                  { "id": "reimport", "title": "Re-import from draw.io", "category": "draw.io", "when": "bridgeActive" },
                  { "id": "copy-xml", "title": "Copy as draw.io XML", "category": "draw.io", "when": "diagram" }]
  }
}
```

An importer that sniffs ambiguous files before converting them:

```js
mermaidApp.registerImporter('drawio', {
  async import(ctx) {
    if (needsSniff(ctx.fileName, ctx.extension)) {               // .xml / .svg
      const detected = await mermaidApp.host.invoke('drawio', 'detect', { text: ctx.text });
      if (!detected.isDrawio) throw new Error(`'${ctx.fileName}' isn't a draw.io diagram.`);
    }
    const result = await mermaidApp.host.invoke('drawio', 'import', { text: ctx.text, fileName: ctx.fileName });
    return { mermaid: result.mermaid, suggestedName: stemOf(ctx.fileName) + '.mmd', warnings: result.warnings };
  }
});
```

An exporter that passes the page's layout hint and SVG through:

```js
mermaidApp.registerExporter('drawio-svg', {
  async export(ctx) {
    const result = await mermaidApp.host.invoke('drawio', 'export',
      { diagramIndex: ctx.diagram.index, format: 'drawio-svg', layout: ctx.layout, svg: ctx.svg });
    return { content: result.content, warnings: result.warnings };
  }
});
```

A command that uses the clipboard (allowed because it runs inside the command invocation):

```js
mermaidApp.registerCommand('copy-xml', async (ctx) => {
  const result = await mermaidApp.host.invoke('drawio', 'export', { diagramIndex: ctx.activeDiagram.index, format: 'xml' });
  await mermaidApp.host.copyText(result.content);
  await mermaidApp.host.notify(`Copied draw.io XML (${result.shapes} shapes).`, 'success');
});
```

### The `drawio` host service

| Method | Params | Result |
|---|---|---|
| `export` | `{diagramIndex, format: 'drawio' \| 'drawio-svg' \| 'xml', layout?, svg?, compressed?}` | `{content, warnings[], shapes, connectors}` — the source is read by the app from the active editor; a plugin can't inject it |
| `import` | `{text, fileName, pageIndex?, allPages?}` | `{mermaid, diagramType, pageCount, pageNames[], usedRoundTripSource, warnings[]}` (text ≤ 20 MB) |
| `detect` | `{text}` | `{isDrawio, kind: 'mxfile' \| 'model' \| 'svg' \| 'none', pageCount}` |
| `openInDesktop` | `{diagramIndex}` | `{launched, path?, message}` — starts the draw.io Desktop bridge |
| `openInWeb` | `{diagramIndex}` | `{launched, copiedToClipboard}` — `app.diagrams.net` only |
| `bridgeStatus` | `{}` | `{active, fileName?, changed}` |
| `reimport` | `{}` | `{applied, message}` — one undoable edit, or a new tab if the diagram changed meanwhile |
| `stopBridge` | `{}` | `null` |

### The compatibility linter

| Code | Severity | Reported when |
|---|---|---|
| `DIO001` | info | the diagram type can't be exported (gantt, pie, …) — line 1 |
| `DIO002` | warning | `click X call …` / callbacks ("Click callbacks are dropped in draw.io.") |
| `DIO003` | info | Markdown-string labels (`` "`…`" ``) |
| `DIO004` | info | Font Awesome `fa:fa-…` icons |
| `DIO005` | warning | `@{ shape: X }` with a shape draw.io has no equivalent for ("Shape 'X' becomes a rectangle in draw.io.") |
| `DIO006` | info | `%% @icon` directives (kept for the round trip, not drawn) |
| `DIO007` | info | sequence `box` / `create` / `destroy` |
| `DIO008` | warning | `linkStyle default … interpolate …` ("Curve styles aren't exported.") |

### Round trip

Exported files keep the original Mermaid and a fingerprint of the draw.io model. Importing a file whose shapes were
only moved or resized gives back the original Mermaid byte for byte; after real edits the Mermaid is regenerated with
every original node id preserved.

## 14. Validation messages

Errors make a plugin *Invalid*; warnings are shown but don't block it.

| Code | Example |
|---|---|
| `E-JSON` | plugin.json isn't valid JSON (line 4, column 12). |
| `E-TOO-LARGE` | plugin.json is larger than 64 KB. |
| `E-DUPLICATE-PROPERTY` | 'id' appears twice. |
| `E-MISSING` | 'minAppVersion' is required. |
| `E-TYPE` | 'permissions' must be a list of strings. |
| `E-STRING` | 'name' contains control or direction-override characters. |
| `E-ID-FORMAT` | The id must look like 'publisher.plugin-name' (lowercase letters, digits, '-' and '.'). |
| `E-ID-RESERVED` | Ids starting with 'com.mermaiddiagram.' are reserved for built-in plugins. |
| `E-VERSION-FORMAT` | 'version' must be a semantic version such as 1.2.0. |
| `E-APP-RANGE` | 'maxAppVersion' is lower than 'minAppVersion'. |
| `E-TIER` | 'tier' must be 'web' or 'sidecar'. |
| `E-ENTRY-REQUIRED` | This plugin contributes commands, so it needs an 'entry' file. |
| `E-ENTRY-PATH` / `E-ENTRY-MISSING` / `E-ENTRY-TYPE` / `E-ENTRY-SIZE` | entry location, existence, extension and size |
| `E-PERMISSION-UNKNOWN` | Unknown permission 'network'. |
| `E-PERMISSION-TIER` | 'fs.workspace.read' is only available to sidecar plugins. |
| `E-CONTRIBUTION-ID` | Contribution id 'Open In' must use lowercase letters, digits and '-'. |
| `E-CONTRIBUTION-DUPLICATE` | Two exporters use the id 'drawio'. |
| `E-CONTRIBUTION-PERMISSION` | Exporters need the 'files.export' and 'document.read' permissions. |
| `E-CONTRIBUTION-VALUE` | '.Drawio' isn't a valid extension (use lowercase, e.g. '.drawio'). |
| `E-ASSET-PATH` / `E-ASSET-MISSING` / `E-ASSET-SIZE` | theme file / icon folder / icon checks |
| `E-URL` | 'homepage' must be an https:// address. |
| `E-SIDECAR-ARGS` | Sidecar arguments can't contain line breaks or placeholders. |
| `W-UNKNOWN-PROPERTY` | 'keybindings' isn't used by this version and was ignored. |
| `W-WHEN` | Unknown 'when' value 'selection' was treated as 'always'. |
| `W-EXT-SNIFF` | '.xml' importers should set "sniff": true. |

## 15. New in app 2.0.0

### The `plantuml` host service (`host.plantuml`)

Web plugins that declare `host.plantuml` can call the app's pure C# PlantUML converter (the bundled
`plantuml-interop` plugin is the worked example):

| Call | Params | Result |
|---|---|---|
| `host.invoke('plantuml', 'detect', { text })` | PlantUML text | `{ isPlantUml, kind, pageCount, pageKinds, pageNames, hasStartTag }` |
| `host.invoke('plantuml', 'import', { text, page?, allPages? })` | PlantUML text; a page index for multi-block files | `{ mermaid, diagramType, kind, pageCount, pageIndex, pageNames, suggestedName, warnings, warningCodes }` |
| `host.invoke('plantuml', 'export', { diagramIndex })` | a diagram of the active document | `{ content, diagramType, style, warnings, warningCodes }` |

Errors use the usual host codes (`NotAllowed` when there is no document, `TooLarge`, `HostError`). The converter
never touches the file system: `!include`, `!define`, `!procedure` and other preprocessor lines are refused with a
warning. Limits: 2 MB, 5,000 statements, 16 pages.

### Marketplace registry format

The Plugin Manager's Marketplace tab reads `registry/v1/plugins.json`:

```json
{
  "registryVersion": 1,
  "generated": "2027-01-01T00:00:00Z",
  "plugins": [{
    "id": "org.example.c4-export", "name": "C4 Export", "publisher": "Example", "description": "…",
    "categories": ["exporters"], "tier": "web", "homepage": "https://github.com/example/c4-export",
    "permissions": ["document.read", "files.export"], "verified": true,
    "latest": { "version": "1.2.0", "minAppVersion": "2.0.0", "maxAppVersion": null,
                "download": "https://github.com/example/c4-export/releases/download/v1.2.0/c4-export-1.2.0.zip",
                "sha256": "<64 lowercase hex of the zip bytes>", "size": 48213, "released": "2026-12-01" }
  }]
}
```

Rules: https URLs on GitHub hosts only; `sha256` is checked (fixed-time) against the downloaded zip; the zip's
`plugin.json` must have the same `id` and `version` and may not request permissions the listing doesn't show. The
registry is at most 1 MB and 500 entries; invalid entries are skipped. Nothing is ever installed without the usual
permission review, and the Microsoft Store edition never downloads plugin code (it shows **Get plugin…**).

### Declarative icon packs: the `cloud-icons` example

A plugin with only `iconPacks` contributions needs no `entry` and no permissions:

```json
{
  "id": "com.mermaiddiagram.cloud-icons", "tier": "web", "activation": "onUse", "permissions": [],
  "contributes": { "iconPacks": [ { "id": "aws-arch", "label": "AWS Architecture", "folder": "packs/aws" } ] }
}
```

Each pack folder has a `pack.json` (`id`, `name`, `icons[]` with `file`, `name`, `title`, `keywords`, `category`,
and optional `macros[]`) plus its SVGs (`viewBox="0 0 48 48"`, no scripts, styles, ids or external references).
Use an icon with `%% @icon fn aws-arch:lambda`. Installed (non-bundled) plugins get a `plg-<8 hex>` pack id.

