using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 wiki drift classifier (§5.5): the full hash matrix, block-level states and an FsCheck property.</summary>
public sealed class WikiDriftClassifierTests
{
    [Theory]
    [InlineData("a", "a", "a", WikiDriftState.InSync)]
    [InlineData("a", "b", "a", WikiDriftState.WikiEdited)]
    [InlineData("a", "a", "b", WikiDriftState.LocalEdited)]
    [InlineData("a", "b", "b", WikiDriftState.Converged)]
    [InlineData("a", "b", "c", WikiDriftState.Conflict)]
    [InlineData(null, "b", "c", WikiDriftState.NoMetadata)]
    [InlineData("a", null, "a", WikiDriftState.Missing)]
    [InlineData("A", "a", "a", WikiDriftState.InSync)]
    public void HashMatrix(string? baseHash, string? wiki, string? local, WikiDriftState expected) =>
        Assert.Equal(expected, WikiDriftClassifier.Classify(baseHash, wiki, local));

    [Property(MaxTest = 500)]
    public bool Matrix_Invariants(byte b, byte w, byte l)
    {
        // Three hashes drawn from a 3-value alphabet cover every equality pattern.
        var baseHash = ((char)('a' + b % 3)).ToString();
        var wiki = ((char)('a' + w % 3)).ToString();
        var local = ((char)('a' + l % 3)).ToString();
        var state = WikiDriftClassifier.Classify(baseHash, wiki, local);
        return state switch
        {
            WikiDriftState.InSync => baseHash == wiki && wiki == local,
            WikiDriftState.WikiEdited => wiki != baseHash && local == baseHash,
            WikiDriftState.LocalEdited => local != baseHash && wiki == baseHash,
            WikiDriftState.Converged => local != baseHash && wiki != baseHash && local == wiki,
            WikiDriftState.Conflict => local != baseHash && wiki != baseHash && local != wiki,
            _ => false
        };
    }

    private static WikiExtractedDiagram Block(string body, string localSourceForHeader) =>
        new ConfluenceRoundTripAdapter().Extract(new ConfluenceRoundTripAdapter().Serialize(
            WikiRoundTripHeaderTests.Payload(localSourceForHeader), new WikiSerializeOptions()).Replace(localSourceForHeader, body, StringComparison.Ordinal))[0];

    [Fact]
    public void Block_States_EndToEnd()
    {
        const string original = "flowchart LR\n  A --> B";
        const string edited = "flowchart LR\n  A --> B --> C";
        var inSync = Block(original, original);
        Assert.Equal(WikiDriftState.InSync, WikiDriftClassifier.Classify(inSync, original + "\r\n", "checkout-flow").State);
        Assert.Equal(WikiDriftState.LocalEdited, WikiDriftClassifier.Classify(inSync, edited).State);

        var wikiEdited = Block(edited, original);
        Assert.Equal(WikiDriftState.WikiEdited, WikiDriftClassifier.Classify(wikiEdited, original).State);
        Assert.Equal(WikiDriftState.Converged, WikiDriftClassifier.Classify(wikiEdited, edited).State);
        Assert.Equal(WikiDriftState.Conflict, WikiDriftClassifier.Classify(wikiEdited, "flowchart TD\n X").State);
        Assert.Equal(WikiDriftState.Damaged, WikiDriftClassifier.Classify(inSync, original, "other-id").State);
    }

    [Fact]
    public void Block_NoMetadata_Damaged_Missing()
    {
        var noHeader = new WikiExtractedDiagram(null, "flowchart LR\n A", "<raw/>", 0, false);
        var damaged = new WikiExtractedDiagram(null, "flowchart LR\n A", "<raw/>", 0, true);
        Assert.Equal(WikiDriftState.NoMetadata, WikiDriftClassifier.Classify(noHeader, "x").State);
        Assert.Equal(WikiDriftState.Damaged, WikiDriftClassifier.Classify(damaged, "x").State);
        var missing = WikiDriftClassifier.Classify(null, "x");
        Assert.Equal(WikiDriftState.Missing, missing.State);
        Assert.Equal("Not on the page yet: publish to create it", missing.Message);
        Assert.Equal(WikiDriftState.Missing, WikiDriftClassifier.ClassifyDocument(new[] { noHeader }, "checkout-flow", "x").State);
    }

    [Fact]
    public void EveryState_HasWords() =>
        Assert.All(Enum.GetValues<WikiDriftState>(), s => Assert.False(string.IsNullOrWhiteSpace(WikiDriftClassifier.Describe(s))));
}
