using System;
using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioWebLinkTests
{
    private const string Xml = "<mxfile><diagram id=\"d\" name=\"P\"><mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/></root></mxGraphModel></diagram></mxfile>";

    [Fact]
    public void Build_UsesTheCompressedFragment()
    {
        var uri = DrawioWebLink.Build(Xml);
        Assert.NotNull(uri);
        Assert.StartsWith("https://app.diagrams.net/#R", uri!.AbsoluteUri);
        Assert.True(DrawioWebLink.IsAllowed(uri));
    }

    [Fact]
    public void Build_PayloadDecompressesToTheXml()
    {
        var payload = DrawioWebLink.PayloadOf(DrawioWebLink.Build(Xml));
        Assert.Equal(Xml, DrawioCompression.Decompress(payload));
    }

    [Fact]
    public void Build_PayloadIsUrlSafe()
    {
        var uri = DrawioWebLink.Build(Xml)!;
        Assert.DoesNotContain("+", uri.Fragment);
        Assert.DoesNotContain("/", uri.Fragment);
        Assert.DoesNotContain("=", uri.Fragment);
    }

    [Fact]
    public void Build_OverTheCap_ReturnsNull()
    {
        var random = new Random(42);
        var sb = new StringBuilder("<mxfile>");
        for (var i = 0; i < 60_000; i++) sb.Append((char)random.Next('a', 'z' + 1));
        sb.Append("</mxfile>");
        Assert.Null(DrawioWebLink.Build(sb.ToString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_Empty_ReturnsNull(string? xml)
    {
        Assert.Null(DrawioWebLink.Build(xml));
    }

    [Theory]
    [InlineData("https://app.diagrams.net/", true)]
    [InlineData("https://app.diagrams.net/#Rabc", true)]
    [InlineData("https://APP.DIAGRAMS.NET/?lang=en", true)]
    [InlineData("http://app.diagrams.net/", false)]
    [InlineData("https://app.diagrams.net.evil.com/", false)]
    [InlineData("https://evil.com/app.diagrams.net", false)]
    [InlineData("https://user:pass@app.diagrams.net/", false)]
    [InlineData("https://app.diagrams.net:8443/", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///c:/x.drawio", false)]
    [InlineData("https://www.drawio.com/", false)]
    public void IsAllowed_OnlyHttpsAppDiagramsNet(string uri, bool expected)
    {
        Assert.Equal(expected, DrawioWebLink.IsAllowed(new Uri(uri)));
    }

    [Fact]
    public void IsAllowed_NullAndRelative_AreRejected()
    {
        Assert.False(DrawioWebLink.IsAllowed(null));
        Assert.False(DrawioWebLink.IsAllowed(new Uri("/relative", UriKind.Relative)));
    }

    [Theory]
    [InlineData("https://www.drawio.com/", true)]
    [InlineData("https://www.drawio.com/download", true)]
    [InlineData("http://www.drawio.com/", false)]
    [InlineData("https://app.diagrams.net/", false)]
    public void IsAllowedInfoLink_OnlyDrawioCom(string uri, bool expected)
    {
        Assert.Equal(expected, DrawioWebLink.IsAllowedInfoLink(new Uri(uri)));
    }

    [Fact]
    public void Constants_MatchTheSpec()
    {
        Assert.Equal(32 * 1024, DrawioWebLink.MaxPayloadChars);
        Assert.Equal("https://app.diagrams.net/", DrawioWebLink.BaseUri.AbsoluteUri);
        Assert.True(DrawioWebLink.IsAllowedInfoLink(DrawioWebLink.DownloadPageUri));
        Assert.Contains("Extras", DrawioWebLink.ClipboardMessage);
    }

    [Fact]
    public void PayloadOf_ForeignUri_IsNull()
    {
        Assert.Null(DrawioWebLink.PayloadOf(new Uri("https://evil.com/#Rabc")));
        Assert.Null(DrawioWebLink.PayloadOf(DrawioWebLink.BaseUri));
    }
}
