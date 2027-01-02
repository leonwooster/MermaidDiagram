using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class LintEngineTests
{
    [Fact]
    public void CleanDiagram_IsHealthA100()
    {
        var result = new LintEngine().LintDocument("clean.mmd", "flowchart TD\n  A[Start] --> B[Work]\n  B --> C[Done]", false, LintEffectiveConfig.Default);
        var d = Assert.Single(result.Diagrams);
        Assert.Empty(d.Issues);
        Assert.Equal(100, d.Health!.Score);
        Assert.Equal('A', result.Health!.Grade);
        Assert.False(result.Ignored);
        Assert.Equal(new LintGraphMetrics(3, 2, 0, 0, 1, 0, 1, 1, 0, false), d.Metrics);
    }

    [Fact]
    public void UnsupportedTypes_AreNotAnalyzed()
    {
        var result = new LintEngine().LintDocument("m.mmd", "mindmap\n  root\n    a", false, LintEffectiveConfig.Default);
        var d = Assert.Single(result.Diagrams);
        Assert.Equal("mindmap", d.DiagramType);
        Assert.Null(d.Health);
        Assert.False(d.IsAnalyzed);
        Assert.Empty(d.Issues);
        Assert.Null(result.Health);
    }

    [Fact]
    public void DiagramTypesConfig_LimitsAnalysis()
    {
        var cfg = LintEffectiveConfig.Default with { DiagramTypes = new[] { "sequence" } };
        var d = new LintEngine().LintDocument("f.mmd", "flowchart\n  A --> B\n  C", false, cfg).Diagrams[0];
        Assert.Null(d.Health);
    }

    [Fact]
    public void IgnoredPaths_ReturnAnIgnoredResult()
    {
        var cfg = LintEffectiveConfig.Default with { Ignore = new[] { "docs/legacy/**" } };
        var result = new LintEngine().LintDocument("docs\\legacy\\a.md", "```mermaid\nflowchart\n  A\n```", true, cfg);
        Assert.True(result.Ignored);
        Assert.Empty(result.Diagrams);
        Assert.Equal("docs/legacy/a.md", result.RelativePath);
    }

    [Fact]
    public void DocumentHealth_IsNodeWeighted()
    {
        var big = "flowchart TD\n" + string.Join("\n", Enumerable.Range(1, 9).Select(i => $"  N{i} --> N{i + 1}"));
        const string bad = "flowchart\n  A --> B\n  B --> A\n  C\n  D";
        var md = $"```mermaid\n{big}\n```\n\n```mermaid\n{bad}\n```\n";
        var result = new LintEngine().LintDocument("doc.md", md, true, LintEffectiveConfig.Default);
        var s1 = result.Diagrams[0].Health!.Score;
        var s2 = result.Diagrams[1].Health!.Score;
        var expected = (int)System.Math.Round((s1 * 10.0 + s2 * 4.0) / 14.0, MidpointRounding.AwayFromZero);
        Assert.Equal(100, s1);
        Assert.True(s2 < 90);
        Assert.Equal(expected, result.Health!.Score);
    }

    [Fact]
    public void ConfigDiagnostics_AreCarriedOnTheDocument()
    {
        var cfg = LintConfigLoader.Load("{\"rules\":{\"NOPE001\":\"error\"}}", "c.json").Config;
        var result = new LintEngine().LintDocument("a.mmd", "flowchart TD\n A-->B", false, cfg);
        Assert.Equal("CFG003", Assert.Single(result.ConfigDiagnostics).Code);
    }

    [Fact]
    public void Fingerprints_SurviveLineMoves_AndDifferPerElement()
    {
        var engine = new LintEngine();
        var a = engine.LintDocument("a.mmd", "flowchart TD\n  A --> B\n  C\n  D", false, LintEffectiveConfig.Default).Diagrams[0].Issues.Where(i => i.RuleId == "ARCH002").ToList();
        var b = engine.LintDocument("a.mmd", "flowchart TD\n\n\n  A --> B\n  D\n  C", false, LintEffectiveConfig.Default).Diagrams[0].Issues.Where(i => i.RuleId == "ARCH002").ToList();
        Assert.Equal(a.Select(i => i.Fingerprint).OrderBy(x => x), b.Select(i => i.Fingerprint).OrderBy(x => x));
        Assert.NotEqual(a[0].Fingerprint, a[1].Fingerprint);
        Assert.Matches("^[0-9a-f]{16}$", a[0].Fingerprint);
        Assert.NotEqual(a[0].Fingerprint, engine.LintDocument("b.mmd", "flowchart TD\n  A --> B\n  C\n  D", false, LintEffectiveConfig.Default).Diagrams[0].Issues.First(i => i.RuleId == "ARCH002").Fingerprint);
    }

    [Fact]
    public void Issues_AreSortedByLineThenRule()
    {
        var issues = new LintEngine().LintDocument("a.mmd", "flowchart\n  A --> B\n  C\n  D[Pay] --> E[pay]", false, LintEffectiveConfig.Default).Diagrams[0].Issues;
        Assert.Equal(issues.OrderBy(i => i.Line).ThenBy(i => i.Column).Select(i => i.Line), issues.Select(i => i.Line));
    }

    [Fact]
    public void Metrics_CountCyclesComponentsFanAndNesting()
    {
        const string text = "flowchart TD\n  subgraph G\n    subgraph H\n      A\n    end\n  end\n  A --> B\n  B --> A\n  B --> C\n  B --> D\n  X --> Y";
        var m = new LintEngine().LintDocument("a.mmd", text, false, LintEffectiveConfig.Default).Diagrams[0].Metrics;
        Assert.Equal(6, m.Nodes);
        Assert.Equal(5, m.Edges);
        Assert.Equal(2, m.Subgraphs);
        Assert.Equal(2, m.MaxDepth);
        Assert.Equal(2, m.Components);
        Assert.Equal(1, m.Cycles);
        Assert.Equal(3, m.MaxFanOut);
        Assert.False(m.CrossingsFromLayout);
    }

    [Fact]
    public void Layouts_AreUsedForCrossings()
    {
        var layout = new LintLayoutHint(new Dictionary<string, LintRect>(), new[]
        {
            new LintEdgePolyline("A", "B", 0, new[] { (0.0, 0.0), (10.0, 10.0) }),
            new LintEdgePolyline("C", "D", 0, new[] { (0.0, 10.0), (10.0, 0.0) })
        });
        var m = new LintEngine().LintDocument("a.mmd", "flowchart TD\n  A --> B\n  C --> D", false, LintEffectiveConfig.Default,
            new Dictionary<int, LintLayoutHint> { [1] = layout }).Diagrams[0].Metrics;
        Assert.True(m.CrossingsFromLayout);
        Assert.Equal(1, m.EstimatedCrossings);
    }

    [Fact]
    public void AllFiveTypes_AreAnalyzed()
    {
        var engine = new LintEngine();
        foreach (var text in new[]
                 {
                     "flowchart TD\n  A --> B", "sequenceDiagram\n  A->>B: hi", "classDiagram\n  A --> B",
                     "erDiagram\n  A ||--o{ B : has", "stateDiagram-v2\n  [*] --> A"
                 })
        {
            Assert.NotNull(engine.LintDocument("x.mmd", text, false, LintEffectiveConfig.Default).Diagrams[0].Health);
        }
    }

    [Fact]
    public void LintWorkspace_AggregatesSupportedFiles_InPathOrder()
    {
        var files = new Dictionary<string, string>
        {
            ["b.md"] = "```mermaid\nflowchart TD\n  A --> B\n```",
            ["a.mmd"] = "flowchart TD\n  A --> B\n  C",
            ["notes.txt"] = "flowchart TD\n  X",
            ["gone.md"] = null!
        };
        var results = new LintEngine().LintWorkspace(files.Keys, p => files[p], _ => LintEffectiveConfig.Default);
        Assert.Equal(new[] { "a.mmd", "b.md" }, results.Select(r => r.RelativePath));
        Assert.Contains(results[0].Diagrams[0].Issues, i => i.RuleId == "ARCH002");
    }

    [Fact]
    public void Cancellation_IsHonoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => new LintEngine().LintDocument("a.mmd", "flowchart TD\n A-->B", false, LintEffectiveConfig.Default, null, cts.Token));
    }

    [Fact]
    public void FiveHundredNodeFlowchart_LintsWellUnderTwoSeconds()
    {
        var rnd = new Random(42);
        var lines = new List<string> { "flowchart TD" };
        for (var i = 1; i < 500; i++) lines.Add($"  N{rnd.Next(i)} --> N{i}");
        for (var i = 0; i < 200; i++) lines.Add($"  N{rnd.Next(500)} --> N{rnd.Next(500)}");
        var text = string.Join("\n", lines);
        var engine = new LintEngine();
        engine.LintDocument("warm.mmd", "flowchart TD\n A-->B", false, LintEffectiveConfig.Default);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = engine.LintDocument("big.mmd", text, false, LintEffectiveConfig.Default);
        sw.Stop();
        Assert.Equal(500, result.Diagrams[0].Metrics.Nodes);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void CustomRuleList_IsRespected()
    {
        var engine = new LintEngine(new ILintRule[] { new OrphanNodeRule() });
        var issues = engine.LintDocument("a.mmd", "flowchart\n  A --> A\n  C", false, LintEffectiveConfig.Default).Diagrams[0].Issues;
        Assert.All(issues, i => Assert.Equal("ARCH002", i.RuleId));
    }
}
