using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 §4.2: positive/negative fixtures for every rule.</summary>
public class LintRulesTests
{
    internal static LintDocumentResult Lint(string text, LintEffectiveConfig? cfg = null, bool md = false) =>
        new LintEngine().LintDocument(md ? "doc.md" : "d.mmd", text, md, cfg ?? LintEffectiveConfig.Default);

    internal static List<LintIssue> Issues(string text, string ruleId, LintEffectiveConfig? cfg = null, bool md = false) =>
        Lint(text, cfg, md).Diagrams.SelectMany(d => d.Issues).Where(i => i.RuleId == ruleId).ToList();

    internal static LintEffectiveConfig Enable(string ruleId, LintSeverity severity = LintSeverity.Warn, IReadOnlyDictionary<string, object>? options = null, LintEffectiveConfig? baseCfg = null) =>
        (baseCfg ?? LintEffectiveConfig.Default) with
        {
            Rules = new Dictionary<string, LintRuleSetting> { [ruleId] = new(severity, options ?? new Dictionary<string, object>()) }
        };

    private static string Chain(string head, IEnumerable<string> lines) => head + "\n" + string.Join("\n", lines.Select(l => "  " + l));

    // ---------- ARCH001 ----------

    [Fact]
    public void Arch001_FlowchartCycle_ReportsMembersAndShortestPath()
    {
        var issues = Issues("flowchart TD\n  A --> B\n  B --> C\n  C --> A\n  C --> D", "ARCH001");
        var issue = Assert.Single(issues);
        Assert.Contains("A → B → C → A", issue.Message);
        Assert.Equal(new[] { "n:A", "n:B", "n:C" }, issue.Elements.Where(e => e.Kind == "node").Select(e => e.Key));
        Assert.Equal(2, issue.Line);
        Assert.Equal(LintSeverity.Warn, issue.Severity);
    }

    [Fact]
    public void Arch001_SelfLoop_IsACycle()
    {
        var issue = Assert.Single(Issues("flowchart TD\n  A --> A\n  A --> B", "ARCH001"));
        Assert.Contains("depends on itself", issue.Message);
    }

    [Fact]
    public void Arch001_ClassAndEr()
    {
        Assert.Single(Issues("classDiagram\n  A --> B\n  B --> A", "ARCH001"));
        Assert.Single(Issues("erDiagram\n  A ||--o{ B : has\n  B ||--o{ A : owns", "ARCH001"));
    }

    [Fact]
    public void Arch001_Dag_HasNoIssue() => Assert.Empty(Issues("flowchart TD\n  A --> B\n  A --> C\n  B --> D\n  C --> D", "ARCH001"));

    [Fact]
    public void Arch001_State_OnlyWithIncludeState()
    {
        const string state = "stateDiagram-v2\n  [*] --> A\n  A --> B\n  B --> A";
        Assert.Empty(Issues(state, "ARCH001"));
        var cfg = Enable("ARCH001", LintSeverity.Warn, new Dictionary<string, object> { ["includeState"] = true });
        Assert.Single(Issues(state, "ARCH001", cfg));
    }

    [Fact]
    public void Arch001_TwoSeparateCycles_AreTwoIssues() =>
        Assert.Equal(2, Issues("flowchart TD\n  A --> B\n  B --> A\n  C --> D\n  D --> C", "ARCH001").Count);

    // ---------- ARCH002 ----------

    [Fact]
    public void Arch002_Orphan()
    {
        var issue = Assert.Single(Issues("flowchart TD\n  A --> B\n  C[Lonely]", "ARCH002"));
        Assert.Equal("n:C", issue.Elements[0].Key);
        Assert.Equal(3, issue.Line);
        Assert.Equal(3, issue.Column);
        Assert.Contains(LintAutoFixService.RemoveOrphans, issue.FixIds);
    }

    [Fact]
    public void Arch002_IgnoreElementsAndLegend()
    {
        var cfg = LintEffectiveConfig.Default with { IgnoreElements = new[] { "C" } };
        Assert.Empty(Issues("flowchart TD\n  A --> B\n  C", "ARCH002", cfg));
        Assert.Empty(Issues("flowchart TD\n  A --> B\n  subgraph Legend\n    K1[Service]\n  end", "ARCH002"));
    }

    [Fact]
    public void Arch002_State_IgnoresPseudoStates()
    {
        var issue = Assert.Single(Issues("stateDiagram-v2\n  [*] --> A\n  A --> [*]\n  B", "ARCH002"));
        Assert.Equal("st:B", issue.Elements[0].Key);
    }

    [Fact]
    public void Arch002_ClassAndEr()
    {
        Assert.Single(Issues("classDiagram\n  A --> B\n  class C", "ARCH002"));
        Assert.Single(Issues("erDiagram\n  A ||--o{ B : has\n  C {\n    string id PK\n  }", "ARCH002"));
    }

    // ---------- ARCH003 ----------

    [Fact]
    public void Arch003_TwoGroups()
    {
        var issue = Assert.Single(Issues("flowchart TD\n  A --> B\n  C --> D", "ARCH003"));
        Assert.Equal(LintSeverity.Info, issue.Severity);
        Assert.Contains("2 disconnected groups", issue.Message);
    }

    [Fact]
    public void Arch003_OneGroupPlusOrphan_IsNotReported() => Assert.Empty(Issues("flowchart TD\n  A --> B\n  C", "ARCH003"));

    // ---------- ARCH004 ----------

    private static string Dense(int n) =>
        "flowchart TD\n  subgraph Big[Big group]\n" + string.Join("\n", Enumerable.Range(1, n).Select(i => $"    N{i}")) + "\n  end\n  X --> N1";

    [Fact]
    public void Arch004_DenseSubgraph()
    {
        var issue = Assert.Single(Issues(Dense(13), "ARCH004"));
        Assert.Equal("s:Big", issue.Elements[0].Key);
        Assert.Contains("13 nodes (max 12)", issue.Message);
        Assert.Equal(new[] { LintAutoFixService.AnnotateDenseSubgraph, LintAutoFixService.SplitDenseSubgraph }, issue.FixIds);
        Assert.Empty(Issues(Dense(12), "ARCH004"));
    }

    [Fact]
    public void Arch004_RuleOptionOverridesTheThreshold()
    {
        var cfg = Enable("ARCH004", LintSeverity.Warn, new Dictionary<string, object> { ["maxNodesPerSubgraph"] = 15 });
        Assert.Empty(Issues(Dense(13), "ARCH004", cfg));
        var thresholds = LintEffectiveConfig.Default with { Thresholds = new Dictionary<string, int>(LintEffectiveConfig.DefaultThresholds) { ["maxNodesPerSubgraph"] = 5 } };
        Assert.Single(Issues(Dense(6), "ARCH004", thresholds));
    }

    [Fact]
    public void Arch004_StateComposite()
    {
        var text = "stateDiagram-v2\n  state Big {\n" + string.Join("\n", Enumerable.Range(1, 13).Select(i => $"    S{i} --> S{i + 1}")) + "\n  }";
        var issue = Assert.Single(Issues(text, "ARCH004"));
        Assert.Equal(new[] { LintAutoFixService.AnnotateDenseSubgraph }, issue.FixIds);
    }

    // ---------- ARCH005 / ARCH006 ----------

    [Fact]
    public void Arch005_FanOut_AndArch006_FanIn()
    {
        var fanOut = Chain("flowchart TD", Enumerable.Range(1, 7).Select(i => $"A --> B{i}"));
        Assert.Equal("n:A", Assert.Single(Issues(fanOut, "ARCH005")).Elements[0].Key);
        Assert.Empty(Issues(fanOut, "ARCH006"));
        var fanIn = Chain("flowchart TD", Enumerable.Range(1, 7).Select(i => $"B{i} --> A"));
        Assert.Single(Issues(fanIn, "ARCH006"));
        var six = Chain("flowchart TD", Enumerable.Range(1, 6).Select(i => $"A --> B{i}"));
        Assert.Empty(Issues(six, "ARCH005"));
    }

    [Fact]
    public void Arch005_CountsDistinctTargets()
    {
        var repeated = Chain("flowchart TD", Enumerable.Range(1, 10).Select(_ => "A --> B"));
        Assert.Empty(Issues(repeated, "ARCH005"));
    }

    [Fact]
    public void Arch005_Sequence()
    {
        var seq = Chain("sequenceDiagram", Enumerable.Range(1, 7).Select(i => $"A->>B{i}: call"));
        var issue = Assert.Single(Issues(seq, "ARCH005"));
        Assert.Equal("p:A", issue.Elements[0].Key);
    }

    // ---------- ARCH007 ----------

    [Fact]
    public void Arch007_CrossingHotspot()
    {
        var text = "flowchart TD\n  A1 & A2 & A3 & A4 --> B1 & B2 & B3";
        var issue = Assert.Single(Issues(text, "ARCH007"));
        Assert.StartsWith("≈18 edge crossings", issue.Message);
        Assert.Equal(5, issue.Elements.Count);
        Assert.All(issue.Elements, e => Assert.Equal("edge", e.Kind));
        Assert.Empty(Issues("flowchart TD\n  A1 & A2 --> B1 & B2 & B3", "ARCH007"));
    }

    // ---------- ARCH008 ----------

    [Fact]
    public void Arch008_Nesting()
    {
        const string four = "flowchart TD\n  subgraph L1\n  subgraph L2\n  subgraph L3\n  subgraph L4\n  A\n  end\n  end\n  end\n  end";
        var issue = Assert.Single(Issues(four, "ARCH008"));
        Assert.Equal("s:L4", issue.Elements[0].Key);
        const string three = "flowchart TD\n  subgraph L1\n  subgraph L2\n  subgraph L3\n  A\n  end\n  end\n  end";
        Assert.Empty(Issues(three, "ARCH008"));
    }

    [Fact]
    public void Arch008_SequenceBlocks()
    {
        const string seq = "sequenceDiagram\n  loop a\n  loop b\n  alt c\n  opt d\n  A->>B: x\n  end\n  end\n  end\n  end";
        Assert.Single(Issues(seq, "ARCH008"));
    }

    // ---------- ARCH009 ----------

    [Fact]
    public void Arch009_Oversized()
    {
        var cfg = LintEffectiveConfig.Default with { Thresholds = new Dictionary<string, int>(LintEffectiveConfig.DefaultThresholds) { ["maxNodes"] = 3 } };
        Assert.Single(Issues("flowchart TD\n  A --> B --> C --> D", "ARCH009", cfg));
        Assert.Empty(Issues("flowchart TD\n  A --> B --> C", "ARCH009", cfg));
    }

    // ---------- STYLE001 ----------

    [Fact]
    public void Style001_DuplicateLabels_CaseInsensitive()
    {
        var issue = Assert.Single(Issues("flowchart TD\n  A[Pay] --> B[ pay ]\n  B --> C[Other]", "STYLE001"));
        Assert.Equal(new[] { "n:A", "n:B" }, issue.Elements.Select(e => e.Key));
        Assert.Contains(LintAutoFixService.DedupeLabels, issue.FixIds);
        Assert.Empty(Issues("flowchart TD\n  A[Pay] --> B[Ship]", "STYLE001"));
    }

    // ---------- STYLE002 ----------

    [Fact]
    public void Style002_FlagsTheMinorityStyle()
    {
        var issue = Assert.Single(Issues("flowchart TD\n  userService --> orderService\n  orderService --> payService\n  payService --> cart_items", "STYLE002"));
        Assert.Equal("n:cart_items", issue.Elements[0].Key);
        Assert.Contains("camel", issue.Message);
    }

    [Fact]
    public void Style002_NoClearMajority_OrConfiguredStyle()
    {
        Assert.Empty(Issues("flowchart TD\n  userService --> order_service\n  PayService --> cart-items", "STYLE002"));
        var cfg = LintEffectiveConfig.Default with { IdCasing = "snake" };
        Assert.Equal(2, Issues("flowchart TD\n  userService --> order_service\n  PayService --> cart_items", "STYLE002", cfg).Count);
    }

    // ---------- STYLE003 ----------

    [Fact]
    public void Style003_Modes()
    {
        const string text = "flowchart TD\n  A{Ok?} --> B\n  A -->|no| C\n  B --> C";
        var issue = Assert.Single(Issues(text, "STYLE003"));
        Assert.Equal("e:A>B#0", issue.Elements[0].Key);
        Assert.Equal(2, Issues(text, "STYLE003", LintEffectiveConfig.Default with { RequireEdgeLabels = "all" }).Count);
        Assert.Empty(Issues(text, "STYLE003", LintEffectiveConfig.Default with { RequireEdgeLabels = "off" }));
    }

    [Fact]
    public void Style003_StateChoice()
    {
        const string text = "stateDiagram-v2\n  state check <<choice>>\n  [*] --> check\n  check --> A\n  check --> B : no";
        Assert.Single(Issues(text, "STYLE003"));
    }

    // ---------- STYLE004 ----------

    [Fact]
    public void Style004_MissingDirection()
    {
        var issue = Assert.Single(Issues("flowchart\n  A --> B", "STYLE004"));
        Assert.Equal(1, issue.Line);
        Assert.Contains(LintAutoFixService.AddDirection, issue.FixIds);
        Assert.Single(Issues("graph\n  A --> B", "STYLE004"));
        Assert.Empty(Issues("graph LR\n  A --> B", "STYLE004"));
        Assert.Empty(Issues("flowchart TB\n  A --> B", "STYLE004"));
    }

    [Fact]
    public void Style004_OtherTypes_OnlyWithAllTypes()
    {
        const string state = "stateDiagram-v2\n  [*] --> A";
        Assert.Empty(Issues(state, "STYLE004"));
        var cfg = Enable("STYLE004", LintSeverity.Info, new Dictionary<string, object> { ["allTypes"] = true });
        Assert.Single(Issues(state, "STYLE004", cfg));
        Assert.Empty(Issues("stateDiagram-v2\n  direction LR\n  [*] --> A", "STYLE004", cfg));
    }

    // ---------- STYLE005 ----------

    [Fact]
    public void Style005_LongLabels()
    {
        var longLabel = new string('x', 61);
        Assert.Single(Issues($"flowchart TD\n  A[{longLabel}] --> B", "STYLE005"));
        var split = new string('x', 40) + "<br/>" + new string('y', 40);
        Assert.Empty(Issues($"flowchart TD\n  A[\"{split}\"] --> B", "STYLE005"));
        var cfg = LintEffectiveConfig.Default with { Thresholds = new Dictionary<string, int>(LintEffectiveConfig.DefaultThresholds) { ["maxLabelLength"] = 5 } };
        Assert.Single(Issues("flowchart TD\n  A[Payments] --> B", "STYLE005", cfg));
    }

    // ---------- STYLE006 ----------

    [Fact]
    public void Style006_IsOffByDefault_AndFlagsGenericIdsWhenEnabled()
    {
        const string text = "flowchart TD\n  A[Payment service] --> node12[Orders]\n  node12 --> Ship";
        Assert.Empty(Issues(text, "STYLE006"));
        var issues = Issues(text, "STYLE006", Enable("STYLE006", LintSeverity.Info));
        Assert.Equal(new[] { "n:A", "n:node12" }, issues.Select(i => i.Elements[0].Key));
        Assert.True(GenericIdRule.IsGeneric("B1"));
        Assert.False(GenericIdRule.IsGeneric("Payments"));
    }

    // ---------- SEQ001 / SEQ002 ----------

    [Fact]
    public void Seq001_TooManyParticipants()
    {
        var text = Chain("sequenceDiagram", Enumerable.Range(1, 11).Select(i => $"participant P{i}"));
        Assert.Single(Issues(text, "SEQ001"));
        var ten = Chain("sequenceDiagram", Enumerable.Range(1, 10).Select(i => $"participant P{i}"));
        Assert.Empty(Issues(ten, "SEQ001"));
    }

    [Fact]
    public void Seq002_UnusedParticipant()
    {
        const string text = "sequenceDiagram\n  participant A\n  participant B\n  participant C\n  participant D\n  A->>B: hi\n  Note over D: used by a note";
        var issue = Assert.Single(Issues(text, "SEQ002"));
        Assert.Equal("p:C", issue.Elements[0].Key);
        Assert.Equal(4, issue.Line);
    }

    // ---------- CLS001 / ER001 ----------

    [Fact]
    public void Cls001_GodClass()
    {
        var members = string.Join("\n", Enumerable.Range(1, 16).Select(i => $"    +field{i} int"));
        Assert.Single(Issues($"classDiagram\n  class Big {{\n{members}\n  }}\n  Big --> Other", "CLS001"));
        var fifteen = string.Join("\n", Enumerable.Range(1, 15).Select(i => $"    +field{i} int"));
        Assert.Empty(Issues($"classDiagram\n  class Big {{\n{fifteen}\n  }}\n  Big --> Other", "CLS001"));
    }

    [Fact]
    public void Er001_EntityWithoutKey()
    {
        const string text = "erDiagram\n  CUSTOMER ||--o{ ORDER : places\n  CUSTOMER {\n    string name\n  }\n  ORDER {\n    int id PK\n  }";
        var issue = Assert.Single(Issues(text, "ER001"));
        Assert.Equal("t:CUSTOMER", issue.Elements[0].Key);
    }

    // ---------- suppressions ----------

    [Fact]
    public void Suppression_DisableNextLine()
    {
        const string text = "flowchart TD\n  A --> B\n  %% mermaidlint-disable-next-line ARCH002\n  C\n  D";
        Assert.Equal(new[] { "n:D" }, Issues(text, "ARCH002").Select(i => i.Elements[0].Key));
    }

    [Fact]
    public void Suppression_DisableEnableRange_AndAll()
    {
        const string text = "flowchart TD\n  A --> B\n  %% mermaidlint-disable ARCH002 STYLE003\n  C\n  %% mermaidlint-enable ARCH002\n  D";
        Assert.Equal(new[] { "n:D" }, Issues(text, "ARCH002").Select(i => i.Elements[0].Key));
        const string all = "flowchart TD\n  A --> B\n  %% mermaidlint-disable\n  C\n  %% mermaidlint-enable\n  D";
        Assert.Equal(new[] { "n:D" }, Issues(all, "ARCH002").Select(i => i.Elements[0].Key));
    }

    [Fact]
    public void Suppression_DisableFile()
    {
        var result = Lint("%% mermaidlint-disable-file\nflowchart\n  A --> B\n  C");
        Assert.Empty(result.Diagrams.SelectMany(d => d.Issues));
        Assert.Equal(100, result.Health!.Score);
        // not at the top: no effect
        Assert.NotEmpty(Lint("flowchart\n  A --> B\n  C\n  %% mermaidlint-disable-file").Diagrams.SelectMany(d => d.Issues));
    }

    [Fact]
    public void Suppression_UnknownId_IsLint000Info()
    {
        var issues = Lint("flowchart TD\n  %% mermaidlint-disable-next-line NOPE999\n  A --> B").Diagrams[0].Issues;
        var unknown = Assert.Single(issues, i => i.RuleId == "LINT000");
        Assert.Equal(LintSeverity.Info, unknown.Severity);
        Assert.Contains("NOPE999", unknown.Message);
        Assert.Equal(2, unknown.Line);
    }

    // ---------- severity and documents ----------

    [Fact]
    public void ConfiguredSeverity_IsApplied_AndOffSkipsTheRule()
    {
        const string text = "flowchart TD\n  A --> B\n  C";
        Assert.Equal(LintSeverity.Error, Issues(text, "ARCH002", Enable("ARCH002", LintSeverity.Error)).Single().Severity);
        Assert.Empty(Issues(text, "ARCH002", Enable("ARCH002", LintSeverity.Off)));
    }

    [Fact]
    public void Markdown_UsesDocumentLines_AndOneBasedDiagramIndexes()
    {
        const string md = "# Doc\n\n```mermaid\nflowchart TD\n  A --> B\n```\n\ntext\n\n```mermaid\nflowchart TD\n  X --> Y\n  Z\n```\n";
        var result = Lint(md, md: true);
        Assert.Equal(2, result.Diagrams.Count);
        var issue = Assert.Single(result.Diagrams[1].Issues, i => i.RuleId == "ARCH002");
        Assert.Equal(2, issue.DiagramIndex);
        Assert.Equal(13, issue.Line);
        Assert.Equal("doc.md", issue.RelativePath);
    }
}
