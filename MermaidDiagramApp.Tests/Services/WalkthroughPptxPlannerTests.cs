using System.Security.Cryptography;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 walkthrough → PPTX planning (§5.2): slide order, callout maths, missing frames, notes caps, properties, file names.</summary>
public sealed class WalkthroughPptxPlannerTests
{
    private const string Source = "flowchart LR\n  %% @id checkout-flow\n  A[Gateway] --> B[Orders] --> C[Payments]";
    private static readonly DateTimeOffset Fixed = new(2027, 1, 2, 10, 0, 0, TimeSpan.Zero);

    private static WalkthroughStep Step(int index, string title, string? notes, params WalkthroughTarget[] focus) =>
        new(index, title, notes, new[] { WalkthroughTarget.Everything }, focus, "auto", index + 2);

    private static WalkthroughDocument Doc(string? intro = null) => new(0, "Checkout", intro, new[]
    {
        Step(0, "Gateway", "The gateway receives the order. Then it validates it.", WalkthroughTarget.ForNode("A")),
        Step(1, "", "Orders are queued", WalkthroughTarget.ForEdge("A", "B")),
        Step(2, "Payments", null, WalkthroughTarget.ForNode("C"), WalkthroughTarget.ForMessage(3))
    }, Array.Empty<string>());

    private static byte[] Png(int w, int h) => PptxDeckBuilderServiceTests.FakePng(w, h);

    private static WalkthroughPptxOptions Options(bool callouts = true) =>
        new(null, "Ada", IncludeCallouts: callouts) { Created = Fixed, AppVersion = "2.1.0", DocumentRelativePath = "docs/checkout.md" };

    private static readonly WalkthroughPptxFrame[] Frames =
    {
        new(0, Png(1000, 500), 1000, 500, "<svg xmlns=\"http://www.w3.org/2000/svg\"/>", new PptxFocusBox(100, 50, 200, 100)),
        new(2, Png(1000, 500), 1000, 500, "<svg><script/></svg>", null)
    };

    [Fact]
    public void Slides_FollowTheSteps_WithTitlesBadgesAndFallbacks()
    {
        var deck = WalkthroughPptxPlanner.Plan(Doc(), Source, Frames, Options(), out var deckOptions, out var warnings);
        Assert.Equal("Checkout", deck.Title);
        Assert.Equal("Walkthrough · 3 steps", deck.Subtitle);
        Assert.Equal("Ada", deck.Author);
        Assert.Equal(new[] { "Gateway", "Step 2", "Payments" }, deck.Slides.Select(s => s.Title));
        Assert.Equal(new[] { "1 / 3", "2 / 3", "3 / 3" }, deck.Slides.Select(s => s.StepBadge));
        Assert.Null(deck.Slides[1].Png);
        Assert.Equal(WalkthroughPptxPlanner.MissingFrameText, deck.Slides[1].FallbackText);
        Assert.Contains(warnings, w => w.StartsWith("Step 2:", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.StartsWith("Step 3:", StringComparison.Ordinal) && w.Contains("SVG", StringComparison.Ordinal));
        Assert.NotNull(deck.Slides[0].Svg);
        Assert.Null(deck.Slides[2].Svg);
        Assert.True(deckOptions.IncludeTitleSlide);
        Assert.Equal(Fixed, deckOptions.Created);
    }

    [Fact]
    public void Callout_IsTheFirstSentence_AtTheFocusFractions()
    {
        var deck = WalkthroughPptxPlanner.Plan(Doc(), Source, Frames, Options(), out _);
        var callout = deck.Slides[0].Callout!;
        Assert.Equal("The gateway receives the order.", callout.Text);
        Assert.Equal(0.1, callout.X, 6);
        Assert.Equal(0.1, callout.Y, 6);
        Assert.Equal(0.2, callout.Width, 6);
        Assert.Equal(0.2, callout.Height, 6);
        Assert.Null(deck.Slides[0].Subtitle); // the sentence is in the callout, not repeated
        Assert.Equal("The gateway receives the order. Then it validates it.", deck.Slides[0].Notes);
    }

    [Fact]
    public void WithoutCallouts_TheFirstSentenceBecomesTheSubtitle()
    {
        var deck = WalkthroughPptxPlanner.Plan(Doc(), Source, Frames, Options(callouts: false), out _);
        Assert.Null(deck.Slides[0].Callout);
        Assert.Equal("The gateway receives the order.", deck.Slides[0].Subtitle);
    }

    [Fact]
    public void ToCallout_ClampsToTheFrame()
    {
        var c = WalkthroughPptxPlanner.ToCallout(new PptxFocusBox(-50, 400, 2000, 900), 1000, 500, "t");
        Assert.Equal(0, c.X);
        Assert.Equal(0.8, c.Y, 6);
        Assert.Equal(1, c.Width, 6);
        Assert.Equal(0.2, c.Height, 6);
    }

    [Fact]
    public void AltText_NamesTheFocus()
    {
        var deck = WalkthroughPptxPlanner.Plan(Doc(), Source, Frames, Options(), out _);
        Assert.Equal("Step 1: Gateway. Focus: A.", deck.Slides[0].AltText);
        Assert.Equal("Step 2: Step 2. Focus: A→B.", deck.Slides[1].AltText);
        Assert.Equal("Step 3: Payments. Focus: C, message 3.", deck.Slides[2].AltText);
    }

    [Fact]
    public void Notes_AreCapped_AndSourceIsAppendedWhenAsked()
    {
        var longNotes = string.Join(" ", Enumerable.Repeat("word", 800));
        var doc = new WalkthroughDocument(0, "T", null, new[] { Step(0, "S", longNotes) }, Array.Empty<string>());
        var frames = new[] { new WalkthroughPptxFrame(0, Png(10, 10), 10, 10, null, null) };
        var capped = WalkthroughPptxPlanner.Plan(doc, Source, frames, Options(), out _);
        Assert.True(capped.Slides[0].Notes!.Length <= WalkthroughPptxPlanner.MaxNotesChars);
        Assert.EndsWith("…", capped.Slides[0].Notes);

        var withSource = WalkthroughPptxPlanner.Plan(doc, Source, frames, Options() with { IncludeSourceInNotes = true }, out _);
        Assert.Contains("\n\nSource\nflowchart LR", withSource.Slides[0].Notes);
    }

    [Fact]
    public void CustomProperties_AndIntro()
    {
        WalkthroughPptxPlanner.Plan(Doc("Read me first."), Source, Frames, Options(), out var deckOptions);
        var props = deckOptions.CustomProperties!;
        Assert.Equal("2.1.0", props[PptxCustomProperties.AppVersion]);
        Assert.Equal("checkout-flow", props[PptxCustomProperties.DiagramId]);
        Assert.Equal(PublishContentHasher.Hash(Source), props[PptxCustomProperties.SourceSha256]);
        Assert.Equal("3", props[PptxCustomProperties.WalkthroughSteps]);
        Assert.Equal("docs/checkout.md", props[PptxCustomProperties.SourceFile]);
        Assert.Equal("Read me first.", deckOptions.IntroNotes);

        WalkthroughPptxPlanner.Plan(Doc("Read me first."), Source, Frames, Options() with { IncludeIntroSlide = false }, out var noIntro);
        Assert.Null(noIntro.IntroNotes);
    }

    [Fact]
    public void DiagramId_FallsBackToAPathHash()
    {
        WalkthroughPptxPlanner.Plan(Doc(), "flowchart LR\n A-->B", Frames, Options(), out var deckOptions);
        var expected = "d-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("docs/checkout.md#1"))).ToLowerInvariant()[..12];
        Assert.Equal(expected, deckOptions.CustomProperties![PptxCustomProperties.DiagramId]);
    }

    [Theory]
    [InlineData("First. Second.", "First.")]
    [InlineData("No stop here", "No stop here")]
    [InlineData("Version 2.1 ships! Yay", "Version 2.1 ships!")]
    [InlineData("  multi\n line\r\n text? rest", "multi line text?")]
    [InlineData(null, "")]
    public void FirstSentence(string? notes, string expected) => Assert.Equal(expected, WalkthroughPptxPlanner.FirstSentence(notes));

    [Fact]
    public void FirstSentence_IsCappedAt140WithAnEllipsis()
    {
        var text = WalkthroughPptxPlanner.FirstSentence(string.Join(" ", Enumerable.Repeat("abcdefg", 40)));
        Assert.True(text.Length <= 140);
        Assert.EndsWith("…", text);
    }

    [Theory]
    [InlineData("C:/docs/payments.md", 0, "payments-walkthrough.pptx")]
    [InlineData("/repo/docs/payments.md", 1, "payments-d2-walkthrough.pptx")]
    [InlineData("arch.mmd", 4, "arch-d5-walkthrough.pptx")]
    [InlineData("", 0, "diagram-walkthrough.pptx")]
    public void SuggestFileName(string path, int index, string expected) => Assert.Equal(expected, WalkthroughPptxPlanner.SuggestFileName(path, index));

    [Fact]
    public void PlannedDeck_BuildsAValidPresentation()
    {
        var deck = WalkthroughPptxPlanner.Plan(Doc("Intro."), Source, Frames, Options() with { Theme = PptxThemeStyle.Dark }, out var deckOptions);
        var bytes = PptxDeckBuilderService.Build(deck, deckOptions);
        using var stream = new MemoryStream(bytes);
        using var doc = PresentationDocument.Open(stream, false);
        var errors = new OpenXmlValidator(FileFormatVersions.Office2016).Validate(doc).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}")));
        Assert.Equal(5, doc.PresentationPart!.SlideParts.Count()); // title, intro, 3 steps
        Assert.Equal(bytes, PptxDeckBuilderService.Build(WalkthroughPptxPlanner.Plan(Doc("Intro."), Source, Frames, Options() with { Theme = PptxThemeStyle.Dark }, out var again), again));
    }
}
