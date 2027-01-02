using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 SARIF 2.1.0 output of mermaid-diagram-cli (spec §6.1).</summary>
public class SarifWriterTests
{
    private static readonly CliRuleDescriptor[] Rules =
    {
        new("STYLE001", "duplicate-label", "Duplicate label", "Two nodes share a label.", "https://github.com/leonwooster/MermaidDiagram/blob/main/docs/USER_GUIDE.md#lint-style001", LintSeverity.Warn),
        new("ARCH001", "cyclic-dependency", "Cycle", "Nodes depend on each other in a cycle.", null, LintSeverity.Warn),
        new("LINK001", "file-not-found", "Linked file not found", "Linked file not found.", null, LintSeverity.Error),
    };

    private static CliFinding F(string rule, LintSeverity s, string path, int line, string message = "m", int col = 1, int? diagram = 1, string fp = "0123456789abcdef") =>
        new(rule, rule.ToLowerInvariant(), s, message, path, line, col, diagram, new[] { "n:A", "e:A>B#0" }, fp);

    private static JsonElement Parse(string sarif) => JsonDocument.Parse(sarif).RootElement;

    [Fact]
    public void TopLevel_HasSchemaVersionAndOneRun()
    {
        var root = Parse(SarifWriter.Write("2.0.2", Rules, Array.Empty<CliFinding>(), true));
        Assert.Equal("https://json.schemastore.org/sarif-2.1.0.json", root.GetProperty("$schema").GetString());
        Assert.Equal("2.1.0", root.GetProperty("version").GetString());
        Assert.Equal(1, root.GetProperty("runs").GetArrayLength());
    }

    [Fact]
    public void Driver_HasNameVersionAndSortedRules()
    {
        var driver = Parse(SarifWriter.Write("2.0.2", Rules, Array.Empty<CliFinding>(), true)).GetProperty("runs")[0].GetProperty("tool").GetProperty("driver");
        Assert.Equal("mermaid-diagram-cli", driver.GetProperty("name").GetString());
        Assert.Equal("2.0.2", driver.GetProperty("semanticVersion").GetString());
        Assert.StartsWith("https://", driver.GetProperty("informationUri").GetString());
        var rules = driver.GetProperty("rules").EnumerateArray().ToList();
        Assert.Equal(new[] { "ARCH001", "LINK001", "STYLE001" }, rules.Select(r => r.GetProperty("id").GetString()));
        var style = rules[2];
        Assert.Equal("duplicate-label", style.GetProperty("name").GetString());
        Assert.Equal("Duplicate label", style.GetProperty("shortDescription").GetProperty("text").GetString());
        Assert.Equal("Two nodes share a label.", style.GetProperty("fullDescription").GetProperty("text").GetString());
        Assert.EndsWith("#lint-style001", style.GetProperty("helpUri").GetString());
        Assert.Equal("warning", style.GetProperty("defaultConfiguration").GetProperty("level").GetString());
        Assert.False(rules[0].TryGetProperty("helpUri", out _));
        Assert.Equal("error", rules[1].GetProperty("defaultConfiguration").GetProperty("level").GetString());
    }

    [Fact]
    public void DuplicateRuleIds_AreListedOnce()
    {
        var sarif = SarifWriter.Write("1", Rules.Concat(Rules).ToList(), Array.Empty<CliFinding>(), true);
        Assert.Equal(3, Parse(sarif).GetProperty("runs")[0].GetProperty("tool").GetProperty("driver").GetProperty("rules").GetArrayLength());
    }

    [Theory]
    [InlineData(LintSeverity.Error, "error")]
    [InlineData(LintSeverity.Warn, "warning")]
    [InlineData(LintSeverity.Info, "note")]
    [InlineData(LintSeverity.Off, "none")]
    public void Levels(LintSeverity severity, string expected) => Assert.Equal(expected, SarifWriter.Level(severity));

    [Fact]
    public void Result_HasLocationFingerprintAndProperties()
    {
        var finding = F("ARCH001", LintSeverity.Warn, "docs/arch.md", 42, "Cycle: A → B → A", col: 3, diagram: 2, fp: "feedfacecafebeef");
        var result = Parse(SarifWriter.Write("2.0.2", Rules, new[] { finding }, true)).GetProperty("runs")[0].GetProperty("results")[0];
        Assert.Equal("ARCH001", result.GetProperty("ruleId").GetString());
        Assert.Equal(0, result.GetProperty("ruleIndex").GetInt32());
        Assert.Equal("warning", result.GetProperty("level").GetString());
        Assert.Equal("Cycle: A → B → A", result.GetProperty("message").GetProperty("text").GetString());
        var physical = result.GetProperty("locations")[0].GetProperty("physicalLocation");
        Assert.Equal("docs/arch.md", physical.GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.Equal("%SRCROOT%", physical.GetProperty("artifactLocation").GetProperty("uriBaseId").GetString());
        Assert.Equal(42, physical.GetProperty("region").GetProperty("startLine").GetInt32());
        Assert.Equal(3, physical.GetProperty("region").GetProperty("startColumn").GetInt32());
        Assert.Equal("feedfacecafebeef", result.GetProperty("partialFingerprints").GetProperty("mddLint/v1").GetString());
        Assert.Equal(2, result.GetProperty("properties").GetProperty("diagramIndex").GetInt32());
        Assert.Equal(new[] { "n:A", "e:A>B#0" }, result.GetProperty("properties").GetProperty("elements").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void LineAndColumn_AreAtLeastOne()
    {
        var region = Parse(SarifWriter.Write("1", Rules, new[] { F("LINK001", LintSeverity.Error, "a.md", 0, col: 0) }, true))
            .GetProperty("runs")[0].GetProperty("results")[0].GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region");
        Assert.Equal(1, region.GetProperty("startLine").GetInt32());
        Assert.Equal(1, region.GetProperty("startColumn").GetInt32());
    }

    [Fact]
    public void Uris_AreRelativeAndEscaped()
    {
        Assert.Equal("docs/my%20arch.md", SarifWriter.ToUri("docs/my arch.md"));
        Assert.Equal("docs/a.md", SarifWriter.ToUri("docs\\a.md"));
    }

    [Fact]
    public void Invocation_ReportsExecutionSuccess()
    {
        var run = Parse(SarifWriter.Write("1", Rules, Array.Empty<CliFinding>(), false)).GetProperty("runs")[0];
        Assert.False(run.GetProperty("invocations")[0].GetProperty("executionSuccessful").GetBoolean());
    }

    [Fact]
    public void Output_IsDeterministic_OrderedAndLf()
    {
        var findings = new[]
        {
            F("STYLE001", LintSeverity.Warn, "b.md", 3),
            F("ARCH001", LintSeverity.Warn, "a.md", 9),
            F("LINK001", LintSeverity.Error, "a.md", 2),
        };
        var one = SarifWriter.Write("1", Rules, findings, true);
        var two = SarifWriter.Write("1", Rules.Reverse().ToList(), findings.Reverse().ToList(), true);
        Assert.Equal(one, two);
        Assert.DoesNotContain("\r", one);
        Assert.EndsWith("\n", one);
        var order = Parse(one).GetProperty("runs")[0].GetProperty("results").EnumerateArray()
            .Select(r => r.GetProperty("ruleId").GetString()).ToList();
        Assert.Equal(new[] { "LINK001", "ARCH001", "STYLE001" }, order);
    }

    [Fact]
    public void UnknownRuleId_HasNoRuleIndex()
    {
        var result = Parse(SarifWriter.Write("1", Rules, new[] { F("VAL001", LintSeverity.Error, "a.md", 1) }, true))
            .GetProperty("runs")[0].GetProperty("results")[0];
        Assert.False(result.TryGetProperty("ruleIndex", out _));
    }

    [Fact]
    public void Fingerprints_AreStableSixteenHex()
    {
        var a = CliRules.Fingerprint("LINK001", "docs/a.md", "x.md");
        Assert.Equal(a, CliRules.Fingerprint("LINK001", "docs/a.md", "x.md"));
        Assert.NotEqual(a, CliRules.Fingerprint("LINK001", "docs/b.md", "x.md"));
        Assert.Matches("^[0-9a-f]{16}$", a);
    }

    [Fact]
    public void CliRuleTables_HaveUniqueIds()
    {
        var ids = CliRules.Validation.Concat(CliRules.Links).Concat(CliRules.Config).Select(r => r.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"LINK00{i}"), CliRules.Links.Select(r => r.Id));
        Assert.All(CliRules.Validation, r => Assert.Matches("^VAL0\\d\\d$", r.Id));
    }
}
