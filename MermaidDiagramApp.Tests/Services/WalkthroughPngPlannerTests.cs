using System;
using System.IO;
using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class WalkthroughPngPlannerTests
{
    private static WalkthroughDocument Steps(int count, string? intro = null) => new(0, "Flow", intro,
        Enumerable.Range(0, count).Select(i => new WalkthroughStep(i, "Step " + (i + 1), i == 0 ? "First notes\nline 2" : null,
            new[] { WalkthroughTarget.Everything }, Array.Empty<WalkthroughTarget>(), "auto", 0)).ToArray(),
        Array.Empty<string>());

    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "wt-out");

    [Theory]
    [InlineData(1, "flow-step-01.png")]
    [InlineData(5, "flow-step-01.png")]
    [InlineData(9, "flow-step-01.png")]
    [InlineData(10, "flow-step-01.png")]
    [InlineData(99, "flow-step-01.png")]
    [InlineData(100, "flow-step-001.png")]
    [InlineData(200, "flow-step-001.png")]
    public void FirstFileName_ZeroPaddedToTotalWidth(int total, string expected) =>
        Assert.Equal(expected, WalkthroughPngPlanner.Plan(Steps(total), "flow", Folder)[0].FileName);

    [Theory]
    [InlineData(12, 11, "flow-step-12.png")]
    [InlineData(150, 149, "flow-step-150.png")]
    [InlineData(150, 9, "flow-step-010.png")]
    public void LaterFileNames(int total, int index, string expected) =>
        Assert.Equal(expected, WalkthroughPngPlanner.Plan(Steps(total), "flow", Folder)[index].FileName);

    [Fact]
    public void OneFramePerStep_InOrder()
    {
        var frames = WalkthroughPngPlanner.Plan(Steps(3), "flow", Folder);
        Assert.Equal(new[] { 0, 1, 2 }, frames.Select(f => f.Index));
        Assert.Equal(new[] { "Step 1", "Step 2", "Step 3" }, frames.Select(f => f.Title));
    }

    [Fact]
    public void FullPath_CombinesFolder()
    {
        var frame = WalkthroughPngPlanner.Plan(Steps(2), "flow", Folder)[1];
        Assert.Equal(Path.Combine(Folder, "flow-step-02.png"), frame.FullPath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoFolder_FullPathIsFileName(string? folder) =>
        Assert.Equal("flow-step-01.png", WalkthroughPngPlanner.Plan(Steps(1), "flow", folder)[0].FullPath);

    [Fact]
    public void EmptyWalkthrough_NoFrames() => Assert.Empty(WalkthroughPngPlanner.Plan(Steps(0), "flow", Folder));

    [Fact]
    public void NullDocument_Throws() => Assert.Throws<ArgumentNullException>(() => WalkthroughPngPlanner.Plan(null!, "a", Folder));

    [Theory]
    [InlineData("flow", "flow")]
    [InlineData("  spaced  ", "spaced")]
    [InlineData("a/b\\c", "a_b_c")]
    [InlineData("a:b*c?d\"e<f>g|h", "a_b_c_d_e_f_g_h")]
    [InlineData("name.", "name")]
    [InlineData(null, "diagram")]
    [InlineData("", "diagram")]
    [InlineData("   ", "diagram")]
    [InlineData("///", "diagram")]
    [InlineData("Ünïcode ✓", "Ünïcode ✓")]
    public void SanitizeStem(string? stem, string expected) => Assert.Equal(expected, WalkthroughPngPlanner.SanitizeStem(stem));

    [Fact]
    public void SanitizeStem_CapsLength() => Assert.Equal(WalkthroughPngPlanner.MaxStemLength, WalkthroughPngPlanner.SanitizeStem(new string('a', 500)).Length);

    [Fact]
    public void SanitizedStem_UsedInFileNames() =>
        Assert.Equal("a_b-step-01.png", WalkthroughPngPlanner.Plan(Steps(1), "a/b", Folder)[0].FileName);

    [Fact]
    public void NotesFileName() => Assert.Equal("flow-notes.md", WalkthroughPngPlanner.NotesFileName("flow"));

    [Fact]
    public void NotesMarkdown_Layout()
    {
        var md = WalkthroughPngPlanner.BuildNotesMarkdown(Steps(2, intro: "Hello"));
        Assert.Equal("# Flow\n\nHello\n\n## 1. Step 1\n\nFirst notes\nline 2\n\n## 2. Step 2\n", md);
    }

    [Fact]
    public void NotesMarkdown_NoCarriageReturns()
    {
        var doc = Steps(1, intro: "a\r\nb");
        Assert.DoesNotContain("\r", WalkthroughPngPlanner.BuildNotesMarkdown(doc));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 4)]
    [InlineData(9, 4)]
    public void ClampScale(int scale, int expected) => Assert.Equal(expected, WalkthroughPngPlanner.ClampScale(scale));

    [Fact]
    public void DefaultScaleIs2() => Assert.Equal(2, WalkthroughPngPlanner.DefaultScale);
}
