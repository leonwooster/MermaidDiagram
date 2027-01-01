# PlantUML Interop (bundled plugin)

`com.mermaiddiagram.plantuml-interop` ships with MermaidDiagram 2.0.0 and later. It is a regular **Tier 1 web plugin**:
it is discovered, consented, activated and sandboxed exactly like a plugin you install yourself (see
[docs/PLUGIN_SDK.md](../../../docs/PLUGIN_SDK.md)). Bundled plugins are read-only: you can disable this one in
**Tools ▸ Plugins…** (`Ctrl+Shift+X`), but not uninstall or edit it.

## What it does

| Feature | Where |
|---|---|
| Import `.puml`, `.plantuml`, `.pu`, `.iuml` and `.wsd` files (several `@startuml` blocks included) into a new untitled tab | File ▸ Import ▸ PlantUML Diagram…, drag and drop, double-click |
| Export the diagram at the caret to a `.puml` file | File ▸ Export ▸ PlantUML Diagram (.puml)… |
| Copy the diagram as PlantUML text | Command Palette ▸ PlantUML: Copy as PlantUML |
| Convert PlantUML text you pasted into a tab to Mermaid (opens a new tab) | Command Palette ▸ PlantUML: Convert PlantUML from clipboard text… |
| Warn about Mermaid features PlantUML can't represent | Check Mermaid Syntax (F7), rules `PUML001`–`PUML006` |

PlantUML → Mermaid covers **sequence, class, activity (new syntax), use case, component, state and ER (IE notation)**
diagrams. Mermaid → PlantUML covers **flowchart** (as an activity diagram when it has a single start and no cycles,
otherwise component style), **sequence, class, state and ER** diagrams.

## Permissions

| Permission | Why |
|---|---|
| `document.read` | read the diagram being exported or checked, and the pasted PlantUML text |
| `document.write` | importers and the convert command open a new tab |
| `files.import` / `files.export` | receive the file you picked / save to the file you picked |
| `clipboard.write` | Copy as PlantUML (only while you run the command) |
| `ui.notify` | short notifications |
| `host.plantuml` | the built-in PlantUML converter (runs in the app, not in the plugin) |

The plugin never sees file paths, never touches the network and keeps no data of its own.

## Limits

- The converter is built into the app; it does **not** run `plantuml.jar` and needs no Java.
- The preprocessor is refused: `!include`, `!includeurl`, `!import`, `!define`, `!procedure`, `!function` and
  variables are reported as warnings and never read any file.
- `skinparam`, `!theme`, `<style>`, sprites and colours are dropped with a warning.
- Caps: 2 MB of text, 5,000 statements per diagram, 16 `@startuml` blocks per file.

## Linter rules

| Code | Meaning |
|---|---|
| `PUML001` | The diagram type has no PlantUML export. |
| `PUML002` | Architecture diagrams (`architecture-beta`) have no PlantUML equivalent. |
| `PUML003` | `click` links and callbacks are dropped. |
| `PUML004` | `classDef`, `class` assignments and `style` colours are dropped. |
| `PUML005` | `linkStyle` is dropped. |
| `PUML006` | Subgraph `direction` is dropped. |

## Licence

MIT, see [LICENSE](LICENSE). PlantUML is a trademark of its respective owner; this plugin is not affiliated with it.
