using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp.Tests.Services;

public class V170DisplayTests
{
    [Theory]
    [InlineData(-1, "")]
    [InlineData(0, "")]
    [InlineData(1, "1")]
    [InlineData(12, "12")]
    public void DiagramBadge_IsEmptyForZero(int count, string expected)
    {
        Assert.Equal(expected, V170Display.DiagramBadge(count));
    }

    [Theory]
    [InlineData(0, "No diagrams")]
    [InlineData(1, "1 diagram")]
    [InlineData(3, "3 diagrams")]
    public void DiagramBadgeName_UsesWords(int count, string expected)
    {
        Assert.Equal(expected, V170Display.DiagramBadgeName(count));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "1 broken link")]
    [InlineData(2, "2 broken links")]
    public void BrokenLinkName_UsesWords(int count, string expected)
    {
        Assert.Equal(expected, V170Display.BrokenLinkName(count));
    }

    [Fact]
    public void ProviderLabel_NamesEveryProvider()
    {
        Assert.Equal("OpenAI", V170Display.ProviderLabel(AiProviderKind.OpenAI));
        Assert.Equal("Anthropic", V170Display.ProviderLabel(AiProviderKind.Anthropic));
        Assert.Equal("Gemini", V170Display.ProviderLabel(AiProviderKind.Gemini));
        Assert.Equal("Ollama (local)", V170Display.ProviderLabel(AiProviderKind.Ollama));
    }

    [Fact]
    public void DiffPrefix_UsesPlusMinusAndSpace()
    {
        Assert.Equal("+", V170Display.DiffPrefix(DiffLineKind.Added));
        Assert.Equal("−", V170Display.DiffPrefix(DiffLineKind.Removed));
        Assert.Equal(" ", V170Display.DiffPrefix(DiffLineKind.Unchanged));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(0, "")]
    [InlineData(7, "7")]
    public void LineNumber_IsBlankWhenMissing(int? line, string expected)
    {
        Assert.Equal(expected, V170Display.LineNumber(line));
    }

    [Fact]
    public void BrokenLinkReasonText_IsPlainWordsForEveryReason()
    {
        Assert.Equal("File not found", V170Display.BrokenLinkReasonText(BrokenLinkReason.FileNotFound));
        Assert.Equal("Outside the workspace", V170Display.BrokenLinkReasonText(BrokenLinkReason.OutsideWorkspace));
        foreach (BrokenLinkReason reason in Enum.GetValues(typeof(BrokenLinkReason)))
        {
            var text = V170Display.BrokenLinkReasonText(reason);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual(reason.ToString(), text);
        }
    }

    [Fact]
    public void ChangeBadges_SumNodesAndEdges()
    {
        Assert.Equal("No changes", V170Display.ChangeBadges(null));
        Assert.Equal("No changes", V170Display.ChangeBadges(new DiagramDiffSummary(0, 0, 0, 0, 0, 0, 4, 3)));
        Assert.Equal("+3 −1 ~2", V170Display.ChangeBadges(new DiagramDiffSummary(2, 1, 1, 1, 0, 1, 0, 0)));
        Assert.Equal("−2", V170Display.ChangeBadges(new DiagramDiffSummary(0, 1, 0, 0, 1, 0, 0, 0)));
    }

    [Fact]
    public void StudioKindLabel_NamesEveryKind()
    {
        foreach (StudioDiagramKind kind in Enum.GetValues(typeof(StudioDiagramKind)))
        {
            Assert.Equal(kind.ToString(), V170Display.StudioKindLabel(kind));
        }
    }

    [Fact]
    public void AiDiffLineItem_PreformatsEveryDisplayValue()
    {
        var added = new AiDiffLineItem(new DiffLine(DiffLineKind.Added, null, 4, "A --> B"));
        Assert.Equal("+", added.Prefix);
        Assert.Equal(string.Empty, added.LeftNumberText);
        Assert.Equal("4", added.RightNumberText);
        Assert.Equal("Added line 4: A --> B", added.AccessibleName);

        var removed = new AiDiffLineItem(new DiffLine(DiffLineKind.Removed, 2, null, "old"));
        Assert.Equal("−", removed.Prefix);
        Assert.Equal("Removed line 2: old", removed.AccessibleName);

        var context = new AiDiffLineItem(new DiffLine(DiffLineKind.Unchanged, 1, 1, "flowchart TD"));
        Assert.Equal(" ", context.Prefix);
        Assert.Equal(DiffLineKind.Unchanged, context.Kind);
    }
}
