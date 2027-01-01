using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Models;

/// <summary>The target kinds of a walkthrough step (spec §5.1).</summary>
public static class WalkthroughTargetKinds
{
    public const string Node = "node";
    public const string Cluster = "cluster";
    public const string Edge = "edge";
    public const string Participant = "participant";
    public const string Message = "message";
    public const string All = "all";
}

/// <summary>
/// One thing a walkthrough step shows or focuses. <paramref name="Kind"/> is one of
/// <see cref="WalkthroughTargetKinds"/>. Ids follow Mermaid 13 <c>data-ast</c>:
/// <list type="bullet">
/// <item>node / cluster / participant: <paramref name="Id"/> is the Mermaid id (<c>n:</c>, <c>s:</c>, <c>p:</c>), <paramref name="Occurrence"/> 0;</item>
/// <item>edge: <paramref name="Id"/> is <c>from&gt;to</c>, <paramref name="From"/>/<paramref name="To"/> are set and
/// <paramref name="Occurrence"/> is the 1-based duplicate number (<c>e:from&gt;to#k</c>);</item>
/// <item>message: <paramref name="Id"/> is the 1-based source-order number as text and <paramref name="Occurrence"/> the same number;</item>
/// <item>all: <paramref name="Id"/> is <c>*</c>.</item>
/// </list>
/// </summary>
public sealed record WalkthroughTarget(string Kind, string Id, string? From, string? To, int Occurrence)
{
    /// <summary>The <c>*</c> target (everything).</summary>
    public static WalkthroughTarget Everything { get; } = new(WalkthroughTargetKinds.All, "*", null, null, 0);

    public static WalkthroughTarget ForNode(string id) => new(WalkthroughTargetKinds.Node, id, null, null, 0);

    public static WalkthroughTarget ForCluster(string id) => new(WalkthroughTargetKinds.Cluster, id, null, null, 0);

    public static WalkthroughTarget ForParticipant(string id) => new(WalkthroughTargetKinds.Participant, id, null, null, 0);

    /// <summary>Edge <paramref name="from"/> → <paramref name="to"/>, <paramref name="occurrence"/> 1-based.</summary>
    public static WalkthroughTarget ForEdge(string from, string to, int occurrence = 1) =>
        new(WalkthroughTargetKinds.Edge, from + ">" + to, from, to, System.Math.Max(1, occurrence));

    /// <summary>Sequence message number <paramref name="number"/> (1-based source order).</summary>
    public static WalkthroughTarget ForMessage(int number) =>
        new(WalkthroughTargetKinds.Message, number.ToString(System.Globalization.CultureInfo.InvariantCulture), null, null, number);

    /// <summary>The directive token for this target (<c>A</c>, <c>s:G</c>, <c>A&gt;B#2</c>, <c>p:Alice</c>, <c>m:3</c>, <c>*</c>).</summary>
    public string ToToken() => Kind switch
    {
        WalkthroughTargetKinds.All => "*",
        WalkthroughTargetKinds.Cluster => "s:" + Id,
        WalkthroughTargetKinds.Participant => "p:" + Id,
        WalkthroughTargetKinds.Message => "m:" + Occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture),
        WalkthroughTargetKinds.Edge => From + ">" + To + (Occurrence > 1 ? "#" + Occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty),
        _ => Id
    };

    public override string ToString() => ToToken();
}

/// <summary>
/// One step. <paramref name="Index"/> is 0-based; <paramref name="Visible"/> is cumulative (everything
/// visible in this step, in reveal order); <paramref name="Focus"/> is the spotlight (empty = none);
/// <paramref name="Zoom"/> is <c>auto</c>, <c>fit</c> or a number 1–4 (InvariantCulture);
/// <paramref name="SourceLine"/> is the 1-based line of the <c>%% @step</c> in the diagram source (0 when generated).
/// </summary>
public sealed record WalkthroughStep(int Index, string Title, string? Notes, IReadOnlyList<WalkthroughTarget> Visible,
    IReadOnlyList<WalkthroughTarget> Focus, string Zoom, int SourceLine)
{
    /// <summary>True when the step shows everything.</summary>
    public bool ShowsEverything => Visible.Any(t => t.Kind == WalkthroughTargetKinds.All);
}

/// <summary>
/// The walkthrough of one diagram: <paramref name="DiagramIndex"/> (0-based in the document), a title,
/// notes written before the first step, the steps, and parse warnings (with line numbers).
/// </summary>
public sealed record WalkthroughDocument(int DiagramIndex, string Title, string? IntroNotes, IReadOnlyList<WalkthroughStep> Steps,
    IReadOnlyList<string> Warnings)
{
    public int Count => Steps.Count;

    public bool IsEmpty => Steps.Count == 0;

    /// <summary>True when the walkthrough came from <c>%% @step</c> directives (false for an automatic one).</summary>
    public bool FromDirectives { get; init; }

    /// <summary>The diagram family it was built for (<c>flowchart</c>, <c>sequence</c>, … or <c>diagram</c>).</summary>
    public string DiagramType { get; init; } = "diagram";
}

/// <summary>Auto-stepper options (spec §5.2). <see cref="MaxSteps"/> includes the final "Whole picture" step (clamped 2–200).</summary>
public sealed record WalkthroughAutoOptions
{
    public int MaxSteps { get; init; } = 40;

    public bool GroupBySubgraph { get; init; } = true;
}

/// <summary>Interactive HTML export options (spec §5.6).</summary>
public sealed record WalkthroughExportOptions
{
    /// <summary>Document title (falls back to the walkthrough title).</summary>
    public string? Title { get; init; }

    /// <summary>Mermaid theme name, recorded in the page (informational; the SVG is already rendered).</summary>
    public string Theme { get; init; } = "default";

    public bool IncludeNotes { get; init; } = true;

    /// <summary>Dark page chrome.</summary>
    public bool Dark { get; init; }
}

/// <summary>Result of <see cref="Services.WalkthroughHtmlBuilder.TryBuild"/>; <paramref name="Bytes"/> is the UTF-8 size.</summary>
public sealed record WalkthroughHtmlResult(bool Success, string? Html, string? Error, int Bytes);

/// <summary>One planned PNG of a walkthrough export: 0-based step index, file name, full path and step title.</summary>
public sealed record WalkthroughPngFrame(int Index, string FileName, string FullPath, string Title);
