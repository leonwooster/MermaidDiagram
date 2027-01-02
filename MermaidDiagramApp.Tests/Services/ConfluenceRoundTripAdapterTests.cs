using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.WikiRoundTripHeaderTests;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 Confluence storage round trip (§5.4): serialize, lossless extract after realistic edits, CDATA split, DTD refusal, replace by id.</summary>
public sealed class ConfluenceRoundTripAdapterTests
{
    private static readonly ConfluenceRoundTripAdapter Adapter = new();
    private static readonly WikiSerializeOptions Options = new();

    [Fact]
    public void Serialize_Golden()
    {
        var payload = Payload() with { Png = new byte[] { 1 } };
        var header = WikiRoundTripHeader.Build(payload);
        var expected =
            "<ac:structured-macro ac:name=\"anchor\"><ac:parameter ac:name=\"\">mermaid-diagram-sync-checkout-flow-start</ac:parameter></ac:structured-macro>" +
            "<p><ac:image ac:alt=\"Checkout\"><ri:attachment ri:filename=\"mdd-checkout-flow.png\" /></ac:image></p>" +
            "<ac:structured-macro ac:name=\"code\"><ac:parameter ac:name=\"language\">text</ac:parameter>" +
            "<ac:parameter ac:name=\"title\">Mermaid source · Checkout</ac:parameter><ac:parameter ac:name=\"linenumbers\">false</ac:parameter>" +
            "<ac:plain-text-body><![CDATA[" + header + "\n" + Source + "]]></ac:plain-text-body></ac:structured-macro>" +
            "<p><sub>" + ConfluenceRoundTripAdapter.DefaultInfoLine + "</sub></p>" +
            "<ac:structured-macro ac:name=\"anchor\"><ac:parameter ac:name=\"\">mermaid-diagram-sync-checkout-flow-end</ac:parameter></ac:structured-macro>";
        Assert.Equal(expected, Adapter.Serialize(payload, Options));
    }

    [Fact]
    public void Serialize_NoImage_CustomCaption_SvgName()
    {
        Assert.DoesNotContain("ac:image", Adapter.Serialize(Payload(), Options));
        var svg = Adapter.Serialize(Payload() with { Svg = "<svg/>" }, Options with { Caption = "Synced <by> CI" });
        Assert.Contains("ri:filename=\"mdd-checkout-flow.svg\"", svg);
        Assert.Contains("<sub>Synced &lt;by&gt; CI</sub>", svg);
        Assert.DoesNotContain("ac:image", Adapter.Serialize(Payload() with { Svg = "<svg/>" }, Options with { IncludeImageReference = false }));
    }

    [Fact]
    public void RoundTrip_IsLossless_IncludingCdataTerminators()
    {
        var source = "flowchart LR\n  A[\"x ]]> y\"] --> B[\"ü & <tag>\"]\n\tC --> D";
        var doc = "<p>Intro &nbsp; text</p>" + Adapter.Serialize(Payload(source), Options) + "<p>Outro &mdash;</p>";
        Assert.Contains("]]]]><![CDATA[>", doc);
        var block = Assert.Single(Adapter.Extract(doc));
        Assert.Equal(source, block.Source);
        Assert.Equal("checkout-flow", block.Header!.DiagramId);
        Assert.False(block.HeaderDamaged);
        Assert.Equal(WikiDriftState.InSync, WikiDriftClassifier.Classify(block, source).State);
    }

    [Fact]
    public void Extract_SurvivesConfluenceReserialization()
    {
        // Confluence adds ac:schema-version / ac:macro-id, reorders parameters, uses single quotes and drops the anchors
        var header = WikiRoundTripHeader.Build(Payload());
        var doc = "<h2>Design</h2><ac:structured-macro ac:macro-id='0f3c' ac:name='code' ac:schema-version='1'>" +
                  "<ac:parameter ac:name='title'>Mermaid source · Checkout</ac:parameter><ac:parameter ac:name='language'>text</ac:parameter>" +
                  "<ac:plain-text-body><![CDATA[" + header + "\r\n" + Source.Replace("\n", "\r\n") + "\r\n]]></ac:plain-text-body></ac:structured-macro>";
        var block = Assert.Single(Adapter.Extract(doc));
        Assert.Equal(Source, block.Source);
        Assert.Equal(WikiDriftState.InSync, WikiDriftClassifier.Classify(block, Source).State);
    }

    [Fact]
    public void Extract_ToleratesNoformatMacros_AndPre()
    {
        var body = WikiRoundTripHeader.Compose(Payload());
        var noformat = "<ac:structured-macro ac:name=\"noformat\"><ac:plain-text-body><![CDATA[" + body + "]]></ac:plain-text-body></ac:structured-macro>";
        var pre = "<pre>" + ConfluenceStorageBuilder.EscapeXml(body) + "</pre>";
        Assert.Equal(Source, Assert.Single(Adapter.Extract(noformat)).Source);
        Assert.Equal(Source, Assert.Single(Adapter.Extract(pre)).Source);
        var both = Adapter.Extract(noformat + pre);
        Assert.Equal(new[] { 0, 1 }, both.Select(b => b.Ordinal));
    }

    [Fact]
    public void Extract_MermaidWithoutHeader_IsNoMetadata_AndOtherCodeIsIgnored()
    {
        var doc = "<ac:structured-macro ac:name=\"code\"><ac:parameter ac:name=\"language\">java</ac:parameter><ac:plain-text-body><![CDATA[class A {}]]></ac:plain-text-body></ac:structured-macro>" +
                  "<ac:structured-macro ac:name=\"code\"><ac:plain-text-body><![CDATA[sequenceDiagram\n A->>B: hi]]></ac:plain-text-body></ac:structured-macro>";
        var block = Assert.Single(Adapter.Extract(doc));
        Assert.Null(block.Header);
        Assert.False(block.HeaderDamaged);
        Assert.Equal(WikiDriftState.NoMetadata, WikiDriftClassifier.Classify(block, "x").State);
    }

    [Fact]
    public void Extract_DamagedHeader_IsFlagged()
    {
        var doc = "<ac:structured-macro ac:name=\"code\"><ac:plain-text-body><![CDATA[%% mdd-wiki v=1 id=checkout-flow idx=oops\n" + Source + "]]></ac:plain-text-body></ac:structured-macro>";
        var block = Assert.Single(Adapter.Extract(doc));
        Assert.True(block.HeaderDamaged);
        Assert.Equal(Source, block.Source);
        Assert.Equal(WikiDriftState.Damaged, WikiDriftClassifier.Classify(block, Source).State);
    }

    [Theory]
    [InlineData("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><p>&e;</p>")]
    [InlineData("<!ENTITY x \"y\">")]
    [InlineData("<p>not closed")]
    [InlineData("")]
    public void Extract_RefusesDtds_AndMalformedXml(string doc) => Assert.Empty(Adapter.Extract(doc));

    [Fact]
    public void ReplaceOrAppend_ReplacesInPlace_ElseAppends()
    {
        var first = Adapter.Serialize(Payload("flowchart LR\n A"), Options);
        var other = Adapter.Serialize(Payload("flowchart LR\n Z", id: "other"), Options);
        var doc = "<p>Before</p>" + first + "<p>Middle</p>" + other + "<p>After</p>";
        var updated = Adapter.ReplaceOrAppend(doc, Payload("flowchart LR\n A --> B"), Options);
        Assert.StartsWith("<p>Before</p>", updated);
        Assert.EndsWith(other + "<p>After</p>", updated);
        var blocks = Adapter.Extract(updated);
        Assert.Equal(new[] { "flowchart LR\n A --> B", "flowchart LR\n Z" }, blocks.Select(b => b.Source));

        var appended = Adapter.ReplaceOrAppend("<p>Only</p>", Payload(), Options);
        Assert.Equal("<p>Only</p>" + Adapter.Serialize(Payload(), Options), appended);
    }

    [Fact]
    public void ReplaceOrAppend_DamagedSection_Throws()
    {
        var start = ConfluenceRoundTripAdapter.StartAnchor("checkout-flow");
        Assert.Throws<WikiRoundTripException>(() => Adapter.ReplaceOrAppend("<p>x</p>" + start, Payload(), Options));
        Assert.Throws<WikiRoundTripException>(() => Adapter.ReplaceOrAppend(ConfluenceRoundTripAdapter.EndAnchor("checkout-flow") + start, Payload(), Options));
    }
}
