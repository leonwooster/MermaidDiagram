# MermaidDiagramCli (`mermaid-diagram-cli`)

Cross-platform headless CLI of Mermaid Diagram (net8.0, AnyCPU, packable as the .NET tool `MermaidDiagram.Cli`).

- **All logic lives in the app tree** (`MermaidDiagramApp/Services/Engine/**`, namespace `MermaidDiagramApp.Services`),
  so the app's test project and the Linux harness test it. `Program.cs` is a thin shim over `CliApplication.RunAsync`.
- **Linked files, no project reference:** the csproj compiles every `Services/Engine/**/*.cs` file plus the explicit
  manifest of existing pure services in [`CoreFiles.props`](CoreFiles.props). Never add `BatchExportService`,
  `AppUpdateService`, `Services/Export/**`, `AppStoragePaths`, `AppEnvironment`, `DistributionPolicy`,
  `*SecretStore*`, `*PublishClient*` or `Logging/*` (except `LogSanitizer.cs`): they pull WinRT, DPAPI, HTTP or the
  app state graph. `V210EngineIsolationTests` enforce this.
- **Version:** keep `Version`/`AssemblyVersion`/`FileVersion` in sync with `MermaidDiagramApp.csproj`.
- **Platform:** the repo's `Directory.Build.props` maps an empty/AnyCPU platform to x64, so output lands in
  `bin/x64/<Configuration>/net8.0/` (`bin/<Configuration>/net8.0/` from the solution); `PlatformTarget=AnyCPU` keeps
  the IL portable.

```
dotnet build MermaidDiagramCli -c Release
dotnet MermaidDiagramCli/bin/x64/Release/net8.0/mermaid-diagram-cli.dll help
pwsh scripts/build-cli.ps1          # per-runtime zips, SHA-256 sums and the .NET tool package
```

Commands: `validate`, `lint`, `diff`, `workspace-check`, `batch-export`, `version`, `help`. Exit codes: 0 OK,
1 findings, 2 usage/IO. CI templates and fixtures: [`examples/ci/`](../examples/ci/README.md). The CLI never
connects to the network.

**Headless rendering:** SVG/PNG use the browser's one-shot `--dump-dom` / `--screenshot` modes (no CDP, spec C30).
If the browser doesn't answer within the timeout (60 s), the remaining SVG/PNG items of that run fail immediately
instead of each waiting again. Known environment issue: Chrome with managed policies that force-install extensions
can hang in these modes on a fresh profile (seen with Chrome 157 on the v2.1 Linux QA box).
