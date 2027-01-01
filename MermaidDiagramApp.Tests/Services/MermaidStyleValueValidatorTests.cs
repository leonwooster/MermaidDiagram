using System;
using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Style value validation (spec §3.2.5): every colour form, named colours, numeric ranges, dash
/// arrays, font weights, class names, icon ids and injection attempts; error echo length.
/// </summary>
public class MermaidStyleValueValidatorTests
{
    [Theory]
    [InlineData("#fff")]
    [InlineData("#FFFA")]
    [InlineData("#1f6feb")]
    [InlineData("#1f6feb80")]
    [InlineData("red")]
    [InlineData("RebeccaPurple")]
    [InlineData("transparent")]
    [InlineData("rgb(255,0,0)")]
    [InlineData("rgb( 10 , 20 , 30 )")]
    [InlineData("rgb(100%,50%,0%)")]
    [InlineData("rgba(0,0,0,0.5)")]
    [InlineData("rgba(0,0,0,1)")]
    [InlineData("hsl(120,100%,50%)")]
    [InlineData("hsla(360,0%,100%,0.25)")]
    [InlineData("hsl(90deg,10%,10%)")]
    public void Colors_Accepted(string value)
    {
        Assert.True(MermaidStyleValueValidator.IsValidColor(value));
        Assert.Null(MermaidStyleValueValidator.ValidateColor(value));
    }

    [Theory]
    [InlineData("red;stroke:#000")]
    [InlineData("#12345")]
    [InlineData("#ggg")]
    [InlineData("url(#x)")]
    [InlineData("var(--x)")]
    [InlineData("expression(alert(1))")]
    [InlineData("rgb(300,0,0)")]
    [InlineData("rgb(1,2)")]
    [InlineData("rgba(0,0,0,1.5)")]
    [InlineData("hsl(400,10%,10%)")]
    [InlineData("hsl(10,120%,10%)")]
    [InlineData("hsl(10,10,10)")]
    [InlineData("rgb(-1,0,0)")]
    [InlineData("reddish")]
    [InlineData("#fff\n")]
    [InlineData("none")]
    public void Colors_Rejected(string value)
    {
        Assert.False(MermaidStyleValueValidator.IsValidColor(value));
        Assert.NotNull(MermaidStyleValueValidator.ValidateColor(value));
    }

    [Fact]
    public void NamedColors_Are148_UniqueAndLowerCase()
    {
        var names = MermaidStyleValueValidator.NamedColors;
        Assert.Equal(148, names.Count);
        Assert.Equal(148, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, n => Assert.Equal(n.ToLowerInvariant(), n));
        Assert.All(names, n => Assert.True(MermaidStyleValueValidator.IsValidColor(n)));
        Assert.DoesNotContain("transparent", names);
    }

    [Fact]
    public void CuratedSwatches_AreTwelveDistinctHex()
    {
        var swatches = MermaidStyleValueValidator.CuratedSwatches;
        Assert.Equal(12, swatches.Count);
        Assert.Equal(12, swatches.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(swatches, s => Assert.True(MermaidStyleValueValidator.IsHexColor(s)));
    }

    [Fact]
    public void NullAndEmpty_MeanUnsetOrRemove()
    {
        Assert.Null(MermaidStyleValueValidator.ValidateColor(null));
        Assert.Null(MermaidStyleValueValidator.ValidateColor(""));
        Assert.Null(MermaidStyleValueValidator.ValidateStrokeWidth(null));
        Assert.Null(MermaidStyleValueValidator.ValidateStrokeWidth(double.NaN));
        Assert.Null(MermaidStyleValueValidator.ValidateDashArray(""));
        Assert.True(MermaidStyleValueValidator.Validate(new MermaidStyle(FillColor: "", BorderRadius: double.NaN)).IsValid);
    }

    [Theory]
    [InlineData(0.0, true)]
    [InlineData(2.0, true)]
    [InlineData(2.5, true)]
    [InlineData(20.0, true)]
    [InlineData(-1.0, false)]
    [InlineData(21.0, false)]
    [InlineData(2.25, false)]
    public void StrokeWidth_Range(double value, bool ok)
    {
        Assert.Equal(ok, MermaidStyleValueValidator.ValidateStrokeWidth(value) == null);
    }

    [Fact]
    public void StrokeWidth_Infinity_Rejected()
    {
        Assert.NotNull(MermaidStyleValueValidator.ValidateStrokeWidth(double.PositiveInfinity));
    }

    [Theory]
    [InlineData("2", true, 2.0)]
    [InlineData("2px", true, 2.0)]
    [InlineData(" 1.5 px", true, 1.5)]
    [InlineData("-1", false, 0.0)]
    [InlineData("21", false, 0.0)]
    [InlineData("2em", false, 0.0)]
    [InlineData("", false, 0.0)]
    public void TryParseStrokeWidth(string text, bool ok, double expected)
    {
        Assert.Equal(ok, MermaidStyleValueValidator.TryParseStrokeWidth(text, out var value, out var error));
        if (ok) { Assert.Equal(expected, value); Assert.Null(error); }
        else Assert.NotNull(error);
    }

    [Theory]
    [InlineData("6 4", true)]
    [InlineData("2 3", true)]
    [InlineData("10", true)]
    [InlineData("1 2 3 4 5 6", true)]
    [InlineData("0.5 50", true)]
    [InlineData("5,5", false)]
    [InlineData("5;", false)]
    [InlineData("5  5", false)]
    [InlineData("1 2 3 4 5 6 7", false)]
    [InlineData("51", false)]
    [InlineData("-2 2", false)]
    [InlineData("2.25", false)]
    public void DashArray(string value, bool ok)
    {
        Assert.Equal(ok, MermaidStyleValueValidator.ValidateDashArray(value) == null);
    }

    [Theory]
    [InlineData("normal", true)]
    [InlineData("bold", true)]
    [InlineData("bolder", true)]
    [InlineData("lighter", true)]
    [InlineData("100", true)]
    [InlineData("900", true)]
    [InlineData("150", false)]
    [InlineData("heavy", false)]
    [InlineData("1000", false)]
    public void FontWeight(string value, bool ok)
    {
        Assert.Equal(ok, MermaidStyleValueValidator.ValidateFontWeight(value) == null);
    }

    [Theory]
    [InlineData(0.0, true)]
    [InlineData(8.0, true)]
    [InlineData(50.0, true)]
    [InlineData(-3.0, false)]
    [InlineData(51.0, false)]
    public void BorderRadius(double value, bool ok)
    {
        Assert.Equal(ok, MermaidStyleValueValidator.ValidateBorderRadius(value) == null);
    }

    [Theory]
    [InlineData("critical", true, true)]
    [InlineData("_x-1", true, true)]
    [InlineData("default", false, true)]
    [InlineData("a b", false, false)]
    [InlineData("x;", false, false)]
    [InlineData("1abc", false, false)]
    [InlineData("", false, false)]
    public void ClassNames(string name, bool okForAssignment, bool okForDefinition)
    {
        Assert.Equal(okForAssignment, MermaidStyleValueValidator.ValidateClassName(name, forAssignment: true) == null);
        Assert.Equal(okForDefinition, MermaidStyleValueValidator.ValidateClassName(name, forAssignment: false) == null);
    }

    [Fact]
    public void ClassName_TooLong_Rejected()
    {
        Assert.Null(MermaidStyleValueValidator.ValidateClassName("a" + new string('b', 63), true));
        Assert.NotNull(MermaidStyleValueValidator.ValidateClassName("a" + new string('b', 64), true));
    }

    [Theory]
    [InlineData("aws:lambda", true)]
    [InlineData("k8s:pod-1", true)]
    [InlineData("aws:../x", false)]
    [InlineData("AWS:lambda", false)]
    [InlineData("aws:", false)]
    [InlineData("lambda", false)]
    [InlineData("aws:lambda\n", false)]
    public void IconId_Syntax(string value, bool ok)
    {
        Assert.Equal(ok, MermaidStyleValueValidator.ValidateIconId(value) == null);
    }

    [Fact]
    public void IconId_CatalogLookup()
    {
        Assert.Null(MermaidStyleValueValidator.ValidateIconId("aws:lambda", id => id == "aws:lambda"));
        Assert.NotNull(MermaidStyleValueValidator.ValidateIconId("aws:s3", id => id == "aws:lambda"));
        Assert.NotNull(MermaidStyleValueValidator.ValidateIconId("aws:s3", _ => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData("#fff;stroke:red")]
    [InlineData("#fff,stroke:red")]
    [InlineData("#fff\nstyle B fill:red")]
    [InlineData("#fff %% x")]
    [InlineData("#fff}")]
    [InlineData("\"#fff\"")]
    [InlineData("'#fff'")]
    [InlineData("<script>")]
    public void Injection_InColourFields_Rejected(string value)
    {
        var result = MermaidStyleValueValidator.Validate(new MermaidStyle(FillColor: value, TextColor: value));
        Assert.False(result.IsValid);
        Assert.Equal(new[] { "FillColor", "TextColor" }, result.Errors.Select(e => e.Field));
    }

    [Theory]
    [InlineData("a;b", false)]
    [InlineData("a,b", false)]
    [InlineData("a:b", false)]
    [InlineData("a%%b", false)]
    [InlineData("a{b", false)]
    [InlineData("a`b", false)]
    [InlineData("a\rb", false)]
    [InlineData("Arial", true)]
    [InlineData("12px", true)]
    public void IsSafeValue(string value, bool ok)
    {
        Assert.Equal(ok, MermaidStyleValueValidator.IsSafeValue(value));
    }

    [Fact]
    public void Extra_FromCaller_IsValidated()
    {
        var good = new MermaidStyle { Extra = new[] { new System.Collections.Generic.KeyValuePair<string, string>("font-size", "14px") } };
        var bad = new MermaidStyle { Extra = new[] { new System.Collections.Generic.KeyValuePair<string, string>("font-size", "14px;fill:red") } };
        var badKey = new MermaidStyle { Extra = new[] { new System.Collections.Generic.KeyValuePair<string, string>("a b", "1") } };
        Assert.True(MermaidStyleValueValidator.Validate(good).IsValid);
        Assert.False(MermaidStyleValueValidator.Validate(bad).IsValid);
        Assert.False(MermaidStyleValueValidator.Validate(badKey).IsValid);
    }

    [Fact]
    public void Validate_CollectsErrorsPerField()
    {
        var result = MermaidStyleValueValidator.Validate(new MermaidStyle("bad", "#000", 30, "5,5", "#fff", "heavy", -1, "x"));
        Assert.False(result.IsValid);
        Assert.Equal(new[] { "FillColor", "StrokeWidth", "StrokeDashArray", "FontWeight", "BorderRadius", "IconId" }, result.Errors.Select(e => e.Field));
    }

    [Fact]
    public void Validate_NullStyle_IsValid()
    {
        Assert.True(MermaidStyleValueValidator.Validate(null).IsValid);
        Assert.True(MermaidStyleValueValidator.Validate(new MermaidStyle("#fff", "red", 2, "6 4", "white", "bold", 8, "aws:lambda")).IsValid);
    }

    [Fact]
    public void Errors_NeverEchoMoreThan40Characters()
    {
        var secret = "#" + new string('z', 200);
        var message = MermaidStyleValueValidator.ValidateColor(secret)!;
        Assert.DoesNotContain(new string('z', 40), message);
        Assert.Contains(new string('z', 30), message);
        Assert.True(MermaidStyleValueValidator.Echo(secret).Trim('"').Length <= MermaidStyleValueValidator.MaxEcho);
    }

    [Fact]
    public void Echo_ReplacesControlCharacters()
    {
        Assert.Equal("\"a b\"", MermaidStyleValueValidator.Echo("a\nb"));
    }
}
