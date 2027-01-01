using System;
using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioStyleTests
{
    [Fact]
    public void Parse_KeyValuePairs_InOrder()
    {
        var style = DrawioStyle.Parse("rounded=1;whiteSpace=wrap;html=1;");
        Assert.Equal(new[] { "rounded", "whiteSpace", "html" }, style.Keys.ToArray());
        Assert.Equal("1", style.Get("rounded"));
        Assert.Equal("wrap", style["whiteSpace"]);
        Assert.Null(style.BaseStyle);
    }

    [Fact]
    public void Parse_LeadingBareShapeToken()
    {
        var style = DrawioStyle.Parse("ellipse;whiteSpace=wrap;html=1;aspect=fixed;");
        Assert.Equal("ellipse", style.BaseStyle);
        Assert.Equal("ellipse", style.ShapeName);
        Assert.Equal(3, style.Count);
    }

    [Fact]
    public void Parse_BareTokenNotFirst_IsStillABaseStyle()
    {
        var style = DrawioStyle.Parse("html=1;text;strokeColor=none;");
        Assert.Equal("text", style.BaseStyle);
        Assert.True(style.HasBaseStyle("text"));
        Assert.Equal("html=1;strokeColor=none;", style.Without(Array.Empty<string>()).ToString().Replace("text;", string.Empty));
    }

    [Fact]
    public void Parse_MultipleBaseTokens()
    {
        var style = DrawioStyle.Parse("ellipse;shape=doubleEllipse;edgeLabel;");
        Assert.Equal(new[] { "ellipse", "edgeLabel" }, style.BaseStyles.ToArray());
        Assert.Equal("doubleEllipse", style.ShapeName);
    }

    [Fact]
    public void ShapeName_PrefersShapeKey()
    {
        Assert.Equal("cylinder3", DrawioStyle.Parse("shape=cylinder3;whiteSpace=wrap;").ShapeName);
        Assert.Equal("rhombus", DrawioStyle.Parse("rhombus;").ShapeName);
        Assert.Null(DrawioStyle.Parse("rounded=0;").ShapeName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(";;;")]
    public void Parse_EmptyInputs_GiveEmptyStyle(string? input)
    {
        var style = DrawioStyle.Parse(input);
        Assert.Equal(0, style.Count);
        Assert.Empty(style.BaseStyles);
        Assert.Equal(string.Empty, style.ToString());
    }

    [Fact]
    public void Parse_DuplicateKeys_KeepFirstPosition_LastValue()
    {
        var style = DrawioStyle.Parse("fillColor=#fff;rounded=1;fillColor=#000;");
        Assert.Equal(new[] { "fillColor", "rounded" }, style.Keys.ToArray());
        Assert.Equal("#000", style.Get("fillColor"));
        Assert.Equal("fillColor=#000;rounded=1;", style.ToString());
    }

    [Fact]
    public void Parse_DuplicateBaseTokens_AreCollapsed()
    {
        Assert.Equal("ellipse;html=1;", DrawioStyle.Parse("ellipse;ellipse;html=1").ToString());
    }

    [Fact]
    public void Parse_EmptyValue_IsKept()
    {
        var style = DrawioStyle.Parse("fillColor=;rounded=1;");
        Assert.True(style.Has("fillColor"));
        Assert.Equal(string.Empty, style.Get("fillColor"));
        Assert.Equal("fillColor=;rounded=1;", style.ToString());
    }

    [Fact]
    public void Parse_EmptyKey_IsIgnored()
    {
        Assert.Equal("a=1;", DrawioStyle.Parse("=x;a=1;").ToString());
    }

    [Fact]
    public void Parse_ValueContainingEquals_KeepsEverythingAfterFirstEquals()
    {
        var style = DrawioStyle.Parse("link=data:a=b;html=1;");
        Assert.Equal("data:a=b", style.Get("link"));
    }

    [Fact]
    public void Parse_JsonLikeValue_IsKept()
    {
        const string input = "shape=umlLifeline;newEdgeStyle={\"edgeStyle\":\"elbowEdgeStyle\",\"elbow\":\"vertical\",\"curved\":0,\"rounded\":0};size=40;";
        var style = DrawioStyle.Parse(input);
        Assert.Equal("{\"edgeStyle\":\"elbowEdgeStyle\",\"elbow\":\"vertical\",\"curved\":0,\"rounded\":0}", style.Get("newEdgeStyle"));
        Assert.Equal(input, style.ToString());
    }

    [Fact]
    public void Parse_TrimsWhitespaceAroundTokens()
    {
        var style = DrawioStyle.Parse(" ellipse ; html = 1 ;");
        Assert.Equal("ellipse;html=1;", style.ToString());
    }

    [Fact]
    public void Parse_KeysAreCaseSensitive()
    {
        var style = DrawioStyle.Parse("fillColor=#fff;fillcolor=#000;");
        Assert.Equal(2, style.Count);
        Assert.Equal("#fff", style.Get("fillColor"));
    }

    [Theory]
    [InlineData("rounded=0;whiteSpace=wrap;html=1;")]
    [InlineData("ellipse;shape=doubleEllipse;whiteSpace=wrap;html=1;aspect=fixed;")]
    [InlineData("shape=step;perimeter=stepPerimeter;whiteSpace=wrap;html=1;fixedSize=1;size=12;flipH=1;")]
    [InlineData("swimlane;startSize=24;html=1;whiteSpace=wrap;collapsible=0;container=1;")]
    [InlineData("edgeStyle=entityRelationEdgeStyle;fontSize=12;html=1;endArrow=ERoneToMany;endFill=0;")]
    public void RoundTrip_SpecStylesAreStable(string input)
    {
        Assert.Equal(input, DrawioStyle.Parse(input).ToString());
        Assert.Equal(input, DrawioStyle.Parse(DrawioStyle.Parse(input).ToString()).ToString());
    }

    [Fact]
    public void ToString_AddsTrailingSemicolon()
    {
        Assert.Equal("rhombus;html=1;", DrawioStyle.Parse("rhombus;html=1").ToString());
    }

    [Fact]
    public void Set_ReplacesInPlace_AndAppendsNewKeys()
    {
        var style = DrawioStyle.Parse("a=1;b=2;");
        style.Set("a", "9").Set("c", "3");
        Assert.Equal("a=9;b=2;c=3;", style.ToString());
    }

    [Fact]
    public void Set_NumberAndBoolOverloads_AreInvariant()
    {
        var style = new DrawioStyle().Set("strokeWidth", 2.5).Set("dashed", true).Set("rounded", false).Set("size", 12.0);
        Assert.Equal("strokeWidth=2.5;dashed=1;rounded=0;size=12;", style.ToString());
    }

    [Fact]
    public void Set_StripsSeparatorsFromValues()
    {
        var style = new DrawioStyle().Set("fontColor", "#fff;evil=1\n");
        Assert.Equal("fontColor=#fffevil=1;", style.ToString());
        Assert.Equal(1, DrawioStyle.Parse(style.ToString()).Count);
    }

    [Fact]
    public void Set_EmptyKey_Throws()
    {
        Assert.Throws<ArgumentException>(() => new DrawioStyle().Set(" ", "1"));
    }

    [Fact]
    public void Indexer_NullRemoves()
    {
        var style = DrawioStyle.Parse("a=1;b=2;");
        style["a"] = null;
        style["c"] = "3";
        Assert.Equal("b=2;c=3;", style.ToString());
    }

    [Fact]
    public void SetDefault_DoesNotOverride()
    {
        var style = DrawioStyle.Parse("html=1;").SetDefault("html", "0").SetDefault("rounded", "1");
        Assert.Equal("html=1;rounded=1;", style.ToString());
    }

    [Fact]
    public void Remove_ReturnsWhetherKeyExisted()
    {
        var style = DrawioStyle.Parse("a=1;");
        Assert.True(style.Remove("a"));
        Assert.False(style.Remove("a"));
    }

    [Fact]
    public void BaseStyle_AddAndRemove()
    {
        var style = new DrawioStyle("ellipse").AddBaseStyle("ellipse").AddBaseStyle("text");
        Assert.Equal(new[] { "ellipse", "text" }, style.BaseStyles.ToArray());
        Assert.True(style.RemoveBaseStyle("text"));
        Assert.Equal("ellipse;", style.ToString());
    }

    [Theory]
    [InlineData("dashed=1;", true)]
    [InlineData("dashed=true;", true)]
    [InlineData("dashed=0;", false)]
    [InlineData("dashed=;", false)]
    [InlineData("", false)]
    public void IsTrue_FollowsDrawioBooleans(string input, bool expected)
    {
        Assert.Equal(expected, DrawioStyle.Parse(input).IsTrue("dashed"));
    }

    [Theory]
    [InlineData("strokeWidth=3;", 3.0)]
    [InlineData("strokeWidth=1.5;", 1.5)]
    [InlineData("strokeWidth=abc;", null)]
    [InlineData("strokeWidth=NaN;", null)]
    [InlineData("", null)]
    public void GetNumber_ParsesInvariantFiniteNumbers(string input, double? expected)
    {
        Assert.Equal(expected, DrawioStyle.Parse(input).GetNumber("strokeWidth"));
    }

    [Fact]
    public void Merge_LaterWins()
    {
        var style = DrawioStyle.Parse("ellipse;a=1;b=2;").Merge(DrawioStyle.Parse("text;b=3;c=4;"));
        Assert.Equal("ellipse;text;a=1;b=3;c=4;", style.ToString());
    }

    [Fact]
    public void Clone_IsIndependent()
    {
        var original = DrawioStyle.Parse("a=1;");
        var clone = original.Clone().Set("a", "2");
        Assert.Equal("a=1;", original.ToString());
        Assert.Equal("a=2;", clone.ToString());
    }

    [Fact]
    public void ToNormalizedString_IsOrderIndependent_AndIgnoresKeys()
    {
        var a = DrawioStyle.Parse("html=1;rounded=1;exitX=0.5;ellipse;");
        var b = DrawioStyle.Parse("ellipse;rounded=1;html=1;");
        Assert.Equal(b.ToNormalizedString(), a.ToNormalizedString(new[] { "exitX" }));
        Assert.NotEqual(b.ToNormalizedString(), a.ToNormalizedString());
    }

    [Theory]
    [InlineData(12.0, "12")]
    [InlineData(0.5, "0.5")]
    [InlineData(0.125, "0.13")]
    [InlineData(-3.25, "-3.25")]
    [InlineData(-0.001, "0")]
    [InlineData(double.NaN, "0")]
    [InlineData(double.PositiveInfinity, "0")]
    public void FormatNumber_IsInvariantAndCompact(double value, string expected)
    {
        Assert.Equal(expected, DrawioStyle.FormatNumber(value));
    }

    [Fact]
    public void Parse_VeryLongStyle_IsTruncatedNotThrown()
    {
        var input = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"k{i}=v;"));
        var style = DrawioStyle.Parse(input);
        Assert.True(style.Count > 0);
        Assert.True(style.ToString().Length <= DrawioStyle.MaxLength + 16);
    }
}
