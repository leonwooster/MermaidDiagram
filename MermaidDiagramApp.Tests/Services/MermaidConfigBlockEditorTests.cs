using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The layout config writer (spec §3.2.7): YAML subset editing byte-for-byte outside the managed
/// keys, indentation detection, refusal of flow style / anchors / aliases / tabs / multi-document
/// markers, the JSON5-subset <c>%%{init}%%</c> reader with its round-trip guard, front matter
/// creation, direction edits and invariant numbers.
/// </summary>
public class MermaidConfigBlockEditorTests
{
    private static Dictionary<string, ManagedConfigValue?> Balanced() => new()
    {
        ["layout"] = ManagedConfigValue.String("dagre"),
        ["nodeSpacing"] = ManagedConfigValue.Number(50),
        ["rankSpacing"] = ManagedConfigValue.Number(50),
        ["diagramPadding"] = ManagedConfigValue.Number(16),
        ["curve"] = ManagedConfigValue.String("basis")
    };

    private static Dictionary<string, ManagedConfigValue?> RemoveAll() => new()
    {
        ["layout"] = null, ["nodeSpacing"] = null, ["rankSpacing"] = null, ["diagramPadding"] = null, ["curve"] = null
    };

    private static DiagramBlock Block(string text, bool md = false) => MermaidElementLocator.EnumerateBlocks(text, md)[0];

    /// <summary>Plans <paramref name="desired"/> and returns the edited text (the input when nothing changed).</summary>
    private static string Run(string text, Dictionary<string, ManagedConfigValue?> desired, bool md = false)
    {
        var lines = MarkdownFenceScanner.SplitLines(text);
        var plan = new SingleSourceEditPlan(lines);
        Assert.True(MermaidConfigBlockEditor.TryPlanSettings(lines, Block(text, md), desired, plan, out _, out var error), error);
        var edit = plan.BuildEdit();
        if (edit == null) return text;
        Assert.True(MermaidSourceEditService.MatchesExpected(text, edit));
        return MermaidSourceEditService.Apply(text, edit);
    }

    private static string? Refusal(string text)
    {
        var lines = MarkdownFenceScanner.SplitLines(text);
        var plan = new SingleSourceEditPlan(lines);
        Assert.False(MermaidConfigBlockEditor.TryPlanSettings(lines, Block(text), Balanced(), plan, out _, out var error));
        Assert.Null(plan.BuildEdit());
        return error;
    }

    #region YAML front matter

    [Fact]
    public void Yaml_OtherLinesStayByteIdentical()
    {
        var src = "---\ntitle: Payments\n# comment line\nconfig:\n  theme: dark\n  themeVariables:\n    primaryColor: \"#ff0000\"\n  layout: elk\n---\nflowchart TD\n  A-->B";
        var expected = "---\ntitle: Payments\n# comment line\nconfig:\n  theme: dark\n  themeVariables:\n    primaryColor: \"#ff0000\"\n  layout: dagre\n  flowchart:\n    nodeSpacing: 50\n    rankSpacing: 50\n    diagramPadding: 16\n    curve: basis\n---\nflowchart TD\n  A-->B";
        Assert.Equal(expected, Run(src, Balanced()));
    }

    [Fact]
    public void Yaml_FourSpaceIndentation_Detected()
    {
        var src = "---\nconfig:\n    theme: dark\n---\ngraph LR\n    A-->B";
        var expected = "---\nconfig:\n    theme: dark\n    layout: dagre\n    flowchart:\n        nodeSpacing: 50\n        rankSpacing: 50\n        diagramPadding: 16\n        curve: basis\n---\ngraph LR\n    A-->B";
        Assert.Equal(expected, Run(src, Balanced()));
    }

    [Fact]
    public void Yaml_ExistingFlowchart_ValuesReplacedAndAppended_CommentKept()
    {
        var src = "---\nconfig:\n  flowchart:\n    htmlLabels: true\n    nodeSpacing: 10 # tight\n  theme: base\n---\nflowchart TD\n  A-->B";
        var expected = "---\nconfig:\n  flowchart:\n    htmlLabels: true\n    nodeSpacing: 50 # tight\n    rankSpacing: 50\n    diagramPadding: 16\n    curve: basis\n  theme: base\n  layout: dagre\n---\nflowchart TD\n  A-->B";
        Assert.Equal(expected, Run(src, Balanced()));
    }

    [Fact]
    public void Yaml_QuotedAndEquivalentValues_AreNoChange()
    {
        var src = "---\nconfig:\n  layout: \"dagre\"\n  flowchart:\n    nodeSpacing: 50.0\n    rankSpacing: '50'\n    diagramPadding: 16\n    curve: basis\n---\nflowchart TD\n  A-->B";
        Assert.Equal(src, Run(src, Balanced()));
    }

    [Fact]
    public void Yaml_FrontMatterWithoutConfig_AppendsConfigAfterLastRealLine()
    {
        var src = "---\ntitle: Orders\nsubdiagrams:\n  Pay: pay.mmd\n# trailing comment\n---\nflowchart TD\n  A-->B";
        var expected = "---\ntitle: Orders\nsubdiagrams:\n  Pay: pay.mmd\nconfig:\n  layout: dagre\n  flowchart:\n    nodeSpacing: 50\n    rankSpacing: 50\n    diagramPadding: 16\n    curve: basis\n# trailing comment\n---\nflowchart TD\n  A-->B";
        Assert.Equal(expected, Run(src, Balanced()));
    }

    [Fact]
    public void Yaml_EmptyFrontMatter_GetsConfig()
    {
        var src = "---\n---\nflowchart TD\n  A-->B";
        var expected = "---\nconfig:\n  layout: dagre\n  flowchart:\n    nodeSpacing: 50\n    rankSpacing: 50\n    diagramPadding: 16\n    curve: basis\n---\nflowchart TD\n  A-->B";
        Assert.Equal(expected, Run(src, Balanced()));
    }

    [Fact]
    public void Yaml_BlockScalarUnderConfig_NotMistakenForKeys()
    {
        var src = "---\nconfig:\n  themeCSS: |\n    layout: fake\n    .node { fill: red }\n---\nflowchart TD\n  A-->B";
        var expected = "---\nconfig:\n  themeCSS: |\n    layout: fake\n    .node { fill: red }\n  layout: dagre\n  flowchart:\n    nodeSpacing: 50\n    rankSpacing: 50\n    diagramPadding: 16\n    curve: basis\n---\nflowchart TD\n  A-->B";
        Assert.Equal(expected, Run(src, Balanced()));
    }

    [Fact]
    public void Yaml_FlowStyleOutsideConfig_IsLeftAlone()
    {
        var src = "---\ntags: [a, b]\nconfig:\n  layout: dagre\n---\nflowchart TD\n  A-->B";
        var result = Run(src, Balanced());
        Assert.StartsWith("---\ntags: [a, b]\nconfig:\n  layout: dagre\n  flowchart:\n", result);
    }

    [Theory]
    [InlineData("---\nconfig: { layout: dagre }\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\nconfig:\n  flowchart: {curve: basis}\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\nconfig: &base\n  layout: dagre\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\ndefaults: &d\n  theme: dark\nconfig: *d\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\nconfig:\n\tlayout: dagre\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\nconfig:\n  layout: dagre\n...\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\nconfig:\n  - layout\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\nconfig:\n  <<: *base\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\nconfig:\n  title: \"unterminated\n---\nflowchart TD\n  A-->B")]
    [InlineData("---\nconfig: dagre\n---\nflowchart TD\n  A-->B")]
    public void Yaml_UnsafeConstructs_AreRefused(string src)
    {
        Assert.Equal(MermaidConfigBlockEditor.UnsupportedYamlMessage, Refusal(src));
        Assert.Equal(LayoutConfigKind.Unsupported, MermaidConfigBlockEditor.Locate(MarkdownFenceScanner.SplitLines(src), Block(src)).Kind);
    }

    [Fact]
    public void Yaml_Remove_EmptiedMappingsAndFrontMatterGo()
    {
        var src = "---\nconfig:\n  layout: dagre\n  flowchart:\n    nodeSpacing: 50\n    curve: basis\n---\nflowchart TD\n  A-->B";
        Assert.Equal("flowchart TD\n  A-->B", Run(src, RemoveAll()));
    }

    [Fact]
    public void Yaml_Remove_KeepsOtherKeys()
    {
        var src = "---\ntitle: T\nconfig:\n  theme: dark\n  layout: dagre\n  flowchart:\n    htmlLabels: true\n    nodeSpacing: 50\n---\nflowchart TD\n  A-->B";
        Assert.Equal("---\ntitle: T\nconfig:\n  theme: dark\n  flowchart:\n    htmlLabels: true\n---\nflowchart TD\n  A-->B", Run(src, RemoveAll()));
    }

    [Fact]
    public void Yaml_Remove_EmptiedConfigButOtherTopLevelKeys_KeepsFrontMatter()
    {
        var src = "---\ntitle: T\nconfig:\n  layout: elk\n---\nflowchart TD\n  A-->B";
        Assert.Equal("---\ntitle: T\n---\nflowchart TD\n  A-->B", Run(src, RemoveAll()));
    }

    #endregion

    #region None / init

    [Fact]
    public void None_CreatesFrontMatterTemplate()
    {
        var src = "flowchart TD\n  A-->B";
        var expected = "---\nconfig:\n  layout: dagre\n  flowchart:\n    nodeSpacing: 50\n    rankSpacing: 50\n    diagramPadding: 16\n    curve: basis\n---\nflowchart TD\n  A-->B";
        Assert.Equal(expected, Run(src, Balanced()));
    }

    [Fact]
    public void None_Markdown_CreatedInsideFence()
    {
        var src = "Intro\n\n```mermaid\nflowchart TD\n  A-->B\n```\n";
        var result = Run(src, new Dictionary<string, ManagedConfigValue?> { ["layout"] = ManagedConfigValue.String("dagre") }, md: true);
        Assert.Equal("Intro\n\n```mermaid\n---\nconfig:\n  layout: dagre\n---\nflowchart TD\n  A-->B\n```\n", result);
    }

    [Fact]
    public void None_RemoveIsNoChange()
    {
        var src = "flowchart TD\n  A-->B";
        Assert.Equal(src, Run(src, RemoveAll()));
    }

    [Fact]
    public void Init_SingleLine_KeysAddedInOrder_SingleQuotes()
    {
        var src = "%%{init: {\"theme\": \"dark\"}}%%\nflowchart TD\n  A-->B";
        var expected = "%%{init: {'theme': 'dark', 'layout': 'dagre', 'flowchart': {'nodeSpacing': 50, 'rankSpacing': 50, 'diagramPadding': 16, 'curve': 'basis'}}}%%\nflowchart TD\n  A-->B";
        Assert.Equal(expected, Run(src, Balanced()));
    }

    [Fact]
    public void Init_Json5Forms_UnquotedKeysAndTrailingCommas()
    {
        var src = "%%{ initialize: { theme: 'forest', flowchart: { curve: 'linear', htmlLabels: true, }, } }%%\ngraph LR\n  A-->B";
        var result = Run(src, new Dictionary<string, ManagedConfigValue?> { ["curve"] = ManagedConfigValue.String("step") });
        Assert.Equal("%%{initialize: {'theme': 'forest', 'flowchart': {'curve': 'step', 'htmlLabels': true}}}%%\ngraph LR\n  A-->B", result);
    }

    [Fact]
    public void Init_MultiLine_CollapsedToOneLine()
    {
        var src = "%%{init: {\n  'theme': 'dark',\n  'themeVariables': {'primaryColor': '#f00'}\n}}%%\nflowchart TD\n  A-->B";
        var result = Run(src, new Dictionary<string, ManagedConfigValue?> { ["layout"] = ManagedConfigValue.String("elk") });
        Assert.Equal("%%{init: {'theme': 'dark', 'themeVariables': {'primaryColor': '#f00'}, 'layout': 'elk'}}%%\nflowchart TD\n  A-->B", result);
    }

    [Fact]
    public void Init_AlreadyMatching_NoChange()
    {
        var src = "%%{init: {\"layout\": \"dagre\", \"flowchart\": {\"nodeSpacing\": 50.0, \"rankSpacing\": 50, \"diagramPadding\": 16, \"curve\": \"basis\"}}}%%\nflowchart TD\n  A-->B";
        Assert.Equal(src, Run(src, Balanced()));
    }

    [Theory]
    [InlineData("%%{init: {'theme': 'dark' /* c */}}%%\nflowchart TD\n  A-->B")]
    [InlineData("%%{init: {'theme': }}%%\nflowchart TD\n  A-->B")]
    [InlineData("%%{init: ['x']}%%\nflowchart TD\n  A-->B")]
    public void Init_Unreadable_Refused(string src)
    {
        Assert.Equal(MermaidConfigBlockEditor.UnreadableInitMessage, Refusal(src));
    }

    [Fact]
    public void Init_TwoDirectives_Refused()
    {
        var src = "%%{init: {'theme': 'dark'}}%%\n%%{init: {'look': 'handDrawn'}}%%\nflowchart TD\n  A-->B";
        Assert.Equal(MermaidConfigBlockEditor.MultipleInitMessage, Refusal(src));
    }

    [Fact]
    public void Init_Remove_DeletesEmptiedDirective_OrJustKeys()
    {
        var only = "%%{init: {'layout': 'elk', 'flowchart': {'curve': 'basis'}}}%%\nflowchart TD\n  A-->B";
        Assert.Equal("flowchart TD\n  A-->B", Run(only, RemoveAll()));
        var mixed = "%%{init: {'theme': 'dark', 'flowchart': {'curve': 'basis', 'htmlLabels': false}}}%%\nflowchart TD\n  A-->B";
        Assert.Equal("%%{init: {'theme': 'dark', 'flowchart': {'htmlLabels': false}}}%%\nflowchart TD\n  A-->B", Run(mixed, RemoveAll()));
    }

    [Fact]
    public void BothPresent_EditsInit_KeepsFrontMatter_Warns()
    {
        // R7 (Chrome QA): Mermaid 13 lets %%{init}%% override front matter config, so the init directive is edited
        var src = "---\nconfig:\n  theme: dark\n---\n%%{init: {'theme': 'forest'}}%%\nflowchart TD\n  A-->B";
        var lines = MarkdownFenceScanner.SplitLines(src);
        Assert.Equal(LayoutConfigKind.InitDirective, MermaidConfigBlockEditor.Locate(lines, Block(src)).Kind);
        var plan = new SingleSourceEditPlan(lines);
        Assert.True(MermaidConfigBlockEditor.TryPlanSettings(lines, Block(src), Balanced(), plan, out var warning, out _));
        Assert.Equal(MermaidConfigBlockEditor.BothPresentWarning, warning);
        var result = MermaidSourceEditService.Apply(src, plan.BuildEdit()!);
        Assert.StartsWith("---\nconfig:\n  theme: dark\n---\n%%{init: {'theme': 'forest', 'layout': 'dagre'", result);
        Assert.DoesNotContain("  layout: dagre", result);
    }

    [Fact]
    public void BothPresent_UnreadableInit_EditsFrontMatter_Warns()
    {
        var src = "---\nconfig:\n  theme: dark\n---\n%%{init: {'theme': }}%%\nflowchart TD\n  A-->B";
        var lines = MarkdownFenceScanner.SplitLines(src);
        Assert.Equal(LayoutConfigKind.FrontMatterConfig, MermaidConfigBlockEditor.Locate(lines, Block(src)).Kind);
        var plan = new SingleSourceEditPlan(lines);
        Assert.True(MermaidConfigBlockEditor.TryPlanSettings(lines, Block(src), Balanced(), plan, out var warning, out _));
        Assert.Equal(MermaidConfigBlockEditor.FrontMatterKeptWarning, warning);
        var result = MermaidSourceEditService.Apply(src, plan.BuildEdit()!);
        Assert.StartsWith("---\nconfig:\n  theme: dark\n  layout: dagre\n", result);
    }

    [Fact]
    public void FrontMatterWithoutConfig_AndInit_EditsInit()
    {
        var src = "---\ntitle: T\n---\n%%{init: {'theme': 'forest'}}%%\nflowchart TD\n  A-->B";
        var lines = MarkdownFenceScanner.SplitLines(src);
        Assert.Equal(LayoutConfigKind.InitDirective, MermaidConfigBlockEditor.Locate(lines, Block(src)).Kind);
        var result = Run(src, new Dictionary<string, ManagedConfigValue?> { ["layout"] = ManagedConfigValue.String("dagre") });
        Assert.Equal("---\ntitle: T\n---\n%%{init: {'theme': 'forest', 'layout': 'dagre'}}%%\nflowchart TD\n  A-->B", result);
    }

    #endregion

    #region JSON5 subset

    [Theory]
    [InlineData("{'a': 1}")]
    [InlineData("{\"a\": \"it's\"}")]
    [InlineData("{a: [1, 2, {b: null}], c: true, d: -0.5e3}")]
    [InlineData("{ 'x' : 'y' , }")]
    [InlineData("{'esc': 'a\\'b\\\\c\\n'}")]
    public void Json5_ParsesAndRoundTrips(string text)
    {
        Assert.True(Json5Subset.TryParse(text, out var node));
        Assert.True(Json5Subset.RoundTrips(node!));
    }

    [Theory]
    [InlineData("{'a': 1} x")]
    [InlineData("{'a' 1}")]
    [InlineData("{// c\n'a': 1}")]
    [InlineData("{'a': undefined}")]
    [InlineData("{'a': 'unterminated}")]
    public void Json5_RejectsOutsideTheSubset(string text)
    {
        Assert.False(Json5Subset.TryParse(text, out _));
    }

    [Fact]
    public void Json5_Serialize_UsesSingleQuotes_AndEscapes()
    {
        Assert.True(Json5Subset.TryParse("{\"k\": \"it's \\\\ fine\"}", out var node));
        Assert.Equal("{'k': 'it\\'s \\\\ fine'}", Json5Subset.Serialize(node!));
    }

    [Fact]
    public void Json5_DepthLimit()
    {
        var deep = new string('[', 40) + new string(']', 40);
        Assert.False(Json5Subset.TryParse(deep, out _));
    }

    #endregion

    #region Direction, numbers, locate

    [Theory]
    [InlineData("flowchart TD", "LR", "flowchart LR")]
    [InlineData("graph", "LR", "graph LR")]
    [InlineData("graph TD;", "LR", "graph LR;")]
    [InlineData("flowchart RL %% note", "TB", "flowchart TB %% note")]
    [InlineData("flowchart TD", "TB", "flowchart TD")]
    [InlineData("  graph BT", "LR", "  graph LR")]
    public void Direction_ReplaceOrAppend(string header, string direction, string expected)
    {
        var src = header + "\n  A-->B";
        var lines = MarkdownFenceScanner.SplitLines(src);
        var plan = new SingleSourceEditPlan(lines);
        Assert.True(MermaidConfigBlockEditor.TryPlanDirection(lines, Block(src), direction, plan));
        var edit = plan.BuildEdit();
        Assert.Equal(expected + "\n  A-->B", edit == null ? src : MermaidSourceEditService.Apply(src, edit));
    }

    [Theory]
    [InlineData("flowchart TD", "TB")]
    [InlineData("graph lr", "LR")]
    [InlineData("flowchart", null)]
    [InlineData("graph TDX", null)]
    public void ReadDirection(string header, string? expected)
    {
        Assert.Equal(expected, MermaidConfigBlockEditor.ReadDirection(header));
    }

    [Fact]
    public void Numbers_AreInvariantCulture()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            var result = Run("flowchart TD\n  A-->B", new Dictionary<string, ManagedConfigValue?> { ["nodeSpacing"] = ManagedConfigValue.Number(12.5) });
            Assert.Contains("nodeSpacing: 12.5", result);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("flowchart TD\n  A-->B", LayoutConfigKind.None)]
    [InlineData("---\nconfig:\n  theme: dark\n---\nflowchart TD\n  A-->B", LayoutConfigKind.FrontMatterConfig)]
    [InlineData("---\ntitle: x\n---\nflowchart TD\n  A-->B", LayoutConfigKind.FrontMatterNoConfig)]
    [InlineData("%%{init: {'theme': 'dark'}}%%\nflowchart TD\n  A-->B", LayoutConfigKind.InitDirective)]
    [InlineData("%%{init: {'theme': }}%%\nflowchart TD\n  A-->B", LayoutConfigKind.Unsupported)]
    public void Locate_Kinds(string src, LayoutConfigKind kind)
    {
        Assert.Equal(kind, MermaidConfigBlockEditor.Locate(MarkdownFenceScanner.SplitLines(src), Block(src)).Kind);
    }

    [Fact]
    public void Crlf_IsKept()
    {
        var src = "---\r\nconfig:\r\n  theme: dark\r\n---\r\nflowchart TD\r\n  A-->B\r\n";
        var result = Run(src, new Dictionary<string, ManagedConfigValue?> { ["layout"] = ManagedConfigValue.String("dagre") });
        Assert.Equal("---\r\nconfig:\r\n  theme: dark\r\n  layout: dagre\r\n---\r\nflowchart TD\r\n  A-->B\r\n", result);
    }

    #endregion
}
