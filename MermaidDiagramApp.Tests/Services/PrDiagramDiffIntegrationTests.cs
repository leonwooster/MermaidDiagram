using System.Diagnostics;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// PrDiagramDiffService against a real temporary git repository (ProcessGitCommandRunner and the
/// physical generator source). Every test returns early (a no-op pass) when git isn't installed,
/// like GitDiagramHistoryIntegrationTests.
/// </summary>
public sealed class PrDiagramDiffIntegrationTests : IDisposable
{
    private const string Fence = "```";
    private const string FlowV1 = "flowchart TD\n  A[Start] --> B[Pay]\n";
    private const string FlowV2 = "flowchart TD\n  A[Start] --> B[Pay 3DS]\n  B --> F[Fraud]\n";

    private readonly string _root;
    private string _repo;

    public PrDiagramDiffIntegrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid().ToString("N"));
        _repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(_repo);
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort
        }
    }

    private static string Md(string heading, string code) => $"# Doc\n\n## {heading}\n\n{Fence}mermaid\n{code}{Fence}\n";

    private PrDiagramDiffService Service() => new(new ProcessGitCommandRunner(), new CodebaseMermaidGeneratorService());

    private Task<PrDiffReport> RefDiff(string baseRef, string? headRef = null, string? path = null) =>
        Service().RunAsync(new PrDiffRequest(PrDiffMode.RefDiff, path ?? _repo, baseRef, headRef, null, CodebaseDiagramMode.Auto, null));

    private void Write(string relative, string text)
    {
        var full = Path.Combine(_repo, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    [Fact]
    public async Task WorkingTree_ModifiedAndUntrackedFiles()
    {
        if (!InitRepository()) return;
        Write("docs/a.md", Md("Checkout", FlowV1));
        Write("docs/prose.md", "# Prose\n");
        Commit("base");
        Run("branch", "base-branch");

        Write("docs/a.md", Md("Checkout", FlowV2));
        Write("docs/prose.md", "# Prose, edited\n");
        Write("docs/my new flow.mmd", "sequenceDiagram\n  A->>B: hi\n");

        var report = await RefDiff("base-branch");
        Assert.Empty(report.Errors);
        Assert.True(GitRefValidator.IsResolvedHash(report.BaseHash));
        Assert.Equal(new[] { "docs/a.md", "docs/my new flow.mmd" }, report.Files.Select(f => f.Path));
        Assert.Equal(PrFileStatus.Modified, report.Files[0].Status);
        Assert.Equal(PrFileStatus.Added, report.Files[1].Status);
        Assert.Equal(1, report.FilesWithoutDiagramChanges);
        Assert.Equal("Checkout", report.Files[0].Diagrams[0].Title);
        Assert.Equal(0, PrDiagramDiffService.GetExitCode(report, failOnDrift: false));
        Assert.Equal(2, PrDiagramDiffService.GetExitCode(report, failOnDrift: true));

        var markdown = PrDiffReportBuilder.BuildMarkdown(report);
        Assert.Contains("[details](#d-docs-a-md-1)", markdown);
    }

    [Fact]
    public async Task RefToRef_AndRename_AreRead_FromGit()
    {
        if (!InitRepository()) return;
        var big = "flowchart TD\n" + string.Concat(Enumerable.Range(0, 20).Select(i => $"  N{i}[Step {i}] --> N{i + 1}\n"));
        var bigV2 = big + "  N20 --> Done[Done]\n";
        Write("old/flow.mmd", big);
        Commit("one");
        Assert.Equal(0, Run("mv", "old/flow.mmd", "new-flow.mmd").ExitCode);
        Write("new-flow.mmd", bigV2);
        Commit("two");
        // Uncommitted noise must not matter for ref → ref
        Write("new-flow.mmd", "flowchart TD\n  Z --> Y\n");

        var report = await RefDiff("HEAD~1", "HEAD");
        Assert.Empty(report.Errors);
        var file = Assert.Single(report.Files);
        Assert.Equal(PrFileStatus.Renamed, file.Status);
        Assert.Equal("new-flow.mmd", file.Path);
        Assert.Equal("old/flow.mmd", file.OldPath);
        Assert.Equal(bigV2.TrimEnd('\n'), file.Diagrams[0].AfterCode!.TrimEnd('\n'));
        Assert.Equal(1, file.Diagrams[0].Diff.Summary.AddedNodes);
        Assert.NotEqual(report.BaseHash, report.HeadHash);
    }

    [Fact]
    public async Task UnknownAndOptionLikeRefs_AreErrors_AndWriteNothing()
    {
        if (!InitRepository()) return;
        Write("a.mmd", FlowV1);
        Commit("one");

        var unknown = await RefDiff("does-not-exist");
        Assert.Contains(unknown.Errors, e => e.Contains("Couldn't resolve --base"));
        Assert.Equal(1, PrDiagramDiffService.GetExitCode(unknown, false));

        var injected = await RefDiff("--output=pwned");
        Assert.Contains(injected.Errors, e => e.Contains("not a valid git ref"));
        Assert.Empty(Directory.EnumerateFiles(_root, "pwned*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task OutsideRepository_IsAnError()
    {
        if (!IsGitAvailable()) return;
        var plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);
        if (RunIn(plain, "rev-parse", "--show-toplevel").ExitCode == 0) return; // temp folder inside a repo on this machine
        var report = await RefDiff("main", path: plain);
        Assert.Contains(report.Errors, e => e.Contains("not inside a git repository"));
    }

    [Fact]
    public async Task DriftMarker_CleanThenDrift_WithTheRealGenerator()
    {
        if (!InitRepository()) return;
        Write("src/Customer.cs", "namespace Shop;\npublic class Customer { public string Name { get; set; } }\n");
        Write("src/Order.cs", "namespace Shop;\npublic class Order { public Customer Customer { get; set; } }\n");
        var generated = await new CodebaseMermaidGeneratorService().GenerateAsync(
            new CodebaseGenerationOptions(Path.Combine(_repo, "src")) { Mode = CodebaseDiagramMode.ClassDiagram });
        Assert.True(generated.Success, generated.ErrorMessage);
        Write("docs/arch.md", "# Arch\n\n<!-- mermaid-drift: source=../src mode=class -->\n" + Fence + "mermaid\n" + generated.MermaidSource + "\n" + Fence + "\n");
        Commit("docs");

        var clean = await Service().RunAsync(new PrDiffRequest(PrDiffMode.DriftCheck, _repo, null, null, null, CodebaseDiagramMode.Auto, null));
        Assert.Empty(clean.Errors);
        Assert.Equal(DriftStatus.Clean, Assert.Single(clean.DriftChecks).Status);
        Assert.Equal(0, PrDiagramDiffService.GetExitCode(clean, false));

        Write("src/Address.cs", "namespace Shop;\npublic class Address { public string Street { get; set; } }\n");
        var drift = await Service().RunAsync(new PrDiffRequest(PrDiffMode.DriftCheck, Path.Combine(_repo, "docs", "arch.md"), null, null, null, CodebaseDiagramMode.Auto, null));
        var check = Assert.Single(drift.DriftChecks);
        Assert.Equal(DriftStatus.Drift, check.Status);
        Assert.Equal("Address", Assert.Single(check.Diff!.Nodes, n => n.Kind == DiagramChangeKind.Added).Id);
        Assert.Equal(2, PrDiagramDiffService.GetExitCode(drift, false));
        Assert.Contains("## 🧜 Diagram drift check", PrDiffReportBuilder.BuildMarkdown(drift));
    }

    [Fact]
    public async Task DriftMarker_MissingSourceFolder_IsAnError()
    {
        if (!InitRepository()) return;
        Write("docs/arch.md", "<!-- mermaid-drift: source=../nowhere mode=class -->\n" + Fence + "mermaid\nclassDiagram\n  class c1[\"A\"]\n" + Fence + "\n");
        var report = await Service().RunAsync(new PrDiffRequest(PrDiffMode.DriftCheck, Path.Combine(_repo, "docs", "arch.md"), null, null, null, CodebaseDiagramMode.Auto, null));
        var check = Assert.Single(report.DriftChecks);
        Assert.Equal(DriftStatus.Error, check.Status);
        Assert.Equal(1, PrDiagramDiffService.GetExitCode(report, false));
    }

    [Fact]
    public async Task FolderScope_LimitsTheDiff()
    {
        if (!InitRepository()) return;
        Write("docs/a.mmd", FlowV1);
        Write("other/b.mmd", FlowV1);
        Commit("one");
        Write("docs/a.mmd", FlowV2);
        Write("other/b.mmd", FlowV2);

        var report = await RefDiff("HEAD", path: Path.Combine(_repo, "docs"));
        Assert.Equal("docs/a.mmd", Assert.Single(report.Files).Path);
    }

    #region Helpers

    private bool InitRepository()
    {
        if (!IsGitAvailable()) return false;
        if (Run("init", "-q").ExitCode != 0) return false;
        Run("config", "user.email", "ada@example.com");
        Run("config", "user.name", "Ada Lovelace");
        Run("config", "core.autocrlf", "false");
        Run("config", "commit.gpgsign", "false");
        var top = Run("rev-parse", "--show-toplevel");
        if (top.ExitCode != 0) return false;
        _repo = Path.GetFullPath(top.Output.Trim());
        return true;
    }

    private void Commit(string message)
    {
        Run("add", "-A");
        var result = Run("commit", "-q", "-m", message);
        Assert.True(result.ExitCode == 0, result.Output);
    }

    private (int ExitCode, string Output) Run(params string[] args) => RunIn(_repo, args);

    private static bool? _gitAvailable;

    private static bool IsGitAvailable()
    {
        if (_gitAvailable is { } known) return known;
        try
        {
            _gitAvailable = RunIn(Path.GetTempPath(), "--version").ExitCode == 0;
        }
        catch
        {
            _gitAvailable = false;
        }
        return _gitAvailable.Value;
    }

    private static (int ExitCode, string Output) RunIn(string workingDirectory, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + stderr.Result);
    }

    #endregion
}
