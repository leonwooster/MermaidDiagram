using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 §4.2: rule ids are stable and test-pinned.</summary>
public class LintRuleCatalogTests
{
    private static readonly string[] PinnedIds =
    {
        "ARCH001", "ARCH002", "ARCH003", "ARCH004", "ARCH005", "ARCH006", "ARCH007", "ARCH008", "ARCH009",
        "STYLE001", "STYLE002", "STYLE003", "STYLE004", "STYLE005", "STYLE006",
        "SEQ001", "SEQ002", "CLS001", "ER001"
    };

    [Fact]
    public void Catalog_HasTheNineteenPinnedIds_InOrder()
    {
        Assert.Equal(PinnedIds, LintRuleCatalog.All.Select(r => r.Id).ToArray());
    }

    [Fact]
    public void Ids_AreUnique()
    {
        Assert.Equal(LintRuleCatalog.All.Count, LintRuleCatalog.All.Select(r => r.Id).Distinct().Count());
        Assert.Equal(LintRuleCatalog.AllConfigurableIds.Count, LintRuleCatalog.AllConfigurableIds.Distinct().Count());
    }

    [Theory]
    [InlineData("ARCH001", "cyclic-dependency", LintCategory.Structure, LintSeverity.Warn, "flowchart,class,er")]
    [InlineData("ARCH002", "orphan-node", LintCategory.Structure, LintSeverity.Warn, "flowchart,class,er,state")]
    [InlineData("ARCH003", "disconnected-components", LintCategory.Structure, LintSeverity.Info, "flowchart,class,er")]
    [InlineData("ARCH004", "dense-subgraph", LintCategory.Complexity, LintSeverity.Warn, "flowchart,state,class")]
    [InlineData("ARCH005", "high-fan-out", LintCategory.Complexity, LintSeverity.Warn, "flowchart,class,er,state,sequence")]
    [InlineData("ARCH006", "high-fan-in", LintCategory.Complexity, LintSeverity.Warn, "flowchart,class,er,state,sequence")]
    [InlineData("ARCH007", "crossing-hotspot", LintCategory.Complexity, LintSeverity.Warn, "flowchart,state")]
    [InlineData("ARCH008", "excessive-nesting", LintCategory.Complexity, LintSeverity.Warn, "flowchart,state,sequence")]
    [InlineData("ARCH009", "oversized-diagram", LintCategory.Complexity, LintSeverity.Info, "flowchart,sequence,class,er,state")]
    [InlineData("STYLE001", "duplicate-label", LintCategory.Readability, LintSeverity.Warn, "flowchart,state,class,er")]
    [InlineData("STYLE002", "inconsistent-id-casing", LintCategory.Readability, LintSeverity.Info, "flowchart,state,class,er")]
    [InlineData("STYLE003", "unlabeled-edge", LintCategory.Readability, LintSeverity.Info, "flowchart,state")]
    [InlineData("STYLE004", "missing-direction", LintCategory.Readability, LintSeverity.Info, "flowchart,class,er,state")]
    [InlineData("STYLE005", "long-label", LintCategory.Readability, LintSeverity.Info, "flowchart,state,class,er")]
    [InlineData("STYLE006", "generic-id", LintCategory.Readability, LintSeverity.Off, "flowchart")]
    [InlineData("SEQ001", "too-many-participants", LintCategory.Complexity, LintSeverity.Warn, "sequence")]
    [InlineData("SEQ002", "unused-participant", LintCategory.Structure, LintSeverity.Warn, "sequence")]
    [InlineData("CLS001", "god-class", LintCategory.Complexity, LintSeverity.Warn, "class")]
    [InlineData("ER001", "entity-without-key", LintCategory.Readability, LintSeverity.Info, "er")]
    public void Rule_MetadataMatchesTheSpec(string id, string name, LintCategory category, LintSeverity severity, string types)
    {
        var rule = LintRuleCatalog.Find(id)!;
        Assert.Equal(name, rule.Name);
        Assert.Equal(category, rule.Category);
        Assert.Equal(severity, rule.DefaultSeverity);
        Assert.Equal(types.Split(',').OrderBy(t => t), rule.DiagramTypes.OrderBy(t => t));
    }

    [Fact]
    public void EveryRule_HasDescriptionAndHelpAnchor()
    {
        foreach (var rule in LintRuleCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(rule.Description));
            Assert.Equal("docs/USER_GUIDE.md#lint-" + rule.Id.ToLowerInvariant(), rule.HelpAnchor);
            Assert.NotEmpty(rule.DiagramTypes);
            Assert.All(rule.DiagramTypes, t => Assert.Contains(t, LintEffectiveConfig.SupportedDiagramTypes));
        }
    }

    [Fact]
    public void LinkRules_AreLink001ToLink008_WithSpecSeverities()
    {
        Assert.Equal(new[] { "LINK001", "LINK002", "LINK003", "LINK004", "LINK005", "LINK006", "LINK007", "LINK008" }, LintRuleCatalog.LinkRules.Select(r => r.Id));
        Assert.Equal(LintSeverity.Error, LintRuleCatalog.DefaultSeverityOf("LINK004"));
        Assert.Equal(LintSeverity.Warn, LintRuleCatalog.DefaultSeverityOf("LINK005"));
        Assert.Equal(LintSeverity.Warn, LintRuleCatalog.DefaultSeverityOf("LINK006"));
        Assert.Equal(LintSeverity.Info, LintRuleCatalog.DefaultSeverityOf("LINK007"));
    }

    [Fact]
    public void Find_UnknownAndCaseSensitive()
    {
        Assert.Null(LintRuleCatalog.Find("arch001"));
        Assert.Null(LintRuleCatalog.Find("NOPE001"));
        Assert.True(LintRuleCatalog.IsKnownId("LINK005"));
        Assert.False(LintRuleCatalog.IsKnownId("LINT000"));
        Assert.Equal("unknown-rule-id", LintRuleCatalog.NameOf("LINT000"));
    }
}
