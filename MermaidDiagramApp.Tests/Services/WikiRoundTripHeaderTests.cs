using System.Security.Cryptography;
using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 <c>%% mdd-wiki</c> header (§5.3): build/parse/strip, fixed order, percent-encoding, forward compatibility.</summary>
public sealed class WikiRoundTripHeaderTests
{
    internal static readonly DateTimeOffset Fixed = new(2027, 1, 2, 10, 0, 0, 123, TimeSpan.Zero);
    internal const string Source = "flowchart LR\n  A[Cart] --> B[Pay]";

    internal static WikiDiagramPayload Payload(string source = Source, string id = "checkout-flow", string? file = "docs/payments.md", string title = "Checkout") =>
        new(id, 2, title, source, "2.1.0", Fixed, file, null, null);

    [Fact]
    public void Build_UsesTheFixedKeyOrder_AndSecondPrecisionUtc()
    {
        var header = WikiRoundTripHeader.Build(Payload());
        Assert.Equal($"%% mdd-wiki v=1 id=checkout-flow idx=2 sha256={PublishContentHasher.Hash(Source)} app=2.1.0 ts=2027-01-02T10:00:00Z file=docs%2Fpayments.md", header);
    }

    [Fact]
    public void Build_OmitsFile_WhenUnknown_AndIsDeterministic()
    {
        var a = WikiRoundTripHeader.Build(Payload(file: null));
        Assert.DoesNotContain("file=", a);
        Assert.Equal(a, WikiRoundTripHeader.Build(Payload(file: null)));
        Assert.Equal(a, WikiRoundTripHeader.Build(Payload(file: null) with { Timestamp = Fixed.ToOffset(TimeSpan.FromHours(8)) }));
    }

    [Fact]
    public void Sha_IsOfTheSourceWithoutHeader_AndIgnoresLineEndings()
    {
        var withHeader = WikiRoundTripHeader.Compose(Payload());
        var crlf = Source.Replace("\n", "\r\n") + "   \r\n";
        Assert.Equal(WikiRoundTripHeader.Build(Payload()), WikiRoundTripHeader.Build(Payload(withHeader)));
        Assert.Equal(WikiRoundTripHeader.Build(Payload()), WikiRoundTripHeader.Build(Payload(crlf)));
    }

    [Fact]
    public void Parse_RoundTrips()
    {
        Assert.True(WikiRoundTripHeader.TryParse(WikiRoundTripHeader.Build(Payload(file: "docs/my file ü.md")), out var info, out var error), error);
        Assert.Equal(1, info!.Version);
        Assert.Equal("checkout-flow", info.DiagramId);
        Assert.Equal(2, info.DiagramIndex);
        Assert.Equal(PublishContentHasher.Hash(Source), info.Sha256);
        Assert.Equal("2.1.0", info.AppVersion);
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero), info.Timestamp);
        Assert.Equal("docs/my file ü.md", info.FileRelativePath);
    }

    [Theory]
    [InlineData("docs/a b.md", "docs%2Fa%20b.md")]
    [InlineData("ü", "%C3%BC")]
    [InlineData("A-z_0.9~", "A-z_0.9~")]
    [InlineData("a=b&c%", "a%3Db%26c%25")]
    public void PercentEncode_KeepsOnlyUnreserved(string value, string expected)
    {
        Assert.Equal(expected, WikiRoundTripHeader.PercentEncode(value));
        Assert.True(WikiRoundTripHeader.TryPercentDecode(expected, out var decoded));
        Assert.Equal(value, decoded);
    }

    [Fact]
    public void Parse_ToleratesUnknownKeys_AndExtraSpaces()
    {
        var line = "  " + WikiRoundTripHeader.Build(Payload()).Replace(" app=", "  future=x%20y app=", StringComparison.Ordinal) + " zz=1 ";
        Assert.Equal(WikiHeaderParseStatus.Ok, WikiRoundTripHeader.Parse(line, out var info, out _));
        Assert.Equal("x y", info!.UnknownKeys["future"]);
        Assert.Equal("1", info.UnknownKeys["zz"]);
    }

    [Fact]
    public void NewerVersion_IsUnsupported()
    {
        var line = WikiRoundTripHeader.Build(Payload()).Replace("v=1", "v=2", StringComparison.Ordinal);
        Assert.Equal(WikiHeaderParseStatus.Unsupported, WikiRoundTripHeader.Parse(line, out var info, out var error));
        Assert.Null(info);
        Assert.Contains("newer", error);
        Assert.False(WikiRoundTripHeader.TryParse(line, out _, out _));
    }

    [Theory]
    [InlineData("%% mdd-wiki v=1")]
    [InlineData("%% mdd-wiki v=1 id=9bad idx=1 sha256=0000000000000000000000000000000000000000000000000000000000000000 app=x ts=2027-01-02T10:00:00Z")]
    [InlineData("%% mdd-wiki v=1 id=a idx=x sha256=0000000000000000000000000000000000000000000000000000000000000000 app=x ts=2027-01-02T10:00:00Z")]
    [InlineData("%% mdd-wiki v=1 id=a idx=1 sha256=ABC app=x ts=2027-01-02T10:00:00Z")]
    [InlineData("%% mdd-wiki v=1 id=a idx=1 sha256=0000000000000000000000000000000000000000000000000000000000000000 app=x ts=yesterday")]
    [InlineData("%% mdd-wiki v=1 v=1 id=a idx=1 sha256=0000000000000000000000000000000000000000000000000000000000000000 app=x ts=2027-01-02T10:00:00Z")]
    [InlineData("%% mdd-wiki v=1 id=a idx=1 sha256=0000000000000000000000000000000000000000000000000000000000000000 app=x ts=2027-01-02T10:00:00Z file=%ZZ")]
    [InlineData("%% mdd-wiki garbage")]
    public void Malformed_Headers(string line) =>
        Assert.Equal(WikiHeaderParseStatus.Malformed, WikiRoundTripHeader.Parse(line, out _, out _));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("flowchart LR")]
    [InlineData("%% mdd-wikix v=1")]
    public void NotAHeader(string? line) => Assert.Equal(WikiHeaderParseStatus.NotAHeader, WikiRoundTripHeader.Parse(line, out _, out _));

    [Fact]
    public void Strip_RemovesTheHeaderLine_AfterLeadingBlankLines()
    {
        var body = "\n\n" + WikiRoundTripHeader.Compose(Payload());
        var stripped = WikiRoundTripHeader.Strip(body, out var info);
        Assert.Equal(Source, stripped);
        Assert.NotNull(info);

        Assert.Equal(Source, WikiRoundTripHeader.Strip(Source, out var none));
        Assert.Null(none);

        var damaged = WikiRoundTripHeader.Strip("%% mdd-wiki broken\n" + Source, out var bad, out var status);
        Assert.Equal(Source, damaged);
        Assert.Null(bad);
        Assert.Equal(WikiHeaderParseStatus.Malformed, status);
    }

    [Fact]
    public void Compose_IsHeaderLfSource_WithoutDuplicateHeaders()
    {
        var composed = WikiRoundTripHeader.Compose(Payload(Source.Replace("\n", "\r\n") + "\r\n\r\n"));
        Assert.Equal(WikiRoundTripHeader.Build(Payload()) + "\n" + Source, composed);
        Assert.Equal(composed, WikiRoundTripHeader.Compose(Payload(composed)));
    }

    [Fact]
    public void DiagramId_PrefersExplicitIds_ElseAStablePathHash()
    {
        Assert.Equal("checkout-flow", WikiRoundTripHeader.ComputeDiagramId("flowchart LR\n  %% @id checkout-flow\n  A", "x.md", 1));
        Assert.Equal("orders", WikiRoundTripHeader.ComputeDiagramId("---\ntitle: T\nid: orders\n---\nflowchart LR", "x.md", 1));
        var expected = "d-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("docs/payments.md#2"))).ToLowerInvariant()[..12];
        Assert.Equal(expected, WikiRoundTripHeader.ComputeDiagramId("flowchart LR\n  %% @id 9invalid\n A", "docs\\payments.md", 2));
        Assert.True(WikiRoundTripHeader.IsValidDiagramId(expected));
        Assert.False(WikiRoundTripHeader.IsValidDiagramId("-x"));
        Assert.False(WikiRoundTripHeader.IsValidDiagramId(new string('a', 65)));
    }
}
