# mermaid-diagram-cli in CI/CD

`mermaid-diagram-cli` is the headless companion of the Mermaid Diagram desktop app. It validates, lints,
diffs, link-checks and exports the Mermaid diagrams in your Markdown and `.mmd` files. It runs on Windows, Linux
and macOS with the .NET 8 runtime, and it **never connects to the network**: it reads your files, runs your local
`git` with read-only commands, and (only for SVG/PNG) starts a local headless Chrome or Edge with networking blocked.

| Template | File |
|---|---|
| GitHub Actions | [`github-actions/mermaid-diagrams.yml`](github-actions/mermaid-diagrams.yml) |
| Bitbucket Pipelines | [`bitbucket-pipelines.yml`](bitbucket-pipelines.yml) |
| Azure Pipelines | [`azure-pipelines.yml`](azure-pipelines.yml) |
| Recommended lint config | [`.mermaidlint.json`](.mermaidlint.json) |
| Sample documents | [`fixtures/`](fixtures/README.md) |

## Install

- **From this repository** (what the templates do):
  `dotnet build MermaidDiagramCli/MermaidDiagramCli.csproj -c Release`, then run
  `dotnet MermaidDiagramCli/bin/x64/Release/net8.0/mermaid-diagram-cli.dll <command>` (the output folder is
  `bin/Release/net8.0` when built from the Visual Studio solution).
- **As a .NET tool**: `pwsh scripts/build-cli.ps1` writes a NuGet package to `artifacts/cli/nupkg`; install it with
  `dotnet tool install --global MermaidDiagram.Cli --add-source ./artifacts/cli/nupkg`.
- **As a zip**: `scripts/build-cli.ps1` also writes framework-dependent zips for win-x64, win-arm64, linux-x64 and
  osx-arm64 with SHA-256 sums. Nothing is signed or uploaded by the script.

The CLI is not part of the Microsoft Store package; it is distributed separately (open source).

## Commands

```
mermaid-diagram-cli validate docs
mermaid-diagram-cli lint docs --format sarif --output mermaid-lint.sarif --fail-on error
mermaid-diagram-cli workspace-check docs
mermaid-diagram-cli diff git:main --file docs/architecture.md docs/architecture.md --format md
mermaid-diagram-cli batch-export docs --formats html,md --output site
mermaid-diagram-cli version
```

Run `mermaid-diagram-cli help <command>` for every option.

## Exit codes

| Tool | 0 | 1 | 2 |
|---|---|---|---|
| `mermaid-diagram-cli` | OK | findings (at or above `--fail-on`, health below `--min-score`, changes with `--fail-on-change`, failed export items) | usage error, unreadable input, invalid `.mermaidlint.json`, missing renderer for svg/png, I/O failure, cancellation |
| `MermaidDiagramApp.exe --export` | OK | failures | usage |
| `MermaidDiagramApp.exe --diff-pr` | clean | error | drift |

## SARIF upload

`lint --format sarif` (and `validate` / `workspace-check`) writes SARIF 2.1.0. On GitHub, upload it with
`github/codeql-action/upload-sarif@v3` (the workflow needs `security-events: write`); findings then show up in the
**Security → Code scanning** tab and as pull request annotations. Fingerprints (`partialFingerprints.mddLint/v1`)
are stable across line moves, so alerts don't churn.

**Bitbucket Code Insights:** keep `lint --format json` as an artifact, or post the SARIF/JSON findings to the Code
Insights reports API from a pipeline step with your own app password. The CLI does not call any API itself.

## Configuration

Put a `.mermaidlint.json` at the root of your docs (or pass `--config`). The CLI looks from each file's folder
upward to the first `.mermaidlint.json`, stopping at the scanned folder, the git root or the file-system root.
Without a config, the `recommended` preset applies. `failOn` in the config sets the default `--fail-on`.

## Caching

Cache `~/.nuget/packages` keyed on the `*.csproj` / `*.props` hashes (the GitHub template shows how). The build
takes well under a minute on hosted runners.

## No browser? html and md only

`validate`, `lint`, `diff`, `workspace-check` and `batch-export --formats html,md` need no browser. SVG and PNG need a
local Chrome, Chromium or Edge. Without one, `--formats svg` or `png` fails with exit code 2 and `pptx` falls back to
source-text slides. On Debian/Ubuntu runners:

```
sudo apt-get update && sudo apt-get install -y chromium
mermaid-diagram-cli batch-export docs --formats svg,png,html,md --renderer chrome --browser "$(command -v chromium)" --output site
```

The browser is started with `--headless=new`, DNS mapped to nothing (`--host-resolver-rules`), a temporary profile and
a `file://` page with a strict Content Security Policy, so it cannot reach the network either.
