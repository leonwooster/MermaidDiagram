using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>PrDiffReportBuilder (§3.5.6): escaping, fences, anchors, truncation, JSON schema and drift layout.</summary>
public class PrDiffReportBuilderTests
{
    private const string BaseHash = "3f2a9c1aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly PrDiffReportOptions Options = new() { ToolVersion = "9.9.9" };

    private const string Before = "flowchart TD\n  Pay[Pay] --> Legacy[Legacy gateway]";
    private const string After = "flowchart TD\n  Pay[Pay 3DS] --> Fraud[Fraud check]\n  Fraud --> Notify";

    private static PrDiagramChange Change(int index, string before, string after, string title = "Checkout flow") =>
        new(index, title, "flowchart", MermaidDiagramDiffService.Compare(before, after), before, after, 10 + index);

    private static PrDiffReport RefReport(IReadOnlyList<PrFileChange> files, int withoutChanges = 0, IReadOnlyList<string>? errors = null, string? headRef = null)
    {
        var diagrams = files.SelectMany(f => f.Diagrams).Select(d => d.Diff.Summary).ToList();
        var totals = new PrDiffTotals(files.Count, diagrams.Count, diagrams.Sum(s => s.AddedNodes), diagrams.Sum(s => s.RemovedNodes),
            diagrams.Sum(s => s.ModifiedNodes), diagrams.Sum(s => s.AddedEdges), diagrams.Sum(s => s.RemovedEdges), diagrams.Sum(s => s.ModifiedEdges),
            0, errors?.Count ?? 0);
        return new PrDiffReport(PrDiffMode.RefDiff, "/repo", "main", BaseHash, headRef, headRef == null ? null : new string('b', 40),
            files, Array.Empty<DriftCheckResult>(), totals, Array.Empty<string>(), false, Now)
        {
            FilesWithoutDiagramChanges = withoutChanges,
            Errors = errors ?? Array.Empty<string>()
        };
    }

    private static PrDiffReport SampleReport() => RefReport(new[]
    {
        new PrFileChange("docs/architecture.md", null, PrFileStatus.Modified, new[] { Change(1, Before, After) }, 1),
        new PrFileChange("flows/login.mmd", null, PrFileStatus.Added,
            new[] { new PrDiagramChange(0, "Diagram 1", "sequence", MermaidDiagramDiffService.Compare(null, "sequenceDiagram\n  A->>B: hi"), null, "sequenceDiagram\n  A->>B: hi", 1) }, 0)
    }, withoutChanges: 4);

    #region Escaping helpers

    [Theory]
    [InlineData("a|b", "a\\|b")]
    [InlineData("line1\nline2", "line1 line2")]
    [InlineData("<script>", "&lt;script&gt;")]
    [InlineData("a & b", "a &amp; b")]
    [InlineData("@octocat", "&#64;octocat")]
    [InlineData("team @org/devs", "team &#64;org/devs")]
    [InlineData("fixes #123", "fixes #&#8203;123")]
    [InlineData("C# code", "C# code")]
    [InlineData("**bold** [link](x)", "\\*\\*bold\\*\\* \\[link\\](x)")]
    [InlineData("`tick`", "\\`tick\\`")]
    [InlineData(null, "")]
    public void EscapeTableCell(string? input, string expected) => Assert.Equal(expected, PrDiffReportBuilder.EscapeTableCell(input));

    [Fact]
    public void EscapeText_DropsControlCharacters() => Assert.Equal("ab", PrDiffReportBuilder.EscapeText("a\u0007b"));

    [Theory]
    [InlineData("short", 80, "short")]
    [InlineData("abcdefghij", 5, "abcd…")]
    [InlineData("  padded  ", 80, "padded")]
    public void CapLabel(string input, int max, string expected) => Assert.Equal(expected, PrDiffReportBuilder.CapLabel(input, max));

    [Fact]
    public void CapLabel_DefaultIs80Characters()
    {
        var capped = PrDiffReportBuilder.CapLabel(new string('x', 200));
        Assert.Equal(80, capped.Length);
        Assert.EndsWith("…", capped);
    }

    [Theory]
    [InlineData("plain", "`plain`")]
    [InlineData("a`b", "``a`b``")]
    [InlineData("a``b`", "``` a``b` ```")]
    [InlineData("", "` `")]
    public void CodeSpan_FenceIsLongerThanAnyRun(string input, string expected) => Assert.Equal(expected, PrDiffReportBuilder.CodeSpan(input));

    [Fact]
    public void CodeSpan_InTable_EscapesPipes() => Assert.Equal("`a\\|b`", PrDiffReportBuilder.CodeSpan("a|b", inTable: true));

    [Fact]
    public void MermaidFence_CannotBeBrokenOut()
    {
        var code = "flowchart TD\n  A[\"````\"] --> B\n```\n# injected";
        var fenced = PrDiffReportBuilder.MermaidFence(code);
        Assert.StartsWith("`````mermaid\n", fenced);
        Assert.EndsWith("\n`````", fenced);
        Assert.Equal("```mermaid\nflowchart TD\n```", PrDiffReportBuilder.MermaidFence("flowchart TD"));
    }

    [Theory]
    [InlineData("docs/architecture.md", 1, "d-docs-architecture-md-2")]
    [InlineData("flows/login.mmd", 0, "d-flows-login-mmd-1")]
    [InlineData("My Docs/Ärger <x>.md", 0, "d-my-docs-rger-x-md-1")]
    [InlineData("", 0, "d-file-1")]
    [InlineData("\"><script>", 2, "d-script-3")]
    public void Anchor_IsRestrictedToSafeCharacters(string path, int index, string expected)
    {
        var anchor = PrDiffReportBuilder.Anchor(path, index);
        Assert.Equal(expected, anchor);
        Assert.Matches("^[a-z0-9-]+$", anchor);
    }

    [Fact]
    public void SvgFileName_IsGenerated() =>
        Assert.Equal("diagrams/docs-architecture-md-d2-after.svg", PrDiffReportBuilder.SvgFileName("docs/architecture.md", 1, PrDiffSide.After));

    #endregion

    #region Markdown

    [Fact]
    public void Markdown_HasMarkerHeadingSummaryAndTable()
    {
        var md = PrDiffReportBuilder.BuildMarkdown(SampleReport(), Options);
        Assert.StartsWith("<!-- mermaid-diagram-pr-diff v1 -->\n## 🧜 Mermaid diagram changes\n", md);
        Assert.Contains("**base** `main` (`3f2a9c1`) → **head** working tree · **2 files** · **2 diagrams changed**", md);
        Assert.Contains("| File | Diagram | Type | Nodes | Edges | |", md);
        Assert.Contains("| `docs/architecture.md` | 2 · Checkout flow | flowchart | 🟢 +2 · 🔴 −1 · 🟡 ~1 | 🟢 +2 / 🔴 −1 | [details](#d-docs-architecture-md-2) |", md);
        Assert.Contains("| `flows/login.mmd` (added) | 1 | sequence |", md);
        Assert.Contains("_4 files changed without diagram changes._ · _Generated by MermaidDiagram 9.9.9_", md);
    }

    [Fact]
    public void Markdown_HeadRef_IsShownWithItsHash()
    {
        var md = PrDiffReportBuilder.BuildMarkdown(RefReport(Array.Empty<PrFileChange>(), headRef: "feature/x"), Options);
        Assert.Contains("**head** `feature/x` (`bbbbbbb`)", md);
        Assert.Contains("_No diagram changes._", md);
    }

    [Fact]
    public void Markdown_Details_ListElementsAndHighlightedSources()
    {
        var md = PrDiffReportBuilder.BuildMarkdown(SampleReport(), Options);
        Assert.Contains("<details id=\"d-docs-architecture-md-2\"><summary><b>docs/architecture.md</b> · Diagram 2 · Checkout flow</summary>", md);
        Assert.Contains("- 🟢 **Added nodes:** `Fraud` (Fraud check), `Notify`", md);
        Assert.Contains("- 🔴 **Removed nodes:** `Legacy` (Legacy gateway)", md);
        Assert.Contains("- 🟡 **Modified nodes:** `Pay`: label \"Pay\" → \"Pay 3DS\"", md);
        Assert.Contains("- 🟢 **Added edges:** `Pay → Fraud`, `Fraud → Notify`", md);
        Assert.Contains("**Before** (removed elements highlighted)", md);
        Assert.Contains("**After** (added and modified elements highlighted)", md);
        Assert.Contains("class Fraud,Notify mddAdded", md);
        Assert.Contains("class Legacy mddRemoved", md);
        Assert.Contains("</details>", md);
    }

    [Fact]
    public void Markdown_AddedDiagram_HasNoBeforeBlock()
    {
        var md = PrDiffReportBuilder.BuildMarkdown(SampleReport(), Options);
        var login = md[md.IndexOf("<details id=\"d-flows-login-mmd-1\"", StringComparison.Ordinal)..];
        login = login[..login.IndexOf("</details>", StringComparison.Ordinal)];
        Assert.DoesNotContain("**Before**", login);
        Assert.Contains("**After**", login);
    }

    [Fact]
    public void Markdown_LabelsCannotMentionOrAutolink()
    {
        var before = "flowchart TD\n  A[Start]";
        var after = "flowchart TD\n  A[Start] --> B[\"ping @octocat about #42 <b>|x|</b>\"]";
        var report = RefReport(new[] { new PrFileChange("a.md", null, PrFileStatus.Modified, new[] { Change(0, before, after, "@team #7") }, 0) });
        var md = PrDiffReportBuilder.BuildMarkdown(report, Options);
        var outsideFences = string.Join("\n", md.Split('\n').Where(l => !l.StartsWith("  ", StringComparison.Ordinal) && !l.StartsWith("flowchart", StringComparison.Ordinal)));
        Assert.DoesNotContain("@octocat", outsideFences);
        Assert.DoesNotContain("@team", outsideFences);
        Assert.DoesNotContain(" #42", outsideFences);
        Assert.DoesNotContain("<b>|x|", outsideFences);
        Assert.Contains("&lt;b&gt;", outsideFences);
        Assert.Contains("&#64;octocat", md);
        Assert.Contains("#&#8203;42", md);
    }

    [Fact]
    public void Markdown_PathsWithPipes_DoNotBreakTheTable()
    {
        var report = RefReport(new[] { new PrFileChange("a|b.md", null, PrFileStatus.Modified, new[] { Change(0, Before, After) }, 0) });
        var row = PrDiffReportBuilder.BuildMarkdown(report, Options).Split('\n').First(l => l.StartsWith("| `a", StringComparison.Ordinal));
        Assert.Contains("`a\\|b.md`", row);
        Assert.Equal(7, row.Replace("\\|", "").Count(c => c == '|'));
    }

    [Fact]
    public void Markdown_SvgImages_OnlyWhenProvided_AndOnlySafePaths()
    {
        var svg = new Dictionary<string, string>
        {
            [PrDiffReportBuilder.SvgKey("docs/architecture.md", 1, PrDiffSide.After)] = PrDiffReportBuilder.SvgFileName("docs/architecture.md", 1, PrDiffSide.After),
            [PrDiffReportBuilder.SvgKey("docs/architecture.md", 1, PrDiffSide.Before)] = "../../etc/passwd",
            [PrDiffReportBuilder.SvgKey("flows/login.mmd", 0, PrDiffSide.After)] = "javascript:alert(1)"
        };
        var md = PrDiffReportBuilder.BuildMarkdown(SampleReport(), Options with { SvgPaths = svg });
        Assert.Contains("![Diagram 2 after](diagrams/docs-architecture-md-d2-after.svg)", md);
        Assert.DoesNotContain("passwd", md);
        Assert.DoesNotContain("javascript:", md);
        Assert.DoesNotContain("![", PrDiffReportBuilder.BuildMarkdown(SampleReport(), Options));
    }

    [Fact]
    public void Markdown_ErrorsWarningsAndNotes_AreShown()
    {
        var report = RefReport(Array.Empty<PrFileChange>(), errors: new[] { "Couldn't resolve --base 'x' to a commit." }) with
        {
            Warnings = new[] { "Couldn't read big.md; skipped." }
        };
        report = report with { Notes = new[] { "a note" } };
        var md = PrDiffReportBuilder.BuildMarkdown(report, Options);
        Assert.Contains("> ⚠️ **Error:** Couldn't resolve --base 'x' to a commit.", md);
        Assert.Contains("- ⚠️ Couldn't read big.md; skipped.", md);
        Assert.Contains("- ℹ️ a note", md);
        Assert.Contains("_No diagram changes could be computed._", md);
    }

    [Fact]
    public void Markdown_NonStructural_ShowsTextCounts()
    {
        var diff = MermaidDiagramDiffService.Compare("pie\n  \"a\" : 1", "pie\n  \"a\" : 2");
        var report = RefReport(new[] { new PrFileChange("p.mmd", null, PrFileStatus.Modified, new[] { new PrDiagramChange(0, "Diagram 1", "pie", diff, "pie\n  \"a\" : 1", "pie\n  \"a\" : 2", 1) }, 0) });
        var md = PrDiffReportBuilder.BuildMarkdown(report, Options);
        Assert.Contains("| pie | — | text: 🟢 +1 / 🔴 −1 lines |", md);
        Assert.Contains("aren't compared structurally", md);
    }

    [Fact]
    public void Markdown_MoreThan30Diagrams_OnlyFirst30GetDetails()
    {
        var files = Enumerable.Range(0, 35).Select(i => new PrFileChange($"f{i:00}.mmd", null, PrFileStatus.Modified, new[] { Change(0, Before, After, "Diagram 1") }, 0)).ToList();
        var md = PrDiffReportBuilder.BuildMarkdown(RefReport(files), Options with { MaxChars = 1_000_000 });
        Assert.Equal(30, md.Split("<details id=").Length - 1);
        Assert.Equal(35, md.Split('\n').Count(l => l.StartsWith("| `f", StringComparison.Ordinal)));
        Assert.Contains("_Details are shown for the first 30 of 35 changed diagrams._", md);
    }

    [Fact]
    public void Markdown_OverMaxChars_DropsMermaidBlocksFirst()
    {
        var full = PrDiffReportBuilder.BuildMarkdown(SampleReport(), Options);
        var md = PrDiffReportBuilder.BuildMarkdown(SampleReport(), Options with { MaxChars = full.Length - 1 });
        Assert.True(md.Length < full.Length);
        Assert.DoesNotContain("```mermaid", md);
        Assert.Contains("**Added nodes:**", md);
        Assert.Contains("Mermaid sources omitted", md);
    }

    [Fact]
    public void Markdown_StillTooLong_DropsListsThenDetails()
    {
        var files = Enumerable.Range(0, 20).Select(i => new PrFileChange($"docs/f{i:00}.md", null, PrFileStatus.Modified, new[] { Change(0, Before, After) }, 0)).ToList();
        var report = RefReport(files);
        var md = PrDiffReportBuilder.BuildMarkdown(report, Options with { MaxChars = 4_000 });
        Assert.True(md.Length <= 4_000, md.Length.ToString());
        Assert.DoesNotContain("**Added nodes:**", md);
        Assert.Matches(@"_Report truncated \(\d+ more diagrams?\)\. Use --format json for the full data\._", md);
        Assert.EndsWith("_Generated by MermaidDiagram 9.9.9_\n", md);
    }

    [Fact]
    public void Markdown_DefaultMaxChars_Is60000_AndRespected()
    {
        Assert.Equal(60_000, new PrDiffReportOptions().MaxChars);
        var big = "flowchart TD\n" + string.Join("\n", Enumerable.Range(0, 400).Select(i => $"  N{i}[Label number {i}] --> N{i + 1}"));
        var files = Enumerable.Range(0, 40).Select(i => new PrFileChange($"docs/f{i:00}.md", null, PrFileStatus.Added,
            new[] { new PrDiagramChange(0, "Big", "flowchart", MermaidDiagramDiffService.Compare(null, big), null, big, 1) }, 0)).ToList();
        var md = PrDiffReportBuilder.BuildMarkdown(RefReport(files), Options);
        Assert.True(md.Length <= 60_000, md.Length.ToString());
    }

    [Fact]
    public void Markdown_DefaultToolVersion_ComesFromTheApp()
    {
        var md = PrDiffReportBuilder.BuildMarkdown(SampleReport());
        Assert.Contains("_Generated by MermaidDiagram " + AppUpdateService.GetInstalledVersion() + "_", md);
    }

    #endregion

    #region Drift layout

    private static PrDiffReport DriftReport()
    {
        var committed = "classDiagram\n  class Customer\n";
        var generated = "classDiagram\n  class Customer\n  class Order\n";
        var textDiff = MarkdownDiffService.ComputeDiff(committed, generated, "Committed", "Generated");
        var checks = new[]
        {
            new DriftCheckResult("docs/a.md", 3, 0, "../src", CodebaseDiagramMode.ClassDiagram, DriftStatus.Clean, null, null, null),
            new DriftCheckResult("docs/b.md", 7, 1, "../api", CodebaseDiagramMode.DependencyGraph, DriftStatus.Drift,
                MermaidDiagramDiffService.Compare(committed, generated), textDiff, "The committed diagram differs."),
            new DriftCheckResult("docs/c.md", 2, 0, "../../x", CodebaseDiagramMode.Auto, DriftStatus.Error, null, null, "Drift source is outside the repository")
        };
        return new PrDiffReport(PrDiffMode.DriftCheck, "/repo", null, null, null, null, Array.Empty<PrFileChange>(), checks,
            new PrDiffTotals(1, 1, 1, 0, 0, 0, 0, 0, 1, 1), Array.Empty<string>(), false, Now);
    }

    [Fact]
    public void DriftMarkdown_HasHeadingRowsAndDiffDetails()
    {
        var md = PrDiffReportBuilder.BuildMarkdown(DriftReport(), Options);
        Assert.Contains("## 🧜 Diagram drift check", md);
        Assert.Contains("**3 checks** · ✅ 1 clean · ❌ 1 drift · ⚠️ 1 error", md);
        Assert.Contains("| Status | File | Diagram | Source | Mode | Summary |", md);
        Assert.Contains("| ✅ Clean | `docs/a.md`:3 | 1 | `../src` | class | Up to date |", md);
        Assert.Contains("| ❌ Drift | `docs/b.md`:7 | 2 | `../api` | dependency |", md);
        Assert.Contains("[details](#d-docs-b-md-2)", md);
        Assert.Contains("| ⚠️ Error | `docs/c.md`:2 | 1 | `../../x` | auto | Drift source is outside the repository", md);
        Assert.Contains("```diff\n--- Committed\n+++ Generated\n", md);
        Assert.Contains("+  class Order", md);
        Assert.DoesNotContain("Mermaid diagram changes", md);
    }

    [Fact]
    public void DriftJson_HasDriftEntries_AndExitCode()
    {
        using var doc = JsonDocument.Parse(PrDiffReportBuilder.BuildJson(DriftReport(), Options));
        var root = doc.RootElement;
        Assert.Equal("driftCheck", root.GetProperty("mode").GetString());
        var drift = root.GetProperty("drift");
        Assert.Equal(3, drift.GetArrayLength());
        Assert.Equal("clean", drift[0].GetProperty("status").GetString());
        Assert.Equal("drift", drift[1].GetProperty("status").GetString());
        Assert.Equal("dependency", drift[1].GetProperty("mode").GetString());
        Assert.Equal(1, drift[1].GetProperty("index").GetInt32());
        Assert.Contains("+  class Order", drift[1].GetProperty("canonicalDiff").GetString());
        Assert.Equal(JsonValueKind.Null, drift[0].GetProperty("summary").ValueKind);
        Assert.Equal(1, root.GetProperty("exitCode").GetInt32());
    }

    #endregion

    #region JSON

    [Fact]
    public void Json_MatchesTheSchemaSample()
    {
        var svg = new Dictionary<string, string> { [PrDiffReportBuilder.SvgKey("docs/architecture.md", 1, PrDiffSide.After)] = "diagrams/docs-architecture-md-d2-after.svg" };
        var json = PrDiffReportBuilder.BuildJson(SampleReport(), Options with { SvgPaths = svg });
        Assert.Contains("\n  \"schemaVersion\": 1", json);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("MermaidDiagram", root.GetProperty("tool").GetString());
        Assert.Equal("9.9.9", root.GetProperty("toolVersion").GetString());
        Assert.Equal("refDiff", root.GetProperty("mode").GetString());
        Assert.Equal("main", root.GetProperty("base").GetProperty("ref").GetString());
        Assert.Equal(BaseHash, root.GetProperty("base").GetProperty("hash").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("head").GetProperty("ref").ValueKind);
        Assert.True(root.GetProperty("head").GetProperty("workingTree").GetBoolean());
        Assert.Equal(2, root.GetProperty("totals").GetProperty("filesChanged").GetInt32());
        Assert.Equal(2, root.GetProperty("totals").GetProperty("diagramsChanged").GetInt32());

        var file = root.GetProperty("files")[0];
        Assert.Equal("docs/architecture.md", file.GetProperty("path").GetString());
        Assert.Equal(JsonValueKind.Null, file.GetProperty("oldPath").ValueKind);
        Assert.Equal("modified", file.GetProperty("status").GetString());
        var diagram = file.GetProperty("diagrams")[0];
        Assert.Equal(1, diagram.GetProperty("index").GetInt32());
        Assert.Equal("Checkout flow", diagram.GetProperty("title").GetString());
        Assert.Equal("flowchart", diagram.GetProperty("type").GetString());
        Assert.True(diagram.GetProperty("structural").GetBoolean());
        Assert.Equal(11, diagram.GetProperty("line").GetInt32());
        Assert.Equal(2, diagram.GetProperty("summary").GetProperty("addedNodes").GetInt32());
        var fraud = diagram.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("id").GetString() == "Fraud");
        Assert.Equal("added", fraud.GetProperty("change").GetString());
        Assert.Equal("Fraud check", fraud.GetProperty("label").GetString());
        var edge = diagram.GetProperty("edges").EnumerateArray().First(e => e.GetProperty("to").GetString() == "Fraud");
        Assert.Equal("Pay", edge.GetProperty("from").GetString());
        Assert.Equal(0, edge.GetProperty("occurrence").GetInt32());
        Assert.Equal(JsonValueKind.Null, diagram.GetProperty("svg").GetProperty("before").ValueKind);
        Assert.Equal("diagrams/docs-architecture-md-d2-after.svg", diagram.GetProperty("svg").GetProperty("after").GetString());

        Assert.Equal(0, root.GetProperty("drift").GetArrayLength());
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(0, root.GetProperty("exitCode").GetInt32());
        Assert.Equal("2027-01-01T00:00:00Z", root.GetProperty("generatedAt").GetString());
    }

    [Fact]
    public void Json_PropertiesAreCamelCase_AndUnchangedElementsOmitted()
    {
        using var doc = JsonDocument.Parse(PrDiffReportBuilder.BuildJson(SampleReport(), Options));
        void Walk(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    Assert.True(char.IsLower(property.Name[0]), property.Name);
                    Walk(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Walk(item);
            }
        }
        Walk(doc.RootElement);
        var nodes = doc.RootElement.GetProperty("files")[0].GetProperty("diagrams")[0].GetProperty("nodes");
        Assert.DoesNotContain(nodes.EnumerateArray(), n => n.GetProperty("change").GetString() == "unchanged");
    }

    [Fact]
    public void Json_ExitCode_FollowsFailOnDrift()
    {
        using var doc = JsonDocument.Parse(PrDiffReportBuilder.BuildJson(SampleReport(), Options with { FailOnDrift = true }));
        Assert.Equal(2, doc.RootElement.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void Json_DoesNotIncludeTheLocalRepositoryPath() =>
        Assert.DoesNotContain("/repo\"", PrDiffReportBuilder.BuildJson(SampleReport(), Options));

    [Fact]
    public void Json_EscapesHostileStrings()
    {
        var report = RefReport(new[] { new PrFileChange("a\"</script>.md", null, PrFileStatus.Modified, new[] { Change(0, Before, After, "x\"y") }, 0) });
        var json = PrDiffReportBuilder.BuildJson(report, Options);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("a\"</script>.md", doc.RootElement.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.DoesNotContain("</script>", json);
    }

    #endregion
}
