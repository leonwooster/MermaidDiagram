using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Fake git for the CLI: answers --version, rev-parse --show-toplevel and show &lt;ref&gt;:&lt;path&gt;. No process starts.</summary>
internal sealed class CliFakeGitRunner : IGitCommandRunner
{
    public CliFakeGitRunner(string root) => Root = root;
    public string Root { get; }
    public bool NotARepository { get; set; }
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal); // "ref:path" -> text
    public List<string[]> Calls { get; } = new();

    public Task<(int ExitCode, string Output)?> RunAsync(string workingDirectory, CancellationToken ct, params string[] arguments)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add(arguments);
        (int, string)? result = arguments switch
        {
            _ when arguments.Contains("--version") => (0, "git version 2.45.0\n"),
            _ when arguments.Contains("--show-toplevel") => NotARepository ? (128, "") : (0, Root + "\n"),
            _ when arguments.Contains("show") => Files.TryGetValue(arguments.Last(), out var text) ? (0, text) : (128, ""),
            _ => (0, "")
        };
        return Task.FromResult(result);
    }
}

internal sealed class FixedTimeProvider : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(2027, 1, 2, 10, 0, 0, TimeSpan.Zero);
}

/// <summary>An ICliFileSystem whose reads blow up, to prove unexpected exceptions map to exit 2.</summary>
internal sealed class ThrowingCliFileSystem : ICliFileSystem
{
    public bool FileExists(string path) => true;
    public bool DirectoryExists(string path) => false;
    public string? ReadAllText(string path, long maxBytes = CliFileSystem.DefaultMaxReadBytes) => throw new InvalidOperationException("disk on fire");
    public byte[]? ReadAllBytes(string path, long maxBytes = CliFileSystem.DefaultMaxReadBytes) => throw new InvalidOperationException("disk on fire");
    public void WriteAllText(string path, string text) => throw new InvalidOperationException();
    public void WriteAllBytes(string path, byte[] data) => throw new InvalidOperationException();
    public void CreateDirectory(string path) { }
    public ICodebaseFileSource AsCodebaseFileSource() => throw new InvalidOperationException();
}

/// <summary>
/// v2.1 mermaid-diagram-cli end to end (spec §6.1–§6.3): in-memory file system, fake git and fake process runner for
/// validate/lint/diff/version/usage; a temp folder on disk for workspace-check and batch-export. No network, no browser.
/// </summary>
public class CliApplicationTests : IDisposable
{
    private static readonly string Work = Path.GetFullPath("/work");
    private static readonly string Tool = Path.GetFullPath("/tool");
    private readonly List<string> _tempFolders = new();

    private const string Cyclic = "flowchart TD\n  OrderService[Order service] --> PaymentService[Payment service]\n  PaymentService --> LedgerService[Ledger service]\n  LedgerService --> OrderService\n";
    private const string Clean = "# Orders\n\n```mermaid\nflowchart LR\n  Browse[Browse catalog] --> Cart[Add to cart]\n  Cart --> Checkout{Ready to pay?}\n  Checkout -->|yes| Pay[Pay by card]\n  Checkout -->|no| Saved[Save for later]\n```\n";

    public void Dispose()
    {
        foreach (var f in _tempFolders)
        {
            try { Directory.Delete(f, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static InMemoryCliFileSystem Fs()
    {
        var fs = new InMemoryCliFileSystem();
        fs.Add(Path.Combine(Tool, "assets", "mermaid-version.txt"), "13.0.0\n");
        fs.Add(Path.Combine(Tool, "assets", "mermaid.min.js"), "/* fake mermaid */");
        return fs;
    }

    private static CliEnvironment Env(ICliFileSystem fs, IGitCommandRunner? git = null, Dictionary<string, string>? vars = null, string? cwd = null, string? tool = null) => new()
    {
        FileSystem = fs,
        CurrentDirectory = cwd ?? Work,
        BaseDirectory = tool ?? Tool,
        GetEnvironmentVariable = k => vars != null && vars.TryGetValue(k, out var v) ? v : null,
        GitRunner = git,
        ProcessRunner = new FakeProcessRunner(),
        Clock = new FixedTimeProvider(),
        Platform = CliPlatform.Linux,
        TempDirectory = Path.GetTempPath()
    };

    private static async Task<(int Code, string Out, string Err)> Run(CliEnvironment env, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = await CliApplication.RunAsync(args, stdout, stderr, env, CancellationToken.None);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static string W(string relative) => Path.Combine(Work, relative.Replace('/', Path.DirectorySeparatorChar));

    private string TempWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdd-cli-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempFolders.Add(dir);
        return dir;
    }

    // ---------- version / help / usage ----------

    [Fact]
    public async Task Version_PrintsToolEngineAndMermaidVersion()
    {
        var (code, output, _) = await Run(Env(Fs()), "version");
        Assert.Equal(0, code);
        Assert.StartsWith("mermaid-diagram-cli " + AppVersionInfo.GetInstalledVersion() + "\n", output);
        Assert.Contains("mermaid: 13.0.0", output);
        Assert.Contains("engine:", output);
    }

    [Fact]
    public async Task Version_Json()
    {
        var (code, output, _) = await Run(Env(Fs()), "version", "--format", "json");
        Assert.Equal(0, code);
        var root = JsonDocument.Parse(output).RootElement;
        Assert.Equal("mermaid-diagram-cli", root.GetProperty("tool").GetString());
        Assert.Equal("13.0.0", root.GetProperty("mermaid").GetString());
        Assert.True(root.GetProperty("lintRules").GetInt32() > 0);
    }

    [Fact]
    public async Task Help_ListsEveryCommandAndTheExitCodes()
    {
        var (code, output, _) = await Run(Env(Fs()), "help");
        Assert.Equal(0, code);
        foreach (var c in new[] { "validate", "lint", "diff", "workspace-check", "batch-export", "version" }) Assert.Contains(c, output);
        Assert.Contains("Exit codes", output);
        var (_, lintHelp, _) = await Run(Env(Fs()), "help", "lint");
        Assert.Contains("--min-score", lintHelp);
    }

    [Fact]
    public async Task UnknownCommand_IsUsageError_WithSuggestion()
    {
        var (code, output, err) = await Run(Env(Fs()), "lnit", "docs");
        Assert.Equal(2, code);
        Assert.Equal(string.Empty, output);
        Assert.Contains("Did you mean 'lint'?", err);
    }

    [Fact]
    public async Task MissingArguments_IsUsageError() => Assert.Equal(2, (await Run(Env(Fs()), "lint")).Code);

    [Fact]
    public async Task MissingPath_IsUsageError()
    {
        var (code, _, err) = await Run(Env(Fs()), "lint", "nope.md");
        Assert.Equal(2, code);
        Assert.Contains("Not found", err);
    }

    [Fact]
    public async Task UnsupportedFileType_IsUsageError()
    {
        var fs = Fs().Add(W("notes.txt"), "hello");
        Assert.Equal(2, (await Run(Env(fs), "lint", "notes.txt")).Code);
    }

    [Fact]
    public async Task Cancellation_IsExitTwo()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var err = new StringWriter();
        var code = await CliApplication.RunAsync(new[] { "version" }, new StringWriter(), err, Env(Fs()), cts.Token);
        Assert.Equal(2, code);
        Assert.Contains("Cancelled", err.ToString());
    }

    [Fact]
    public async Task UnexpectedException_IsExitTwo_WithoutStackUnlessVerbose()
    {
        var (code, _, err) = await Run(Env(new ThrowingCliFileSystem()), "lint", "a.mmd");
        Assert.Equal(2, code);
        Assert.Contains("unexpected InvalidOperationException", err);
        Assert.DoesNotContain("   at ", err);
        var (verboseCode, _, verboseErr) = await Run(Env(new ThrowingCliFileSystem()), "lint", "a.mmd", "--verbose");
        Assert.Equal(2, verboseCode);
        Assert.Contains("   at ", verboseErr);
    }

    // ---------- lint ----------

    [Fact]
    public async Task Lint_CleanDocument_ExitsZero_WithHealthLine()
    {
        var fs = Fs().Add(W("docs/clean.md"), Clean);
        var (code, output, _) = await Run(Env(fs), "lint", "docs/clean.md");
        Assert.Equal(0, code);
        Assert.Contains("docs/clean.md  Health ", output);
        Assert.Contains("1 file · 0 errors", output);
    }

    [Fact]
    public async Task Lint_Cycle_IsAWarning_FailsOnlyWithFailOnWarn()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic);
        var (defaultCode, output, _) = await Run(Env(fs), "lint", "docs/cyclic.mmd");
        Assert.Equal(0, defaultCode);
        Assert.Matches(@"docs/cyclic\.mmd:\d+:\d+: warning ARCH001 ", output);

        Assert.Equal(1, (await Run(Env(fs), "lint", "docs/cyclic.mmd", "--fail-on", "warn")).Code);
        Assert.Equal(0, (await Run(Env(fs), "lint", "docs/cyclic.mmd", "--fail-on", "never")).Code);
    }

    [Fact]
    public async Task Lint_Json_IsSchemaV1_AndDeterministic()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic).Add(W("docs/clean.md"), Clean);
        var (code, first, _) = await Run(Env(fs), "lint", "docs", "--format", "json");
        var (_, second, _) = await Run(Env(fs), "lint", "docs", "--format", "json");
        Assert.Equal(0, code);
        Assert.Equal(first, second);
        var root = JsonDocument.Parse(first).RootElement;
        Assert.Equal("mermaid-diagram-cli", root.GetProperty("tool").GetString());
        Assert.Equal("lint", root.GetProperty("command").GetString());
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(new[] { "docs/clean.md", "docs/cyclic.mmd" }, root.GetProperty("documents").EnumerateArray().Select(d => d.GetProperty("path").GetString()));
        Assert.Contains(root.GetProperty("findings").EnumerateArray(), f => f.GetProperty("ruleId").GetString() == "ARCH001" && f.GetProperty("severity").GetString() == "warning");
        Assert.Equal(2, root.GetProperty("summary").GetProperty("files").GetInt32());
    }

    [Fact]
    public async Task Lint_Sarif_HasRelativeUrisAndRules()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic);
        var (code, output, _) = await Run(Env(fs), "lint", "docs", "--format", "sarif");
        Assert.Equal(0, code);
        var run = JsonDocument.Parse(output).RootElement.GetProperty("runs")[0];
        Assert.Contains(run.GetProperty("tool").GetProperty("driver").GetProperty("rules").EnumerateArray(), r => r.GetProperty("id").GetString() == "ARCH001");
        var result = run.GetProperty("results").EnumerateArray().First(r => r.GetProperty("ruleId").GetString() == "ARCH001");
        Assert.Equal("warning", result.GetProperty("level").GetString());
        var location = result.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation");
        Assert.Equal("docs/cyclic.mmd", location.GetProperty("uri").GetString());
        Assert.Equal("%SRCROOT%", location.GetProperty("uriBaseId").GetString());
    }

    [Fact]
    public async Task Lint_OutputOption_WritesTheReportFile()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic);
        var (code, output, err) = await Run(Env(fs), "lint", "docs", "--format", "sarif", "--output", "out/lint.sarif");
        Assert.Equal(0, code);
        Assert.Equal(string.Empty, output);
        Assert.Contains("Report written to out/lint.sarif", err);
        Assert.Contains("\"version\": \"2.1.0\"", fs.ReadAllText(W("out/lint.sarif")));
    }

    [Fact]
    public async Task Lint_ConfigFailOnWarn_IsUsed_ButTheOptionWins()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic).Add(W("docs/.mermaidlint.json"), "{\n  \"version\": 1,\n  \"failOn\": \"warn\"\n}\n");
        Assert.Equal(1, (await Run(Env(fs), "lint", "docs/cyclic.mmd")).Code);
        Assert.Equal(0, (await Run(Env(fs), "lint", "docs/cyclic.mmd", "--fail-on", "error")).Code);
    }

    [Fact]
    public async Task Lint_ExplicitConfig_Missing_IsUsageError()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic);
        Assert.Equal(2, (await Run(Env(fs), "lint", "docs", "--config", "missing.json")).Code);
    }

    [Fact]
    public async Task Lint_ConfigFromANewerVersion_IsExitTwo_WithCfgFinding()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic).Add(W("docs/.mermaidlint.json"), "{\n  \"version\": 2\n}\n");
        var (code, output, _) = await Run(Env(fs), "lint", "docs/cyclic.mmd");
        Assert.Equal(2, code);
        Assert.Contains("CFG001", output);
    }

    [Fact]
    public async Task Lint_MinScore_FailsBelowTheThreshold()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic);
        var (code, _, err) = await Run(Env(fs), "lint", "docs/cyclic.mmd", "--min-score", "100");
        Assert.Equal(1, code);
        Assert.Contains("below the minimum 100", err);
        Assert.Equal(0, (await Run(Env(fs), "lint", "docs/cyclic.mmd", "--min-score", "0")).Code);
    }

    [Fact]
    public async Task Lint_FolderScan_RespectsGitIgnore_UnlessNoGitIgnore()
    {
        var fs = Fs().Add(W("docs/clean.md"), Clean).Add(W("docs/generated/cyclic.mmd"), Cyclic).Add(W("docs/.gitignore"), "generated/\n");
        var (code, output, _) = await Run(Env(fs), "lint", "docs", "--fail-on", "warn");
        Assert.Equal(0, code);
        Assert.DoesNotContain("cyclic.mmd", output);
        var (noIgnoreCode, noIgnoreOutput, _) = await Run(Env(fs), "lint", "docs", "--fail-on", "warn", "--no-gitignore");
        Assert.Equal(1, noIgnoreCode);
        Assert.Contains("docs/generated/cyclic.mmd", noIgnoreOutput);
    }

    [Fact]
    public async Task Lint_Color_OnlyWhenAskedOrOnATerminal()
    {
        var fs = Fs().Add(W("docs/cyclic.mmd"), Cyclic);
        Assert.DoesNotContain("\u001b[", (await Run(Env(fs), "lint", "docs/cyclic.mmd")).Out);
        Assert.Contains("\u001b[", (await Run(Env(fs), "lint", "docs/cyclic.mmd", "--color", "always")).Out);
    }

    [Theory]
    [InlineData("auto", true, null, true)]
    [InlineData("auto", true, "1", false)]
    [InlineData("auto", false, null, false)]
    [InlineData("always", false, "1", true)]
    [InlineData("never", true, null, false)]
    public void UseColor(string mode, bool tty, string? noColor, bool expected) =>
        Assert.Equal(expected, CliTextFormatter.UseColor(mode, tty, k => k == "NO_COLOR" ? noColor : null));

    [Fact]
    public void HealthLine_HasTheSpecFormat()
    {
        var health = new LintHealth(84, 'B', new[]
        {
            new LintCategoryScore(LintCategory.Structure, 40, 4, 36),
            new LintCategoryScore(LintCategory.Complexity, 30, 6, 24),
            new LintCategoryScore(LintCategory.Readability, 30, 6, 24)
        }, 12);
        Assert.Equal("docs/arch.md  Health B (84)  S 36/40 · C 24/30 · R 24/30",
            CliTextFormatter.FormatHealth(new CliDocumentHealth("docs/arch.md", health, false, 1), color: false));
        Assert.Contains("not analyzed", CliTextFormatter.FormatHealth(new CliDocumentHealth("a.md", null, false, 0), false));
    }

    [Fact]
    public void FindingLine_IsGccStyle()
    {
        var f = new CliFinding("ARCH005", "high-fan-out", LintSeverity.Warn, "Node Payments has 9 outgoing edges", "docs/arch.md", 42, 3, 2, Array.Empty<string>(), "0");
        Assert.Equal("docs/arch.md:42:3: warning ARCH005 Node Payments has 9 outgoing edges", CliTextFormatter.FormatFinding(f, false));
    }

    // ---------- validate ----------

    private static IReadOnlyList<string> Rules(string text, bool md) => ValidateCommand.ValidateText("d.md", text, md).Select(f => f.RuleId).ToList();

    [Fact]
    public void Validate_CleanDocuments_HaveNoFindings()
    {
        Assert.Empty(Rules(Clean, true));
        Assert.Empty(Rules(Cyclic, false));
        Assert.Empty(Rules("sequenceDiagram\n  A->>B: hi\n", false));
        Assert.Empty(Rules("mindmap\n  root((Root))\n    Child\n", false));
    }

    [Fact]
    public void Validate_UnclosedFence() => Assert.Contains("VAL001", Rules("# T\n\n```mermaid\nflowchart LR\n  A --> B\n", true));

    [Fact]
    public void Validate_EmptyDiagrams()
    {
        Assert.Contains("VAL002", Rules("\n\n", false));
        Assert.Contains("VAL002", Rules("```mermaid\n%% only a comment\n```\n", true));
        Assert.Contains("VAL002", Rules("```mermaid\nflowchart LR\n```\n", true));
    }

    [Fact]
    public void Validate_UnknownType()
    {
        var findings = ValidateCommand.ValidateText("x.mmd", "flowchartt LR\n  A --> B\n", false);
        var f = Assert.Single(findings);
        Assert.Equal("VAL003", f.RuleId);
        Assert.Equal(1, f.Line);
        Assert.Equal(LintSeverity.Error, f.Severity);
    }

    [Fact]
    public void Validate_UnclosedSubgraph_SequenceBlock_ClassBlock()
    {
        Assert.Contains("VAL004", Rules("flowchart LR\n  subgraph G[Group]\n    A --> B\n", false));
        Assert.Contains("VAL005", Rules("sequenceDiagram\n  loop Every minute\n    A->>B: ping\n", false));
        Assert.Contains("VAL006", Rules("classDiagram\n  class Animal {\n    +name\n", false));
    }

    [Fact]
    public void Validate_StateWarnings() => Assert.Contains("VAL007", Rules("stateDiagram-v2\n  state Busy {\n    [*] --> Working\n", false));

    [Fact]
    public void Validate_FrontMatterNeverClosed() => Assert.Contains("VAL008", Rules("---\ntitle: Orders\nflowchart LR\n  A --> B\n", false));

    [Fact]
    public void Validate_InvalidAndDuplicateDiagramIds()
    {
        Assert.Contains("VAL010", Rules("flowchart LR\n  %% @id 9lives\n  A --> B\n", false));
        var md = "```mermaid\nflowchart LR\n  %% @id orders\n  A --> B\n```\n\n```mermaid\nflowchart LR\n  %% @id Orders\n  C --> D\n```\n";
        var dup = ValidateCommand.ValidateText("d.md", md, true).Single(f => f.RuleId == "VAL011");
        Assert.Equal(2, dup.DiagramIndex);
        Assert.Equal(9, dup.Line);
    }

    [Fact]
    public void Validate_WalkthroughDirectiveWarnings() =>
        Assert.Contains("VAL009", Rules("flowchart LR\n  A --> B\n  %% @step A bogus_option\n", false));

    [Fact]
    public async Task Validate_Command_ExitCodes()
    {
        var fs = Fs().Add(W("docs/ok.md"), Clean).Add(W("docs/bad.mmd"), "flowchartt LR\n  A --> B\n");
        Assert.Equal(0, (await Run(Env(fs), "validate", "docs/ok.md")).Code);
        var (code, output, _) = await Run(Env(fs), "validate", "docs");
        Assert.Equal(1, code);
        Assert.Contains("docs/bad.mmd:1:1: error VAL003 ", output);
        Assert.Equal(0, (await Run(Env(fs), "validate", "docs", "--fail-on", "never")).Code);
    }

    [Fact]
    public async Task Validate_WithRendererButNoBrowser_IsExitTwo()
    {
        var fs = Fs().Add(W("docs/ok.md"), Clean);
        var (code, _, err) = await Run(Env(fs, vars: new() { ["PATH"] = "/nowhere" }), "validate", "docs", "--renderer", "chrome");
        Assert.Equal(2, code);
        Assert.Contains("headless", err);
    }

    [Fact]
    public async Task Validate_WithRenderer_MapsParseErrorsToLines()
    {
        var fs = Fs().Add(W("docs/ok.md"), Clean).Add(W("bin/chrome"), "");
        var runner = new FakeProcessRunner { Respond = _ => new ProcessRunResult(0, FakeProcessRunner.Dom("[{\"index\":0,\"error\":\"Parse error on line 2: unexpected token\"}]"), "", false, false) };
        var env = Env(fs);
        env = new CliEnvironment
        {
            FileSystem = env.FileSystem, CurrentDirectory = env.CurrentDirectory, BaseDirectory = TempToolWithMermaid(), GetEnvironmentVariable = env.GetEnvironmentVariable,
            ProcessRunner = runner, Clock = env.Clock, Platform = env.Platform, TempDirectory = TempWorkspace()
        };
        var (code, output, _) = await Run(env, "validate", "docs", "--renderer", "chrome", "--browser", "bin/chrome");
        Assert.Equal(1, code);
        Assert.Contains("docs/ok.md:5:1: error VAL012 Parse error on line 2", output);
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND", Assert.Single(runner.Requests).Arguments);
    }

    private string TempToolWithMermaid()
    {
        var tool = TempWorkspace();
        Directory.CreateDirectory(Path.Combine(tool, "assets"));
        File.WriteAllText(Path.Combine(tool, "assets", "mermaid.min.js"), "/* fake */");
        return tool;
    }

    // ---------- diff ----------

    private const string DiffA = "flowchart LR\n  Client[Client] --> Gateway[API gateway]\n  Gateway --> Legacy[Legacy billing]\n";
    private const string DiffB = "flowchart LR\n  Client[Client] --> Gateway[API gateway]\n  Gateway --> Billing[Billing service]\n";

    [Fact]
    public async Task Diff_Markdown_UsesThePrReviewHeader()
    {
        var fs = Fs().Add(W("a.mmd"), DiffA).Add(W("b.mmd"), DiffB);
        var (code, output, _) = await Run(Env(fs), "diff", "a.mmd", "b.mmd", "--format", "md");
        Assert.Equal(0, code);
        Assert.StartsWith(PrReviewExportBuilder.Header, output);
    }

    [Fact]
    public async Task Diff_Json_Parses()
    {
        var fs = Fs().Add(W("a.mmd"), DiffA).Add(W("b.mmd"), DiffB);
        var (code, output, _) = await Run(Env(fs), "diff", "a.mmd", "b.mmd", "--format", "json");
        Assert.Equal(0, code);
        Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(output).RootElement.ValueKind);
    }

    [Fact]
    public async Task Diff_Text_ListsChangesAndTotals()
    {
        var fs = Fs().Add(W("a.mmd"), DiffA).Add(W("b.mmd"), DiffB);
        var (code, output, _) = await Run(Env(fs), "diff", "a.mmd", "b.mmd");
        Assert.Equal(0, code);
        Assert.Contains("Diff a.mmd → b.mmd", output);
        Assert.Contains("Total:", output);
    }

    [Fact]
    public async Task Diff_FailOnChange()
    {
        var fs = Fs().Add(W("a.mmd"), DiffA).Add(W("b.mmd"), DiffB).Add(W("c.mmd"), DiffA);
        Assert.Equal(1, (await Run(Env(fs), "diff", "a.mmd", "b.mmd", "--fail-on-change")).Code);
        Assert.Equal(0, (await Run(Env(fs), "diff", "a.mmd", "c.mmd", "--fail-on-change")).Code);
    }

    [Fact]
    public async Task Diff_OutputFolder_WritesReviewFiles()
    {
        var fs = Fs().Add(W("a.mmd"), DiffA).Add(W("b.mmd"), DiffB);
        var (code, _, _) = await Run(Env(fs), "diff", "a.mmd", "b.mmd", "--output", "review/");
        Assert.Equal(0, code);
        Assert.StartsWith(PrReviewExportBuilder.Header, fs.ReadAllText(W("review/review.md")));
        Assert.NotNull(fs.ReadAllText(W("review/review.json")));
    }

    [Fact]
    public async Task Diff_GitSpec_ReadsTheFileAtTheRef()
    {
        var fs = Fs().Add(W("docs/arch.mmd"), DiffB);
        var git = new CliFakeGitRunner(Work);
        git.Files["main:docs/arch.mmd"] = DiffA;
        var (code, output, err) = await Run(Env(fs, git), "diff", "git:main:docs/arch.mmd", "docs/arch.mmd", "--fail-on-change");
        Assert.True(code == 1, err);
        Assert.Contains("git:main:docs/arch.mmd", output);
        Assert.Contains(git.Calls, c => c.Contains("show") && c.Last() == "main:docs/arch.mmd");
        Assert.DoesNotContain(git.Calls, c => c.Any(a => a is "fetch" or "pull" or "push"));
    }

    [Fact]
    public async Task Diff_GitRefWithFileOption()
    {
        var fs = Fs().Add(W("docs/arch.mmd"), DiffA);
        var git = new CliFakeGitRunner(Work);
        git.Files["0123456789abcdef0123456789abcdef01234567:docs/arch.mmd"] = DiffA;
        var (code, _, err) = await Run(Env(fs, git), "diff", "git:0123456789abcdef0123456789abcdef01234567", "docs/arch.mmd", "--file", "docs/arch.mmd", "--fail-on-change");
        Assert.True(code == 0, err);
    }

    [Theory]
    [InlineData("git:-evil:docs/arch.mmd", "invalid git ref")]
    [InlineData("git:main..x:docs/arch.mmd", "invalid git ref")]
    [InlineData("git:main", "needs a path")]
    public async Task Diff_BadGitSpecs_AreUsageErrors(string spec, string message)
    {
        var fs = Fs().Add(W("docs/arch.mmd"), DiffA);
        var (code, _, err) = await Run(Env(fs, new CliFakeGitRunner(Work)), "diff", spec, "docs/arch.mmd");
        Assert.Equal(2, code);
        Assert.Contains(message, err);
    }

    [Fact]
    public async Task Diff_GitMissing_IsExitTwo()
    {
        var fs = Fs().Add(W("docs/arch.mmd"), DiffA);
        var (code, _, err) = await Run(Env(fs, git: null), "diff", "git:main:docs/arch.mmd", "docs/arch.mmd");
        Assert.Equal(2, code);
        Assert.Contains("git not found", err);
    }

    [Fact]
    public async Task Diff_NotARepository_IsExitTwo()
    {
        var fs = Fs().Add(W("docs/arch.mmd"), DiffA);
        var (code, _, err) = await Run(Env(fs, new CliFakeGitRunner(Work) { NotARepository = true }), "diff", "git:main:docs/arch.mmd", "docs/arch.mmd");
        Assert.Equal(2, code);
        Assert.Contains("Not a git repository", err);
    }

    [Fact]
    public async Task Diff_FileMissingAtRef_IsExitTwo()
    {
        var fs = Fs().Add(W("docs/arch.mmd"), DiffA);
        var (code, _, err) = await Run(Env(fs, new CliFakeGitRunner(Work)), "diff", "git:main:docs/arch.mmd", "docs/arch.mmd");
        Assert.Equal(2, code);
        Assert.Contains("not found at main", err);
    }

    [Theory]
    [InlineData("docs/a.md", null, null, "docs/a.md")]
    [InlineData("git:main:docs/a.md", null, "main", "docs/a.md")]
    [InlineData("git:v2.1.0", "docs/a.md", "v2.1.0", "docs/a.md")]
    public void Diff_SpecParsing(string raw, string? file, string? gitRef, string path)
    {
        Assert.True(DiffCommand.TryParseSpec(raw, file, out var spec, out var error), error);
        Assert.Equal(gitRef, spec!.GitRef);
        Assert.Equal(path, spec.Path);
    }

    // ---------- workspace-check / batch-export (temp folder on disk) ----------

    private string WriteWorkspace(bool broken)
    {
        var root = TempWorkspace();
        File.WriteAllText(Path.Combine(root, "index.md"), "# Index\n\nSee [payments](payments.mmd)." + (broken ? " And [gone](missing.md)." : string.Empty) + "\n");
        File.WriteAllText(Path.Combine(root, "payments.mmd"), "flowchart TD\n  %% @id checkout-flow\n  Cart[Cart] --> Pay[Pay]\n");
        return root;
    }

    private CliEnvironment DiskEnv(string cwd, Dictionary<string, string>? vars = null) => new()
    {
        FileSystem = PhysicalCliFileSystem.Instance,
        CurrentDirectory = cwd,
        BaseDirectory = TempToolWithMermaid(),
        GetEnvironmentVariable = k => vars != null && vars.TryGetValue(k, out var v) ? v : null,
        ProcessRunner = new FakeProcessRunner(),
        Clock = new FixedTimeProvider(),
        Platform = CliPlatform.Linux,
        TempDirectory = Path.GetTempPath()
    };

    [Fact]
    public async Task WorkspaceCheck_BrokenLink_IsExitOne_WithLink001()
    {
        var root = WriteWorkspace(broken: true);
        var (code, output, err) = await Run(DiskEnv(root), "workspace-check", ".");
        Assert.Equal(1, code);
        Assert.Matches(@"index\.md:3:\d+: error LINK001 ", output);
        Assert.Contains("1 broken", err);
    }

    [Fact]
    public async Task WorkspaceCheck_CleanWorkspace_IsExitZero_AndJsonHasTheGraphSummary()
    {
        var root = WriteWorkspace(broken: false);
        var (code, output, _) = await Run(DiskEnv(root), "workspace-check", ".", "--format", "json");
        Assert.Equal(0, code);
        var json = JsonDocument.Parse(output).RootElement;
        Assert.Equal("workspace-check", json.GetProperty("command").GetString());
        Assert.Equal(2, json.GetProperty("graph").GetProperty("documents").GetInt32());
        Assert.Equal(0, json.GetProperty("findings").GetArrayLength());
    }

    [Fact]
    public async Task WorkspaceCheck_Sarif_ListsLinkRules()
    {
        var root = WriteWorkspace(broken: true);
        var (_, output, _) = await Run(DiskEnv(root), "workspace-check", ".", "--format", "sarif");
        var rules = JsonDocument.Parse(output).RootElement.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver").GetProperty("rules")
            .EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToList();
        Assert.Contains("LINK001", rules);
        Assert.Contains("LINK005", rules);
    }

    [Fact]
    public async Task WorkspaceCheck_NotAFolder_IsExitTwo() => Assert.Equal(2, (await Run(DiskEnv(TempWorkspace()), "workspace-check", "nope")).Code);

    [Fact]
    public async Task BatchExport_HtmlAndMd_WorkWithoutABrowser()
    {
        var root = WriteWorkspace(broken: true);
        var output = Path.Combine(TempWorkspace(), "site");
        var (code, _, err) = await Run(DiskEnv(root, new() { ["PATH"] = "/nowhere" }), "batch-export", ".", "--formats", "html,md", "--output", output);
        Assert.True(code == 0, err);
        Assert.True(File.Exists(Path.Combine(output, "INDEX.md")));
        Assert.True(File.Exists(Path.Combine(output, "index.html")));
        Assert.True(File.Exists(Path.Combine(output, "export-report.json")));
        Assert.True(File.Exists(Path.Combine(output, "assets", "mermaid.min.js")));
        Assert.Contains("broken link", err);
    }

    [Fact]
    public async Task BatchExport_SvgWithRendererNone_IsExitTwo_AndWritesNothing()
    {
        var root = WriteWorkspace(broken: false);
        var output = Path.Combine(TempWorkspace(), "site");
        var (code, _, err) = await Run(DiskEnv(root), "batch-export", ".", "--formats", "svg", "--renderer", "none", "--output", output);
        Assert.Equal(2, code);
        Assert.Contains("--renderer none", err);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task BatchExport_PngWithoutAnyBrowser_IsExitTwo()
    {
        var root = WriteWorkspace(broken: false);
        var (code, _, err) = await Run(DiskEnv(root, new() { ["PATH"] = "/nowhere" }), "batch-export", ".", "--formats", "png", "--output", Path.Combine(TempWorkspace(), "o"));
        Assert.Equal(2, code);
        Assert.Contains("headless Chrome or Edge", err);
    }

    [Fact]
    public void BatchExport_FormatNames()
    {
        Assert.Equal(WorkspaceExportFormats.HtmlBundle | WorkspaceExportFormats.MarkdownIndex, BatchExportCommand.ParseFormats(new[] { "html", "md" }));
        Assert.Equal(WorkspaceExportFormats.Svg | WorkspaceExportFormats.Png | WorkspaceExportFormats.Pptx, BatchExportCommand.ParseFormats(new[] { "svg", "png", "pptx" }));
    }

    // ---------- file system helpers ----------

    [Fact]
    public void InMemoryFileSystem_NormalizesPaths_AndEnumeratesForTheExplorer()
    {
        var fs = new InMemoryCliFileSystem().Add("/ws/a.md", "# A").Add("/ws/sub/b.mmd", "flowchart LR\n A-->B");
        Assert.True(fs.FileExists(Path.GetFullPath("/ws/a.md")));
        Assert.True(fs.DirectoryExists("/ws/sub"));
        Assert.Equal("# A", fs.ReadAllText("/ws/a.md"));
        Assert.Null(fs.ReadAllText("/ws/a.md", maxBytes: 1));
        var entries = fs.AsCodebaseFileSource().Enumerate(Path.GetFullPath("/ws"), (_, _) => true, 10, CancellationToken.None).Select(e => e.RelativePath).ToList();
        Assert.Equal(new[] { "a.md", "sub", "sub/b.mmd" }, entries);
    }

    [Fact]
    public void PhysicalFileSystem_WritesAtomically_WithoutTempLeftovers()
    {
        var dir = TempWorkspace();
        var path = Path.Combine(dir, "deep", "out.txt");
        PhysicalCliFileSystem.Instance.WriteAllText(path, "one");
        PhysicalCliFileSystem.Instance.WriteAllText(path, "two");
        Assert.Equal("two", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void ConfigLookup_StopsAtTheGitRoot()
    {
        var fs = new InMemoryCliFileSystem()
            .Add("/r/.mermaidlint.json", "{}")
            .Add("/r/repo/.git/HEAD", "ref: refs/heads/main")
            .Add("/r/repo/docs/a.md", "# A");
        Assert.Null(CliLintConfigResolver.FindConfigFile(fs, Path.GetFullPath("/r/repo/docs"), null));
        fs.Add("/r/repo/.mermaidlint.json", "{}");
        Assert.Equal(Path.Combine(Path.GetFullPath("/r/repo"), ".mermaidlint.json"), CliLintConfigResolver.FindConfigFile(fs, Path.GetFullPath("/r/repo/docs"), null));
    }

    [Fact]
    public void ConfigLookup_StopsAtTheScannedFolder()
    {
        var fs = new InMemoryCliFileSystem().Add("/s/.mermaidlint.json", "{}").Add("/s/docs/a.md", "# A");
        Assert.Null(CliLintConfigResolver.FindConfigFile(fs, Path.GetFullPath("/s/docs"), Path.GetFullPath("/s/docs")));
        Assert.NotNull(CliLintConfigResolver.FindConfigFile(fs, Path.GetFullPath("/s/docs"), null));
    }

    [Fact]
    public void DisplayPaths_AreRelativeWithForwardSlashes()
    {
        Assert.Equal("docs/a.md", CliFileSystem.ToDisplayPath(Path.Combine(Work, "docs", "a.md"), Work));
        Assert.True(CliFileSystem.IsUnder(Path.Combine(Work, "x"), Work));
        Assert.False(CliFileSystem.IsUnder(Work + "-other", Work));
    }
}
