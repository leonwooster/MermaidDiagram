using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Smart Layout presets (spec §3.2.6): the table, lookup, each preset applied to no config /
/// front matter with and without <c>config:</c> / <c>%%{init}%%</c> single and multi-line / both,
/// the <c>graph</c> keyword, direction replace/append, detection, removal, non-flowchart refusal
/// and the ELK flags (C4, C5); one <see cref="SourceEdit"/> per change.
/// </summary>
public class MermaidLayoutPresetServiceTests
{
    public static readonly TheoryData<string> PresetIds = new()
    {
        "compact", "balanced", "spacious", "swimlane", "elk-hierarchical", "dagre-tb", "dagre-lr"
    };

    private static string Applied(string src, string presetId, bool md = false, int index = 0)
    {
        var result = MermaidLayoutPresetService.ApplyPreset(src, md, index, presetId);
        Assert.True(result.Success, result.ErrorMessage);
        if (result.Edit != null)
        {
            Assert.True(MermaidSourceEditService.MatchesExpected(src, result.Edit));
            Assert.True(result.Edit.RemoveLineCount >= 1);
            Assert.Equal(result.UpdatedSource, MermaidSourceEditService.Apply(src, result.Edit));
        }
        return result.UpdatedSource;
    }

    [Theory]
    [InlineData("compact", "Compact", null, "dagre", 24, 32, 8.0, "basis", false)]
    [InlineData("balanced", "Balanced", null, "dagre", 50, 50, 16.0, "basis", false)]
    [InlineData("spacious", "Spacious", null, "dagre", 90, 110, 24.0, "basis", false)]
    [InlineData("swimlane", "Swimlane", "LR", "dagre", 30, 80, 16.0, "step", false)]
    [InlineData("elk-hierarchical", "ELK Hierarchical", "TB", "elk", 50, 60, 16.0, null, true)]
    [InlineData("dagre-tb", "Dagre TB", "TB", "dagre", 50, 50, null, null, false)]
    [InlineData("dagre-lr", "Dagre LR", "LR", "dagre", 50, 50, null, null, false)]
    public void Presets_MatchTheTable(string id, string name, string? direction, string layout, double node, double rank, double? padding, string? curve, bool elk)
    {
        var preset = MermaidLayoutPresetService.Find(id)!;
        Assert.Equal((name, direction, layout, node, rank, padding, curve, elk, true),
            (preset.DisplayName, preset.Direction, preset.Layout, preset.NodeSpacing, preset.RankSpacing, preset.DiagramPadding, preset.Curve, preset.RequiresElk, preset.IsAvailable));
        Assert.False(string.IsNullOrWhiteSpace(preset.Description));
    }

    [Fact]
    public void GetPresets_SevenInTableOrder()
    {
        Assert.Equal(new[] { "compact", "balanced", "spacious", "swimlane", "elk-hierarchical", "dagre-tb", "dagre-lr" }, MermaidLayoutPresetService.GetPresets().Select(p => p.Id));
        Assert.Single(MermaidLayoutPresetService.GetPresets(), p => p.RequiresElk);
    }

    [Fact]
    public void Find_CaseInsensitive_UnknownNull()
    {
        Assert.Equal("dagre-lr", MermaidLayoutPresetService.Find(" DAGRE-LR ")!.Id);
        Assert.Null(MermaidLayoutPresetService.Find("nope"));
        Assert.Null(MermaidLayoutPresetService.Find(null));
        Assert.Null(MermaidLayoutPresetService.Find(""));
    }

    [Theory]
    [MemberData(nameof(PresetIds))]
    public void EachPreset_NoConfig_AppliesAndIsDetected(string id)
    {
        var updated = Applied("flowchart TD\n  A-->B", id);
        Assert.StartsWith("---\nconfig:\n  layout: ", updated);
        Assert.Equal(id, MermaidLayoutPresetService.DetectPreset(updated, false, 0));
    }

    [Theory]
    [MemberData(nameof(PresetIds))]
    public void EachPreset_FrontMatterConfig_KeepsTheme_AndIsDetected(string id)
    {
        var updated = Applied("---\ntitle: T\nconfig:\n  theme: dark\n---\ngraph TD\n  A-->B", id);
        Assert.StartsWith("---\ntitle: T\nconfig:\n  theme: dark\n", updated);
        Assert.Equal(id, MermaidLayoutPresetService.DetectPreset(updated, false, 0));
    }

    [Theory]
    [MemberData(nameof(PresetIds))]
    public void EachPreset_InitDirective_KeepsTheme_AndIsDetected(string id)
    {
        var updated = Applied("%%{init: {'theme': 'dark'}}%%\nflowchart LR\n  A-->B", id);
        Assert.StartsWith("%%{init: {'theme': 'dark', 'layout': ", updated);
        Assert.Equal(id, MermaidLayoutPresetService.DetectPreset(updated, false, 0));
    }

    [Fact]
    public void FrontMatterWithoutConfig_GetsConfig()
    {
        var updated = Applied("---\ntitle: Orders\n---\nflowchart TD\n  A-->B", "compact");
        Assert.StartsWith("---\ntitle: Orders\nconfig:\n  layout: dagre\n  flowchart:\n    nodeSpacing: 24\n", updated);
    }

    [Fact]
    public void MultiLineInit_Edited()
    {
        var updated = Applied("%%{init: {\n  'theme': 'dark'\n}}%%\nflowchart TD\n  A-->B", "dagre-tb");
        Assert.Equal("%%{init: {'theme': 'dark', 'layout': 'dagre', 'flowchart': {'nodeSpacing': 50, 'rankSpacing': 50}}}%%\nflowchart TD\n  A-->B", updated);
    }

    [Fact]
    public void BothPresent_EditsInit_WarnsInSummary()
    {
        // R7 (Chrome QA): %%{init}%% wins over front matter config in Mermaid 13
        var src = "---\nconfig:\n  theme: dark\n---\n%%{init: {'theme': 'forest'}}%%\nflowchart TD\n  A-->B";
        var result = MermaidLayoutPresetService.ApplyPreset(src, false, 0, "balanced");
        Assert.True(result.Success);
        Assert.StartsWith("---\nconfig:\n  theme: dark\n---\n", result.UpdatedSource);
        Assert.Contains("'layout': 'dagre'", result.UpdatedSource);
        Assert.Contains("'nodeSpacing': 50", result.UpdatedSource);
        Assert.Single(result.Warnings);
        Assert.StartsWith("Applied the Balanced layout (", result.Summary);
        Assert.Equal("balanced", MermaidLayoutPresetService.DetectPreset(result.UpdatedSource, false, 0));
        var removed = MermaidLayoutPresetService.RemoveLayoutSettings(result.UpdatedSource, false, 0);
        Assert.True(removed.Success);
        Assert.Equal("---\nconfig:\n  theme: dark\n---\n%%{init: {'theme': 'forest'}}%%\nflowchart TD\n  A-->B", removed.UpdatedSource);
    }

    [Fact]
    public void Summary_AndSingleContiguousEdit_CoveringConfigAndHeader()
    {
        var src = "---\nconfig:\n  theme: dark\n---\n%% note\ngraph TD\n  A-->B";
        var result = MermaidLayoutPresetService.ApplyPreset(src, false, 0, "swimlane");
        Assert.Equal("Applied the Swimlane layout", result.Summary);
        Assert.Equal(4, result.Edit!.StartLine);
        Assert.Equal("---\nconfig:\n  theme: dark\n  layout: dagre\n  flowchart:\n    nodeSpacing: 30\n    rankSpacing: 80\n    diagramPadding: 16\n    curve: step\n---\n%% note\ngraph LR\n  A-->B", result.UpdatedSource);
        Assert.Equal(4, result.ModifiedLine);
    }

    [Theory]
    [InlineData("graph TD\n  A-->B", "dagre-lr", "graph LR")]
    [InlineData("graph\n  A-->B", "dagre-lr", "graph LR")]
    [InlineData("flowchart LR;\n  A-->B", "elk-hierarchical", "flowchart TB;")]
    [InlineData("flowchart RL\n  A-->B", "balanced", "flowchart RL")]
    [InlineData("flowchart TD\n  A-->B", "dagre-tb", "flowchart TD")]
    public void Direction_ReplacedAppendedOrKept(string src, string id, string header)
    {
        Assert.Contains("\n" + header + "\n", Applied(src, id));
    }

    [Fact]
    public void ReApply_IsNoEdit()
    {
        var once = Applied("flowchart TD\n  A-->B", "spacious");
        var again = MermaidLayoutPresetService.ApplyPreset(once, false, 0, "spacious");
        Assert.True(again.Success);
        Assert.Null(again.Edit);
        Assert.Equal(once, again.UpdatedSource);
        Assert.Equal("The Spacious layout is already applied", again.Summary);
    }

    [Fact]
    public void Switching_ToEngineDefaultPreset_RemovesPaddingAndCurve()
    {
        var balanced = Applied("flowchart TD\n  A-->B", "balanced");
        var tb = Applied(balanced, "dagre-tb");
        Assert.DoesNotContain("diagramPadding", tb);
        Assert.DoesNotContain("curve", tb);
        Assert.Equal("dagre-tb", MermaidLayoutPresetService.DetectPreset(tb, false, 0));
    }

    [Fact]
    public void Elk_WritesOnlyPortableKeys()
    {
        var updated = Applied("flowchart LR\n  A-->B", "elk-hierarchical");
        Assert.Contains("layout: elk", updated);
        foreach (var forbidden in new[] { "mergeEdges", "nodePlacementStrategy", "cycleBreakingStrategy", "elk:", "defaultRenderer", "curve" })
            Assert.DoesNotContain(forbidden, updated);
        Assert.Contains("flowchart TB", updated);
        Assert.True(MermaidLayoutPresetService.Find("elk-hierarchical")!.RequiresElk);
        Assert.False(string.IsNullOrEmpty(MermaidLayoutPresetService.ElkPreviewNote));
    }

    [Fact]
    public void Swimlane_IsADagreRecipe()
    {
        var updated = Applied("flowchart TD\n  A-->B", "swimlane");
        Assert.DoesNotContain("swimlane", updated);
        Assert.Contains("layout: dagre", updated);
        Assert.Contains("curve: step", updated);
    }

    [Fact]
    public void Detect_CustomOrNone_IsNull_ToleranceHalf()
    {
        Assert.Null(MermaidLayoutPresetService.DetectPreset("flowchart TD\n  A-->B", false, 0));
        var custom = "---\nconfig:\n  layout: dagre\n  flowchart:\n    nodeSpacing: 51\n    rankSpacing: 50\n    diagramPadding: 16\n    curve: basis\n---\nflowchart TD\n  A-->B";
        Assert.Null(MermaidLayoutPresetService.DetectPreset(custom, false, 0));
        Assert.Equal("balanced", MermaidLayoutPresetService.DetectPreset(custom.Replace("51", "50.4"), false, 0));
    }

    [Fact]
    public void Detect_DirectionMustMatch()
    {
        var lr = Applied("flowchart TD\n  A-->B", "dagre-lr");
        Assert.Equal("dagre-lr", MermaidLayoutPresetService.DetectPreset(lr, false, 0));
        // Same keys with a TD header are the Dagre TB recipe, not Dagre LR
        Assert.Equal("dagre-tb", MermaidLayoutPresetService.DetectPreset(lr.Replace("flowchart LR", "flowchart TD"), false, 0));
        Assert.Null(MermaidLayoutPresetService.DetectPreset(lr.Replace("flowchart LR", "flowchart BT"), false, 0));
    }

    [Fact]
    public void Remove_RestoresOriginal_DirectionUnchanged()
    {
        var original = "flowchart TD\n  A-->B";
        var applied = Applied(original, "dagre-lr");
        var removed = MermaidLayoutPresetService.RemoveLayoutSettings(applied, false, 0);
        Assert.True(removed.Success);
        Assert.Equal("flowchart LR\n  A-->B", removed.UpdatedSource);
        Assert.Equal("Removed the layout settings", removed.Summary);
        Assert.Null(MermaidLayoutPresetService.DetectPreset(removed.UpdatedSource, false, 0));
    }

    [Fact]
    public void Remove_ViaApplyPresetRemoveId_AndNothingToRemove()
    {
        var applied = Applied("---\ntitle: T\n---\nflowchart TD\n  A-->B", "compact");
        Assert.Equal("---\ntitle: T\n---\nflowchart TD\n  A-->B", Applied(applied, "remove"));
        var none = MermaidLayoutPresetService.RemoveLayoutSettings("flowchart TD\n  A-->B", false, 0);
        Assert.True(none.Success);
        Assert.Null(none.Edit);
    }

    [Theory]
    [InlineData("sequenceDiagram\n  A->>B: hi")]
    [InlineData("classDiagram\n  class A")]
    [InlineData("---\nconfig:\n  theme: dark\n---\nstateDiagram-v2\n  [*] --> A")]
    public void NonFlowchart_Refused(string src)
    {
        var result = MermaidLayoutPresetService.ApplyPreset(src, false, 0, "balanced");
        Assert.False(result.Success);
        Assert.Equal(MermaidLayoutPresetService.NotFlowchartMessage, result.ErrorMessage);
        Assert.False(MermaidLayoutPresetService.RemoveLayoutSettings(src, false, 0).Success);
        Assert.Null(MermaidLayoutPresetService.DetectPreset(src, false, 0));
    }

    [Fact]
    public void UnknownPreset_AndMissingDiagram_Fail()
    {
        Assert.Equal(MermaidLayoutPresetService.UnknownPresetMessage, MermaidLayoutPresetService.ApplyPreset("flowchart TD\n  A-->B", false, 0, "bogus").ErrorMessage);
        Assert.False(MermaidLayoutPresetService.ApplyPreset("flowchart TD\n  A-->B", false, 1, "balanced").Success);
        Assert.False(MermaidLayoutPresetService.ApplyPreset(null, false, 0, "balanced").Success);
    }

    [Fact]
    public void UnsupportedYaml_FailsWithReason()
    {
        var src = "---\nconfig: { layout: dagre }\n---\nflowchart TD\n  A-->B";
        var result = MermaidLayoutPresetService.ApplyPreset(src, false, 0, "balanced");
        Assert.False(result.Success);
        Assert.Equal(MermaidConfigBlockEditor.UnsupportedYamlMessage, result.ErrorMessage);
        Assert.Equal(src, result.UpdatedSource);
    }

    [Fact]
    public void FindConfig_KindsAndLines()
    {
        var fm = MermaidLayoutPresetService.FindConfig("---\nconfig:\n  theme: dark\n---\nflowchart TD\n  A-->B", false, 0);
        Assert.Equal((LayoutConfigKind.FrontMatterConfig, 1, 4), (fm.Kind, fm.StartLine, fm.EndLine));
        var init = MermaidLayoutPresetService.FindConfig("%% c\n%%{init: {'theme': 'dark'}}%%\nflowchart TD\n  A-->B", false, 0);
        Assert.Equal((LayoutConfigKind.InitDirective, 2, 2), (init.Kind, init.StartLine, init.EndLine));
        Assert.Equal(LayoutConfigKind.None, MermaidLayoutPresetService.FindConfig("flowchart TD\n  A-->B", false, 0).Kind);
        var missing = MermaidLayoutPresetService.FindConfig("flowchart TD", false, 4);
        Assert.Equal(LayoutConfigKind.Unsupported, missing.Kind);
        Assert.NotNull(missing.Reason);
    }

    [Fact]
    public void Markdown_SecondBlock_FrontMatterInsideFence()
    {
        var src = "# Doc\n\n```mermaid\ngraph TD\n  X-->Y\n```\n\n```mermaid\n---\nconfig:\n  theme: dark\n---\nflowchart TD\n  A-->B\n```\n";
        var updated = Applied(src, "balanced", md: true, index: 1);
        Assert.StartsWith("# Doc\n\n```mermaid\ngraph TD\n  X-->Y\n```\n\n```mermaid\n---\nconfig:\n  theme: dark\n  layout: dagre\n", updated);
        Assert.EndsWith("curve: basis\n---\nflowchart TD\n  A-->B\n```\n", updated);
        Assert.Equal("balanced", MermaidLayoutPresetService.DetectPreset(updated, true, 1));
        Assert.Null(MermaidLayoutPresetService.DetectPreset(updated, true, 0));
    }

    [Fact]
    public void Crlf_Preserved()
    {
        var updated = Applied("flowchart TD\r\n  A-->B\r\n", "dagre-lr");
        Assert.Equal("---\r\nconfig:\r\n  layout: dagre\r\n  flowchart:\r\n    nodeSpacing: 50\r\n    rankSpacing: 50\r\n---\r\nflowchart LR\r\n  A-->B\r\n", updated);
        Assert.Equal("dagre-lr", MermaidLayoutPresetService.DetectPreset(updated, false, 0));
    }

    [Fact]
    public void Fuzz_NeverThrows_EditsConsistent_ApplyThenDetect()
    {
        var frontMatter = new[]
        {
            "title: T", "config:", "  theme: dark", "  layout: elk", "  flowchart:", "    curve: linear", "    htmlLabels: true", "# note",
            "  themeCSS: |", "    .x { y: z }", "tags: [a]", "config: { a: 1 }", "  - item", "\tbad: tab", "  nodeSpacing: 5", ""
        };
        var inits = new[] { "%%{init: {'theme': 'dark'}}%%", "%%{init: {\"flowchart\": {\"curve\": \"basis\"},}}%%", "%%{init: {bad}}%%", "%%{init: {", "  'theme': 'x'", "}}%%", "%% comment" };
        var headers = new[] { "flowchart TD", "graph", "graph LR;", "flowchart RL %% c", "sequenceDiagram" };
        var random = new System.Random(1806);
        var ids = new[] { "compact", "balanced", "spacious", "swimlane", "elk-hierarchical", "dagre-tb", "dagre-lr", "remove" };
        var applied = 0;
        for (var i = 0; i < 400; i++)
        {
            var lines = new System.Collections.Generic.List<string>();
            if (random.Next(2) == 0)
            {
                lines.Add("---");
                lines.AddRange(Enumerable.Range(0, random.Next(0, 6)).Select(_ => frontMatter[random.Next(frontMatter.Length)]));
                lines.Add("---");
            }
            lines.AddRange(Enumerable.Range(0, random.Next(0, 3)).Select(_ => inits[random.Next(inits.Length)]));
            lines.Add(headers[random.Next(headers.Length)]);
            lines.Add("  A-->B");
            var src = string.Join(random.Next(3) == 0 ? "\r\n" : "\n", lines);
            var id = ids[random.Next(ids.Length)];

            MermaidLayoutPresetService.FindConfig(src, false, 0);
            MermaidLayoutPresetService.DetectPreset(src, false, 0);
            var result = MermaidLayoutPresetService.ApplyPreset(src, false, 0, id);
            if (!result.Success || result.Edit == null)
            {
                Assert.Equal(src, result.UpdatedSource);
                continue;
            }
            applied++;
            Assert.True(MermaidSourceEditService.MatchesExpected(src, result.Edit));
            Assert.Equal(result.UpdatedSource, MermaidSourceEditService.Apply(src, result.Edit));
            if (id != "remove" && !result.Warnings.Any())
                Assert.Equal(id, MermaidLayoutPresetService.DetectPreset(result.UpdatedSource, false, 0));
            var again = MermaidLayoutPresetService.ApplyPreset(result.UpdatedSource, false, 0, id);
            Assert.True(again.Success, again.ErrorMessage);
            Assert.Null(again.Edit);
        }
        Assert.True(applied > 50, $"only {applied} edits");
    }
}
