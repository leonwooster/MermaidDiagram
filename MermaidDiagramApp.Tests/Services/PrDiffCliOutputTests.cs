using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>PrDiffCliOutput: the file layout, SVG plan, path guard and stderr lines of the --diff-pr runner (App.CliPrDiff.cs).</summary>
public class PrDiffCliOutputTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly PrDiffReportOptions Options = new() { ToolVersion = "9.9.9" };

    private const string Before = "flowchart TD\n  Pay[Pay] --> Legacy[Legacy gateway]";
    private const string After = "flowchart TD\n  Pay[Pay 3DS] --> Fraud[Fraud check]\n  Fraud --> Notify";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-prdiff-cli-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    private static PrDiffReport RefReport(IReadOnlyList<PrFileChange> files, IReadOnlyList<string>? errors = null, IReadOnlyList<string>? warnings = null, bool truncated = false)
    {
        var diagrams = files.SelectMany(f => f.Diagrams).Select(d => d.Diff.Summary).ToList();
        var totals = new PrDiffTotals(files.Count, diagrams.Count, diagrams.Sum(s => s.AddedNodes), diagrams.Sum(s => s.RemovedNodes),
            diagrams.Sum(s => s.ModifiedNodes), diagrams.Sum(s => s.AddedEdges), diagrams.Sum(s => s.RemovedEdges), diagrams.Sum(s => s.ModifiedEdges),
            0, errors?.Count ?? 0);
        return new PrDiffReport(PrDiffMode.RefDiff, "/repo", "main", new string('a', 40), null, null,
            files, Array.Empty<DriftCheckResult>(), totals, warnings ?? Array.Empty<string>(), truncated, Now)
        {
            Errors = errors ?? Array.Empty<string>()
        };
    }

    private static PrDiffReport SampleReport() => RefReport(new[]
    {
        new PrFileChange("docs/architecture.md", null, PrFileStatus.Modified,
            new[] { new PrDiagramChange(1, "Checkout", "flowchart", MermaidDiagramDiffService.Compare(Before, After), Before, After, 12) }, 0),
        new PrFileChange("flows/login.mmd", null, PrFileStatus.Added,
            new[] { new PrDiagramChange(0, "Diagram 1", "sequence", MermaidDiagramDiffService.Compare(null, "sequenceDiagram\n  A->>B: hi"), null, "sequenceDiagram\n  A->>B: hi", 1) }, 0)
    });

    private static PrDiffReport DriftReport(params DriftCheckResult[] checks)
    {
        var drift = checks.Count(c => c.Status == DriftStatus.Drift);
        var errors = checks.Count(c => c.Status == DriftStatus.Error);
        return new PrDiffReport(PrDiffMode.DriftCheck, "/repo", null, null, null, null, Array.Empty<PrFileChange>(), checks,
            new PrDiffTotals(drift, drift, 0, 0, 0, 0, 0, 0, drift, errors), Array.Empty<string>(), false, Now);
    }

    // ---------- Report file name and content ----------

    [Theory]
    [InlineData(PrDiffFormat.Markdown, "pr-diagram-diff.md")]
    [InlineData(PrDiffFormat.Json, "pr-diagram-diff.json")]
    public void ReportFileName_MatchesFormat(PrDiffFormat format, string expected)
    {
        Assert.Equal(expected, PrDiffCliOutput.ReportFileName(format));
    }

    [Fact]
    public void BuildReport_Markdown_IsTheBuilderMarkdown()
    {
        var report = SampleReport();
        var text = PrDiffCliOutput.BuildReport(report, PrDiffFormat.Markdown, Options);
        Assert.Equal(PrDiffReportBuilder.BuildMarkdown(report, Options), text);
        Assert.StartsWith(PrDiffReportBuilder.MarkerComment, text);
    }

    [Fact]
    public void BuildReport_Json_IsTheBuilderJson()
    {
        var report = SampleReport();
        var text = PrDiffCliOutput.BuildReport(report, PrDiffFormat.Json, Options);
        Assert.Equal(PrDiffReportBuilder.BuildJson(report, Options), text);
        using var doc = System.Text.Json.JsonDocument.Parse(text);
        Assert.Equal(System.Text.Json.JsonValueKind.Object, doc.RootElement.ValueKind);
    }

    // ---------- SVG plan ----------

    [Fact]
    public void PlanSvgJobs_OneJobPerExistingSide()
    {
        var jobs = PrDiffCliOutput.PlanSvgJobs(SampleReport());

        // Modified flowchart: before + after; added sequence: after only
        Assert.Equal(3, jobs.Count);
        Assert.Contains(jobs, j => j.RelativePath == PrDiffReportBuilder.SvgFileName("docs/architecture.md", 1, PrDiffSide.Before));
        Assert.Contains(jobs, j => j.RelativePath == PrDiffReportBuilder.SvgFileName("docs/architecture.md", 1, PrDiffSide.After));
        Assert.Contains(jobs, j => j.RelativePath == PrDiffReportBuilder.SvgFileName("flows/login.mmd", 0, PrDiffSide.After));
        Assert.DoesNotContain(jobs, j => j.RelativePath == PrDiffReportBuilder.SvgFileName("flows/login.mmd", 0, PrDiffSide.Before));
    }

    [Fact]
    public void PlanSvgJobs_KeysMatchTheReportBuilder()
    {
        var job = PrDiffCliOutput.PlanSvgJobs(SampleReport()).First();
        Assert.Equal(PrDiffReportBuilder.SvgKey("docs/architecture.md", 1, PrDiffSide.Before), job.Key);
    }

    [Fact]
    public void PlanSvgJobs_UsesHighlightedSource()
    {
        var report = SampleReport();
        var diagram = report.Files[0].Diagrams[0];
        var after = PrDiffCliOutput.PlanSvgJobs(report).Single(j => j.Key == PrDiffReportBuilder.SvgKey("docs/architecture.md", 1, PrDiffSide.After));
        Assert.Equal(PrDiffHighlightBuilder.Build(After, diagram.Diff, PrDiffSide.After), after.Code);
    }

    [Fact]
    public void PlanSvgJobs_RelativePathsStayInTheDiagramsFolder()
    {
        foreach (var job in PrDiffCliOutput.PlanSvgJobs(SampleReport()))
        {
            Assert.StartsWith(PrDiffReportBuilder.DiagramsFolderName + "/", job.RelativePath);
            Assert.EndsWith(".svg", job.RelativePath);
            Assert.DoesNotContain("..", job.RelativePath);
        }
    }

    [Fact]
    public void PlanSvgJobs_DriftReport_HasNoJobs()
    {
        var report = DriftReport(new DriftCheckResult("docs/a.md", 3, 0, "../src", CodebaseDiagramMode.ClassDiagram, DriftStatus.Clean, null, null, null));
        Assert.Empty(PrDiffCliOutput.PlanSvgJobs(report));
    }

    [Fact]
    public void PlanSvgJobs_NullReport_IsEmpty()
    {
        Assert.Empty(PrDiffCliOutput.PlanSvgJobs(null!));
    }

    // ---------- Path guard and writes ----------

    [Theory]
    [InlineData("pr-diagram-diff.md")]
    [InlineData("diagrams/docs-a-md-d1-after.svg")]
    [InlineData("diagrams\\docs-a-md-d1-before.svg")]
    public void ResolveInsideOutput_AcceptsRelativePathsInside(string relative)
    {
        var full = PrDiffCliOutput.ResolveInsideOutput(_root, relative);
        Assert.NotNull(full);
        Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, full);
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData("diagrams/../../escape.svg")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/x.svg")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(".")]
    public void ResolveInsideOutput_RejectsPathsOutside(string relative)
    {
        Assert.Null(PrDiffCliOutput.ResolveInsideOutput(_root, relative));
    }

    [Fact]
    public void ResolveInsideOutput_EmptyOutputDir_IsNull()
    {
        Assert.Null(PrDiffCliOutput.ResolveInsideOutput("", "pr-diagram-diff.md"));
    }

    [Fact]
    public void WriteReport_CreatesTheFolder_AndWritesUtf8WithoutBom()
    {
        var output = Path.Combine(_root, "nested", "out");
        var text = PrDiffReportBuilder.MarkerComment + "\n## 🧜 Mermaid diagram changes\n";

        var written = PrDiffCliOutput.WriteReport(output, PrDiffFormat.Markdown, text);

        Assert.Equal(Path.Combine(Path.GetFullPath(output), "pr-diagram-diff.md"), written);
        var bytes = File.ReadAllBytes(written);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no UTF-8 BOM");
        Assert.Equal(text, Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void WriteReport_Json_UsesTheJsonFileName()
    {
        var written = PrDiffCliOutput.WriteReport(_root, PrDiffFormat.Json, "{}");
        Assert.Equal("pr-diagram-diff.json", Path.GetFileName(written));
        Assert.Equal("{}", File.ReadAllText(written));
    }

    [Fact]
    public void WriteReport_OverwritesAnExistingReport()
    {
        PrDiffCliOutput.WriteReport(_root, PrDiffFormat.Markdown, "old");
        var written = PrDiffCliOutput.WriteReport(_root, PrDiffFormat.Markdown, "new");
        Assert.Equal("new", File.ReadAllText(written));
    }

    [Fact]
    public void WriteFile_CreatesTheDiagramsSubfolder()
    {
        var relative = PrDiffReportBuilder.SvgFileName("docs/a.md", 0, PrDiffSide.After);
        var written = PrDiffCliOutput.WriteFile(_root, relative, "<svg/>");
        Assert.True(File.Exists(written));
        Assert.Equal(PrDiffReportBuilder.DiagramsFolderName, Path.GetFileName(Path.GetDirectoryName(written)));
    }

    [Fact]
    public void WriteFile_OutsideTheOutputFolder_Throws_AndWritesNothing()
    {
        Directory.CreateDirectory(_root);
        var output = Path.Combine(_root, "out");
        Assert.Throws<InvalidOperationException>(() => PrDiffCliOutput.WriteFile(output, "../escape.svg", "<svg/>"));
        Assert.False(File.Exists(Path.Combine(_root, "escape.svg")));
    }

    // ---------- stderr lines ----------

    [Fact]
    public void DescribeProblems_ListsErrorsThenWarnings()
    {
        var report = RefReport(Array.Empty<PrFileChange>(), errors: new[] { "'nope' is not a known ref." }, warnings: new[] { "big.md is too large" }, truncated: true);

        var lines = PrDiffCliOutput.DescribeProblems(report);

        Assert.Equal("error: 'nope' is not a known ref.", lines[0]);
        Assert.Equal("warning: big.md is too large", lines[1]);
        Assert.Contains(lines, l => l.StartsWith("warning:") && l.Contains("truncated"));
    }

    [Fact]
    public void DescribeProblems_IncludesDriftItemErrors_WithFileAndLine()
    {
        var report = DriftReport(
            new DriftCheckResult("docs/c.md", 2, 0, "../../x", CodebaseDiagramMode.Auto, DriftStatus.Error, null, null, "Drift source is outside the repository"),
            new DriftCheckResult("docs/a.md", 3, 0, "../src", CodebaseDiagramMode.ClassDiagram, DriftStatus.Clean, null, null, null));

        var lines = PrDiffCliOutput.DescribeProblems(report);

        Assert.Single(lines);
        Assert.Equal("error: docs/c.md:2: Drift source is outside the repository", lines[0]);
    }

    [Fact]
    public void DescribeProblems_CleanReport_IsEmpty()
    {
        Assert.Empty(PrDiffCliOutput.DescribeProblems(SampleReport()));
    }

    [Fact]
    public void FormatSummary_RefDiff_CountsDiagramsFilesAndExitCode()
    {
        var report = SampleReport();
        var summary = PrDiffCliOutput.FormatSummary(report, PrDiagramDiffService.GetExitCode(report, failOnDrift: true));
        Assert.Equal("PR diagram diff: 2 diagrams changed in 2 files (exit code 2).", summary);
    }

    [Fact]
    public void FormatSummary_RefDiff_WithError_MentionsIt()
    {
        var report = RefReport(Array.Empty<PrFileChange>(), errors: new[] { "git is not installed" });
        Assert.Equal("PR diagram diff: 0 diagrams changed in 0 files, 1 error (exit code 1).", PrDiffCliOutput.FormatSummary(report, 1));
    }

    [Fact]
    public void FormatSummary_Drift_CountsCheckedDriftedAndErrors()
    {
        var report = DriftReport(
            new DriftCheckResult("docs/a.md", 3, 0, "../src", CodebaseDiagramMode.ClassDiagram, DriftStatus.Clean, null, null, null),
            new DriftCheckResult("docs/b.md", 7, 0, "../api", CodebaseDiagramMode.DependencyGraph, DriftStatus.Drift, null, null, "differs"));

        Assert.Equal("Drift check: 2 diagrams checked, 1 drifted, 0 errors (exit code 2).",
            PrDiffCliOutput.FormatSummary(report, PrDiagramDiffService.GetExitCode(report, failOnDrift: false)));
    }

    // ---------- Exit codes used by the runner (C8) ----------

    [Fact]
    public void ExitCodes_FollowThePrDiffContract()
    {
        var report = SampleReport();
        Assert.Equal(PrDiffExitCodes.Clean, PrDiagramDiffService.GetExitCode(report, failOnDrift: false));
        Assert.Equal(PrDiffExitCodes.Drift, PrDiagramDiffService.GetExitCode(report, failOnDrift: true));
        Assert.Equal(PrDiffExitCodes.Error, PrDiagramDiffService.GetExitCode(RefReport(Array.Empty<PrFileChange>(), errors: new[] { "x" }), failOnDrift: true));
    }
}
