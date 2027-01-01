# Cloud Architecture Icons (bundled plugin)

Plugin id: `com.mermaiddiagram.cloud-icons`

Offline icon packs for cloud architecture diagrams. The plugin is declarative: it has no code
(`entry`) and asks for no permissions. It contributes three icon packs:

| Pack id | Label | Icons |
|---|---|---|
| `aws-arch` | AWS Architecture | 26 |
| `azure-arch` | Azure Architecture | 25 |
| `gcp-arch` | Google Cloud Architecture | 25 |

Each pack also has two ready-made flowchart macros (for example "AWS serverless API":
API gateway → function → key-value table).

## Usage

Put an `@icon` directive in a flowchart, or pick an icon in the Icon Packs dialog (Ctrl+Shift+K),
where the packs appear as "AWS Architecture (Cloud Architecture Icons)" and so on:

```mermaid
flowchart LR
    api["API"] --> fn["Orders function"] --> db[("Orders table")]
    %% @icon api aws-arch:api-gateway
    %% @icon fn aws-arch:lambda
    %% @icon db aws-arch:dynamodb
```

## Files

- `packs/<vendor>/pack.json`: the pack manifest (names, titles, keywords, categories, macros) read by
  the local icon pack loader.
- `packs/<vendor>/*.svg`: one 48×48 icon per service. Each is a plain SVG (shapes with fill and stroke
  only, no ids, styles, scripts or links) that passes the app's SVG sanitizer unchanged.
- `packs/<vendor>/*.mmd`: the macros.

## Trademark disclaimer

These icons are **original, simplified glyphs authored for MermaidDiagram** and released under the
MIT licence (see `LICENSE`). They are **not** the official AWS, Microsoft Azure or Google Cloud
architecture icons, no vendor artwork was copied, and their colours are generic accents rather than
vendor brand colours.

Amazon Web Services, AWS and the names of AWS services are trademarks of Amazon.com, Inc. or its
affiliates. Microsoft, Azure and the names of Azure services are trademarks of the Microsoft group of
companies. Google Cloud and the names of Google Cloud services are trademarks of Google LLC. All
other product names are trademarks of their respective owners. They are used here only to identify
the services the icons stand for; this plugin is not affiliated with, sponsored by or endorsed by
any of these companies.
