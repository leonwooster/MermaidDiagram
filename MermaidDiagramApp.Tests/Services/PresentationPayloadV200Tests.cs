using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 presentation payload additions (spec §5.4 / C14): per-slide <c>notes</c> and
/// <c>walkthroughs</c> appear only when present, so decks without them serialise byte-identically
/// to the v1.9 implementation (reproduced verbatim below as the reference).
/// </summary>
public sealed class PresentationPayloadV200Tests
{
    /// <summary>The v1.9.0 <c>PresentationModeController.BuildEnterPayloadJson</c>, copied verbatim.</summary>
    private static string V190Payload(SlideDeck deck, int startIndex, string theme, string? baseFilePath, MermaidThemeConfig? preset)
    {
        var slides = deck.Slides.Select(s => new Dictionary<string, object?>
        {
            ["markdown"] = s.Markdown,
            ["startLine"] = s.StartLine,
            ["title"] = s.Title
        }).ToList();

        object? presetValue = null;
        if (preset != null)
        {
            using var document = JsonDocument.Parse(preset.ToJson());
            presetValue = document.RootElement.Clone();
        }

        var clamped = deck.Slides.Count == 0 ? 0 : System.Math.Clamp(startIndex, 0, deck.Slides.Count - 1);
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["slides"] = slides,
            ["startIndex"] = clamped,
            ["title"] = deck.Title,
            ["theme"] = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light",
            ["baseFilePath"] = baseFilePath,
            ["preset"] = presetValue
        });
    }

    public static TheoryData<string, int> Decks => new()
    {
        { "# One\n\nText\n\n---\n\n# Two", 0 },
        { "---\ntitle: Deck </script>\n---\n# A\n\n```mermaid\nflowchart TD\n A --> B\n```\n\nafter", 1 },
        { "Intro\n\n```mermaid\nsequenceDiagram\n A->>B: hi\n```\n\n## Next\n\n```mermaid\nflowchart LR\n X\n```\n\nOutro", 2 },
        { "# H1\n\ntext\n\n# H2\n\nmore <b>html</b> & \"quotes\"", 0 },
        { "Just one slide with <!-- a plain comment -->", 0 },
        { "```mermaid\nflowchart TD\n %% @note an intro note only, no steps\n A\n```", 0 },
        { "```mermaid\nflowchart TD\n A\n %% @stepper is not a step\n```", 0 },
        { "```html\n<!-- notes: inside a fence -->\n```", 0 },
        { "", 0 },
        { "# Unicode ✓ Ünïcode\n\n😀 emoji", 5 }
    };

    [Theory]
    [MemberData(nameof(Decks))]
    public void NoNotesOrSteps_ByteIdenticalToV190(string markdown, int start)
    {
        var deck = SlideSplitter.Split(markdown, ContentType.Markdown);
        Assert.Equal(V190Payload(deck, start, "dark", @"C:\docs\a.md", null),
                     PresentationModeController.BuildEnterPayloadJson(deck, start, "dark", @"C:\docs\a.md", null));
    }

    [Theory]
    [MemberData(nameof(Decks))]
    public void NoNotesOrSteps_ByteIdenticalToV190_WithPreset(string markdown, int start)
    {
        var deck = SlideSplitter.Split(markdown, ContentType.Markdown);
        var preset = MermaidThemeConfigBuilder.ForPreview(ThemePresetService.BuiltIns[1], appIsDark: false);
        Assert.Equal(V190Payload(deck, start, "light", null, preset),
                     PresentationModeController.BuildEnterPayloadJson(deck, start, "light", null, preset));
    }

    [Fact]
    public void MermaidFile_ByteIdenticalToV190()
    {
        var deck = SlideSplitter.Split("flowchart TD\n A --> B", ContentType.Mermaid);
        Assert.Equal(V190Payload(deck, 0, "light", null, null), PresentationModeController.BuildEnterPayloadJson(deck, 0, "light", null, null));
    }

    [Fact]
    public void DiagramsOnlyDeck_ByteIdenticalToV190()
    {
        var deck = SlideSplitter.Split("# A\n\n```mermaid\nflowchart TD\n A\n```\n\n# B\n\n```mermaid\npie\n \"x\" : 1\n```", ContentType.Markdown, diagramsOnly: true);
        Assert.Equal(V190Payload(deck, 1, "dark", null, null), PresentationModeController.BuildEnterPayloadJson(deck, 1, "dark", null, null));
    }

    private static JsonElement Slide(string markdown, int index)
    {
        var deck = SlideSplitter.Split(markdown, ContentType.Markdown);
        using var doc = JsonDocument.Parse(PresentationModeController.BuildEnterPayloadJson(deck, 0, "light", null, null));
        return doc.RootElement.GetProperty("slides")[index].Clone();
    }

    [Fact]
    public void Notes_AddedOnlyToSlidesWithNotes()
    {
        const string md = "# One\n<!-- notes: Speak </script> softly -->\n\n---\n\n# Two";
        var first = Slide(md, 0);
        var second = Slide(md, 1);
        Assert.Equal("Speak </script> softly", first.GetProperty("notes").GetString());
        Assert.False(second.TryGetProperty("notes", out _));
        Assert.Equal(new[] { "markdown", "startLine", "title", "notes" }, first.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Notes_JsonHasNoRawClosingScriptTag()
    {
        var deck = SlideSplitter.Split("# One\n<!-- notes: </script><script>x</script> -->", ContentType.Markdown);
        Assert.DoesNotContain("</script>", PresentationModeController.BuildEnterPayloadJson(deck, 0, "light", null, null));
    }

    [Fact]
    public void Walkthroughs_AddedForDiagramsWithSteps()
    {
        const string md = "# S\n\n```mermaid\nflowchart TD\n A\n```\n\n```mermaid\nflowchart TD\n A --> B\n %% @step title=\"First\" show=A\n %% @note hello\n %% @step show=A>B,B\n```\n\n---\n\n# End";
        var slide = Slide(md, 0);
        var walkthroughs = slide.GetProperty("walkthroughs");
        Assert.Equal(1, walkthroughs.GetArrayLength());
        Assert.Equal(1, walkthroughs[0].GetProperty("diagramOrdinal").GetInt32());
        var steps = walkthroughs[0].GetProperty("steps");
        Assert.Equal(2, steps.GetArrayLength());
        Assert.Equal("First", steps[0].GetProperty("title").GetString());
        Assert.Equal("hello", steps[0].GetProperty("notes").GetString());
        Assert.Equal(3, steps[1].GetProperty("visible").GetArrayLength());
        Assert.False(slide.TryGetProperty("notes", out _));
    }

    [Fact]
    public void Walkthroughs_StepsMatchWalkthroughControllerShape()
    {
        const string code = "flowchart TD\n A --> B\n %% @step show=A zoom=2\n %% @step show=* focus=none zoom=fit";
        var slide = Slide("```mermaid\n" + code + "\n```", 0);
        using var direct = JsonDocument.Parse(WalkthroughController.BuildEnterPayloadJson(WalkthroughDirectiveParser.Parse(code, 0), code, "light", null, false));
        Assert.Equal(direct.RootElement.GetProperty("steps").GetRawText(), slide.GetProperty("walkthroughs")[0].GetProperty("steps").GetRawText());
    }

    [Fact]
    public void NotesAndWalkthroughs_Order()
    {
        var slide = Slide("# T\n<!-- notes: n -->\n\n```mermaid\nflowchart TD\n A\n %% @step show=A\n```", 0);
        Assert.Equal(new[] { "markdown", "startLine", "title", "notes", "walkthroughs" }, slide.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void MermaidFileWithSteps_HasWalkthrough()
    {
        var deck = SlideSplitter.Split("flowchart TD\n A\n %% @step show=A", ContentType.Mermaid);
        using var doc = JsonDocument.Parse(PresentationModeController.BuildEnterPayloadJson(deck, 0, "light", null, null));
        Assert.Equal(0, doc.RootElement.GetProperty("slides")[0].GetProperty("walkthroughs")[0].GetProperty("diagramOrdinal").GetInt32());
    }

    [Fact]
    public void TopLevelShape_Unchanged()
    {
        var deck = SlideSplitter.Split("# T\n<!-- notes: n -->", ContentType.Markdown);
        using var doc = JsonDocument.Parse(PresentationModeController.BuildEnterPayloadJson(deck, 0, "light", null, null));
        Assert.Equal(new[] { "slides", "startIndex", "title", "theme", "baseFilePath", "preset" }, doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
    }

    // ---- presentationState fragments ----

    private static SlideDeck ThreeSlides() => SlideSplitter.Split("# A\n\n---\n\n# B\n\n---\n\n# C", ContentType.Markdown);

    [Fact]
    public void Fragments_NullByDefault()
    {
        var c = new PresentationModeController();
        c.Start(ThreeSlides(), 0, true);
        Assert.Null(c.FragmentStep);
        Assert.Null(c.FragmentStepTotal);
    }

    [Fact]
    public void Fragments_SetWhenPresent_AndRaiseOnStepChange()
    {
        var c = new PresentationModeController();
        c.Start(ThreeSlides(), 0, true);
        var raised = 0;
        c.StateChanged += (_, _) => raised++;
        c.OnStateMessage(0, 3, 1, 1, 4);
        Assert.Equal(1, c.FragmentStep);
        Assert.Equal(4, c.FragmentStepTotal);
        Assert.Equal(1, raised);
        c.OnStateMessage(0, 3, 1, 1, 4);
        Assert.Equal(1, raised);
        c.OnStateMessage(0, 3, 1, 2, 4);
        Assert.Equal(2, raised);
    }

    [Theory]
    [InlineData(null, 4)]
    [InlineData(1, null)]
    [InlineData(4, 4)]
    [InlineData(-1, 4)]
    [InlineData(0, 0)]
    [InlineData(0, 201)]
    public void Fragments_InvalidOrAbsent_Cleared(int? step, int? total)
    {
        var c = new PresentationModeController();
        c.Start(ThreeSlides(), 0, true);
        c.OnStateMessage(0, 3, 1, 0, 2);
        c.OnStateMessage(0, 3, 1, step, total);
        Assert.Null(c.FragmentStep);
        Assert.Null(c.FragmentStepTotal);
    }

    [Fact]
    public void Fragments_ClearedByLegacyStateMessage_GoToAndStop()
    {
        var c = new PresentationModeController();
        c.Start(ThreeSlides(), 0, true);
        c.OnStateMessage(0, 3, 1, 0, 2);
        c.OnStateMessage(0, 3, 1);
        Assert.Null(c.FragmentStep);

        c.OnStateMessage(0, 3, 1, 0, 2);
        c.GoTo(2);
        Assert.Null(c.FragmentStepTotal);

        c.OnStateMessage(2, 3, 9, 1, 2);
        c.Stop();
        Assert.Null(c.FragmentStep);
    }

    [Fact]
    public void Fragments_IgnoredWhenInactive()
    {
        var c = new PresentationModeController();
        c.OnStateMessage(0, 3, 1, 0, 2);
        Assert.Null(c.FragmentStep);
    }

    [Fact]
    public void Fragments_SlideChangeStillTracked()
    {
        var c = new PresentationModeController();
        c.Start(ThreeSlides(), 0, true);
        c.OnStateMessage(2, 3, 11, 0, 3);
        Assert.Equal(2, c.Index);
        Assert.Equal(11, c.LastStartLine);
    }
}
