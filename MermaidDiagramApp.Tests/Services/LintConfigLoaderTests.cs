using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class LintConfigLoaderTests
{
    private const string SpecExample = """
{
  "$schema": "./mermaidlint.schema.json",
  "version": 1,
  "extends": "recommended",
  "diagramTypes": ["flowchart", "sequence", "class", "er", "state"],
  "rules": {
    "ARCH001": "error",
    "STYLE002": "off",
    "ARCH004": { "severity": "warn", "options": { "maxNodesPerSubgraph": 15 } },
    "LINK005": "error"
  },
  "thresholds": { "maxNodesPerSubgraph": 12, "maxFanIn": 6, "maxFanOut": 6, "maxCrossings": 8, "maxNesting": 3,
                  "maxLabelLength": 60, "maxNodes": 60, "maxEdges": 120, "maxParticipants": 10, "maxClassMembers": 15 },
  "naming": { "idCasing": "auto", "requireEdgeLabels": "decisions" },
  "ignore": ["docs/legacy/**", "**/*.generated.md"],
  "ignoreElements": ["Start", "End"],
  "health": { "weights": { "structure": 40, "complexity": 30, "readability": 30 }, "minScore": 0 },
  "failOn": "error"
}
""";

    [Fact]
    public void SpecExample_LoadsCleanly_AndApplies()
    {
        var result = LintConfigLoader.Load(SpecExample, "/repo/.mermaidlint.json");
        Assert.Empty(result.Diagnostics);
        var cfg = result.Config;
        Assert.Equal(LintSeverity.Error, cfg.SeverityFor("ARCH001"));
        Assert.Equal(LintSeverity.Off, cfg.SeverityFor("STYLE002"));
        Assert.Equal(LintSeverity.Warn, cfg.SeverityFor("ARCH004"));
        Assert.Equal(15, cfg.Threshold("maxNodesPerSubgraph", "ARCH004"));
        Assert.Equal(12, cfg.Threshold("maxNodesPerSubgraph"));
        Assert.Equal(LintSeverity.Error, cfg.SeverityFor("LINK005", LintSeverity.Warn));
        Assert.Equal(LintSeverity.Warn, cfg.SeverityFor("LINK006", LintSeverity.Warn));
        Assert.True(cfg.IsIgnored("docs/legacy/old.md"));
        Assert.True(cfg.IsIgnored("a/b.generated.md"));
        Assert.False(cfg.IsIgnored("docs/new.md"));
        Assert.True(cfg.IsIgnoredElement("Start"));
        Assert.Equal(LintSeverity.Error, cfg.FailOn);
        Assert.Equal("/repo/.mermaidlint.json", cfg.SourcePath);
    }

    [Fact]
    public void CommentsAndTrailingCommas_AreAccepted()
    {
        var result = LintConfigLoader.Load("{\n  // comment\n  \"version\": 1, /* block */\n  \"failOn\": \"never\",\n}", null);
        Assert.Empty(result.Diagnostics);
        Assert.Null(result.Config.FailOn);
    }

    [Fact]
    public void Presets()
    {
        var strict = LintConfigLoader.Load("{\"extends\":\"strict\"}", null).Config;
        Assert.Equal(LintPreset.Strict, strict.Preset);
        Assert.Equal(LintSeverity.Error, strict.SeverityFor("ARCH001"));
        Assert.Equal(LintSeverity.Error, strict.SeverityFor("LINK003"));
        Assert.Equal(LintSeverity.Warn, strict.SeverityFor("STYLE004"));
        Assert.Equal(LintSeverity.Info, strict.SeverityFor("ARCH009"));
        Assert.Equal(9, strict.Threshold("maxNodesPerSubgraph"));
        Assert.Equal(5, strict.Threshold("maxFanOut"));
        Assert.Equal(2, strict.Threshold("maxNesting"));

        var none = LintConfigLoader.Load("{\"extends\":\"none\",\"rules\":{\"ARCH002\":\"warn\"}}", null).Config;
        Assert.Equal(LintSeverity.Off, none.SeverityFor("ARCH001"));
        Assert.Equal(LintSeverity.Off, none.SeverityFor("LINK001"));
        Assert.Equal(LintSeverity.Warn, none.SeverityFor("ARCH002"));

        Assert.Equal(LintSeverity.Warn, LintEffectiveConfig.Default.SeverityFor("ARCH001"));
        Assert.Equal(LintSeverity.Off, LintEffectiveConfig.Default.SeverityFor("STYLE006"));
    }

    [Fact]
    public void Link008_IsOffUnlessReportOrphanDocuments()
    {
        Assert.Equal(LintSeverity.Off, LintEffectiveConfig.Default.SeverityFor("LINK008"));
        Assert.Equal(LintSeverity.Info, LintConfigLoader.Load("{\"reportOrphanDocuments\":true}", null).Config.SeverityFor("LINK008"));
        Assert.Equal(LintSeverity.Warn, LintConfigLoader.Load("{\"rules\":{\"LINK008\":\"warn\"}}", null).Config.SeverityFor("LINK008"));
    }

    [Fact]
    public void UnknownKeys_AreWarnings_AndTheConfigIsStillApplied()
    {
        var result = LintConfigLoader.Load("{\"version\":1,\"futureThing\":true,\"failOn\":\"warn\"}", null);
        var d = Assert.Single(result.Diagnostics);
        Assert.Equal("CFG006", d.Code);
        Assert.Equal(LintSeverity.Warn, d.Severity);
        Assert.Equal("/futureThing", d.JsonPointer);
        Assert.Equal(LintSeverity.Warn, result.Config.FailOn);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void UnknownRuleId_IsCfg003_AndDefaultsAreUsed()
    {
        var result = LintConfigLoader.Load("{\n  \"failOn\": \"warn\",\n  \"rules\": {\n    \"ARCH999\": \"error\"\n  }\n}", "cfg.json");
        var d = Assert.Single(result.Diagnostics);
        Assert.Equal("CFG003", d.Code);
        Assert.Equal(LintSeverity.Error, d.Severity);
        Assert.Equal("/rules/ARCH999", d.JsonPointer);
        Assert.Equal(4, d.Line);
        Assert.Equal(5, d.Column);
        Assert.Equal("cfg.json", d.Path);
        Assert.True(result.HasErrors);
        Assert.Equal(LintSeverity.Error, result.Config.FailOn); // not applied
        Assert.True(result.Config.HasErrors);
        Assert.Single(result.Config.Diagnostics);
    }

    [Fact]
    public void NewerVersion_IsCfg001()
    {
        var d = Assert.Single(LintConfigLoader.Load("{\"version\": 2}", null).Diagnostics);
        Assert.Equal("CFG001", d.Code);
        Assert.Contains("newer version", d.Message);
    }

    [Theory]
    [InlineData("{\"version\":\"1\"}", "CFG004", "/version")]
    [InlineData("{\"extends\":\"loose\"}", "CFG008", "/extends")]
    [InlineData("{\"diagramTypes\":[\"pie\"]}", "CFG004", "/diagramTypes/0")]
    [InlineData("{\"rules\":{\"ARCH001\":\"fatal\"}}", "CFG004", "/rules/ARCH001")]
    [InlineData("{\"rules\":{\"ARCH004\":{\"options\":{\"maxNodesPerSubgraph\":0}}}}", "CFG005", "/rules/ARCH004/options/maxNodesPerSubgraph")]
    [InlineData("{\"thresholds\":{\"maxFanIn\":10001}}", "CFG005", "/thresholds/maxFanIn")]
    [InlineData("{\"thresholds\":{\"maxFanIn\":2.5}}", "CFG004", "/thresholds/maxFanIn")]
    [InlineData("{\"naming\":{\"idCasing\":\"screaming\"}}", "CFG004", "/naming/idCasing")]
    [InlineData("{\"ignore\":[\"docs/[x\"]}", "CFG007", "/ignore/0")]
    [InlineData("{\"health\":{\"minScore\":101}}", "CFG005", "/health/minScore")]
    [InlineData("{\"failOn\":\"sometimes\"}", "CFG004", "/failOn")]
    [InlineData("[]", "CFG002", "")]
    public void Errors(string json, string code, string pointer)
    {
        var result = LintConfigLoader.Load(json, null);
        var d = Assert.Single(result.Diagnostics, x => x.Severity == LintSeverity.Error);
        Assert.Equal(code, d.Code);
        Assert.Equal(pointer, d.JsonPointer);
    }

    [Fact]
    public void InvalidJson_IsCfg002_WithAPosition()
    {
        var d = Assert.Single(LintConfigLoader.Load("{\n  \"version\": 1\n  \"failOn\": \"warn\"\n}", null).Diagnostics);
        Assert.Equal("CFG002", d.Code);
        Assert.Equal(3, d.Line);
        Assert.True(d.Column >= 1);
    }

    [Fact]
    public void SizeCapAndDepthCap()
    {
        var big = "{\"ignoreElements\":[" + string.Join(",", Enumerable.Repeat("\"x\"", 70_000)) + "]}";
        Assert.Equal("CFG002", Assert.Single(LintConfigLoader.Load(big, null).Diagnostics).Code);
        var deep = "{\"a\":" + string.Concat(Enumerable.Repeat("[", 20)) + string.Concat(Enumerable.Repeat("]", 20)) + "}";
        Assert.Equal("CFG002", Assert.Single(LintConfigLoader.Load(deep, null).Diagnostics).Code);
        Assert.Equal("CFG002", Assert.Single(LintConfigLoader.Load("", null).Diagnostics).Code);
    }

    [Fact]
    public void LineAndColumn_PointAtTheKey()
    {
        var d = Assert.Single(LintConfigLoader.Load("{\n    \"thresholds\": {\n        \"maxFanIn\": 0\n    }\n}", null).Diagnostics);
        Assert.Equal(3, d.Line);
        Assert.Equal(9, d.Column);
    }

    [Fact]
    public void HealthWeightsAndNaming_AreApplied()
    {
        var cfg = LintConfigLoader.Load("{\"health\":{\"weights\":{\"structure\":1,\"complexity\":1,\"readability\":2},\"minScore\":70},\"naming\":{\"idCasing\":\"snake\",\"requireEdgeLabels\":\"all\",\"direction\":\"LR\"}}", null).Config;
        Assert.Equal((25.0, 25.0, 50.0), cfg.NormalizedWeights());
        Assert.Equal(70, cfg.MinScore);
        Assert.Equal("snake", cfg.IdCasing);
        Assert.Equal("all", cfg.RequireEdgeLabels);
        Assert.Equal("LR", cfg.DefaultDirection);
    }

    [Fact]
    public void FindConfigFile_WalksUp_AndStopsAtGitOrWorkspaceRoot()
    {
        string P(params string[] parts) => Path.Combine(parts);
        var root = Path.GetFullPath(P(Path.GetTempPath(), "ws"));
        var files = new HashSet<string> { P(root, ".mermaidlint.json") };
        var dirs = new HashSet<string>();
        Assert.Equal(P(root, ".mermaidlint.json"), LintConfigLoader.FindConfigFile(P(root, "docs", "arch"), null, files.Contains, dirs.Contains));

        // a .git folder below the config stops the search
        dirs.Add(P(root, "docs", ".git"));
        Assert.Null(LintConfigLoader.FindConfigFile(P(root, "docs", "arch"), null, files.Contains, dirs.Contains));

        // the workspace root stops the search
        dirs.Clear();
        Assert.Null(LintConfigLoader.FindConfigFile(P(root, "docs", "arch"), P(root, "docs"), files.Contains, dirs.Contains));
        files.Add(P(root, "docs", ".mermaidlint.json"));
        Assert.Equal(P(root, "docs", ".mermaidlint.json"), LintConfigLoader.FindConfigFile(P(root, "docs", "arch"), P(root, "docs"), files.Contains, dirs.Contains));
    }

    [Fact]
    public void LoadFile_UsesTheReader_AndReportsUnreadableFiles()
    {
        Assert.Empty(LintConfigLoader.LoadFile("x.json", _ => "{\"version\":1}").Diagnostics);
        var missing = LintConfigLoader.LoadFile("x.json", _ => null);
        Assert.Equal("CFG002", Assert.Single(missing.Diagnostics).Code);
        Assert.Equal(LintPreset.Recommended, missing.Config.Preset);
    }

    private const string GoldenRecommended = """
{
  "$schema": "./mermaidlint.schema.json",
  "version": 1,
  "extends": "recommended",
  "diagramTypes": ["flowchart", "sequence", "class", "er", "state"],
  "rules": {},
  "thresholds": {
    "maxNodesPerSubgraph": 12,
    "maxFanIn": 6,
    "maxFanOut": 6,
    "maxCrossings": 8,
    "maxNesting": 3,
    "maxLabelLength": 60,
    "maxNodes": 60,
    "maxEdges": 120,
    "maxParticipants": 10,
    "maxClassMembers": 15
  },
  "naming": {
    "idCasing": "auto",
    "requireEdgeLabels": "decisions"
  },
  "ignore": [],
  "ignoreElements": [],
  "health": {
    "weights": {
      "structure": 40,
      "complexity": 30,
      "readability": 30
    },
    "minScore": 0
  },
  "failOn": "error"
}

""";

    [Fact]
    public void GenerateDefault_IsCanonical()
    {
        var text = LintConfigLoader.GenerateDefault(LintPreset.Recommended);
        Assert.Equal(GoldenRecommended.Replace("\r\n", "\n"), text);
        Assert.DoesNotContain("\r", text);
        Assert.EndsWith("}\n", text);
    }

    [Theory]
    [InlineData(LintPreset.Recommended, false)]
    [InlineData(LintPreset.Strict, false)]
    [InlineData(LintPreset.None, true)]
    [InlineData(LintPreset.Strict, true)]
    public void GenerateDefault_LoadsBackToTheSamePreset(LintPreset preset, bool comments)
    {
        var text = LintConfigLoader.GenerateDefault(preset, comments);
        var result = LintConfigLoader.Load(text, null);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(preset, result.Config.Preset);
        Assert.Equal(LintEffectiveConfig.ForPreset(preset).Thresholds, result.Config.Thresholds);
        Assert.Equal(comments, text.Contains("//"));
    }

    [Fact]
    public void Schema_IsValidJson_ListsEveryRuleId_AndIsDraft2020()
    {
        var schema = LintConfigLoader.GenerateSchema();
        using var doc = JsonDocument.Parse(schema);
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", doc.RootElement.GetProperty("$schema").GetString());
        var rules = doc.RootElement.GetProperty("properties").GetProperty("rules").GetProperty("properties");
        var ids = rules.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(LintRuleCatalog.AllConfigurableIds, ids);
        Assert.Equal(27, ids.Count);
        Assert.EndsWith("}\n", schema);
        Assert.DoesNotContain("\r", schema);
    }

    [Fact]
    public void SchemaAsset_EqualsTheGenerator()
    {
        var path = PackageManifestTests.FindRepoFile(Path.Combine("MermaidDiagramApp", "Assets"), LintConfigLoader.SchemaFileName);
        var onDisk = File.ReadAllText(path).Replace("\r\n", "\n");
        var generated = LintConfigLoader.GenerateSchema();
        if (onDisk != generated) File.WriteAllText(Path.Combine(Path.GetTempPath(), "mermaidlint.schema.generated.json"), generated);
        Assert.Equal(generated, onDisk);
    }
}
