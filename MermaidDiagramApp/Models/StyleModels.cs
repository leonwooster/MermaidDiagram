using System;
using System.Collections.Generic;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models;

public enum StyleTargetKind { Node, Edge, Subgraph, ClassDef }

public enum StyleApplyMode { NodeOverride, ClassDefinition }

/// <summary>
/// A Mermaid style. All properties optional; null = "not set here". <see cref="Extra"/> keeps unknown
/// CSS pairs verbatim (round-tripped, never edited).
/// </summary>
public sealed record MermaidStyle(
    string? FillColor = null, string? StrokeColor = null, double? StrokeWidth = null,
    string? StrokeDashArray = null, string? TextColor = null, string? FontWeight = null,
    double? BorderRadius = null, string? IconId = null)
{
    public IReadOnlyList<KeyValuePair<string, string>> Extra { get; init; } = Array.Empty<KeyValuePair<string, string>>();

    /// <summary>True when every property is null and there are no extra pairs.</summary>
    public bool IsEmpty =>
        FillColor is null && StrokeColor is null && StrokeWidth is null && StrokeDashArray is null &&
        TextColor is null && FontWeight is null && BorderRadius is null && IconId is null && Extra.Count == 0;
}

public sealed record StyleTarget(StyleTargetKind Kind, string Id, int? EdgeOrdinal = null);

/// <summary><c>classDef a,b fill:…</c></summary>
public sealed record ClassDefDirective(int Line, IReadOnlyList<string> Names, MermaidStyle Style);

/// <summary><c>class A,B cls</c></summary>
public sealed record ClassAssignDirective(int Line, IReadOnlyList<string> Ids, string ClassName);

/// <summary><c>style A fill:…</c></summary>
public sealed record NodeStyleDirective(int Line, string Id, MermaidStyle Style);

/// <summary><c>linkStyle 0,2 …</c> / <c>linkStyle default …</c> (Ordinals null).</summary>
public sealed record LinkStyleDirective(int Line, IReadOnlyList<int>? Ordinals, MermaidStyle Style);

/// <summary><c>%% @icon A aws:lambda</c></summary>
public sealed record IconDirective(int Line, string Id, string IconId);

/// <summary><c>A:::cls</c> (read-only)</summary>
public sealed record InlineClassUse(int Line, string Id, string ClassName);

public sealed record StyleDocument(DiagramBlock Block, IReadOnlyList<ClassDefDirective> ClassDefs,
    IReadOnlyList<ClassAssignDirective> ClassAssignments, IReadOnlyList<NodeStyleDirective> NodeStyles,
    IReadOnlyList<LinkStyleDirective> LinkStyles, IReadOnlyList<IconDirective> Icons,
    IReadOnlyList<InlineClassUse> InlineClasses, int EdgeCount, string? EdgeStylingUnsupportedReason);

public enum StyleValueSource { Default, ClassDefDefault, ClassDef, NodeStyle, LinkStyleDefault, LinkStyle }

public sealed record EffectiveStyle(MermaidStyle Style,
    IReadOnlyDictionary<string, (StyleValueSource Source, int Line, string? ClassName)> Provenance);

public sealed record StyleValidationResult(bool IsValid, IReadOnlyList<(string Field, string Message)> Errors);
