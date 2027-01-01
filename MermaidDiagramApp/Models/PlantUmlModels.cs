using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Models
{
    /// <summary>The kind of one PlantUML diagram (page), as recognised by <c>PlantUmlDetector</c>.</summary>
    public enum PlantUmlDiagramKind
    {
        Unknown,
        Sequence,
        Class,
        Activity,
        UseCase,
        Component,
        State,
        Er
    }

    /// <summary>Warning codes of the PlantUML converters (spec §7.4, C21).</summary>
    public static class PlantUmlWarningCodes
    {
        /// <summary><c>!include</c>, <c>!includeurl</c>, <c>!import</c>…: refused, never read.</summary>
        public const string Include = "PUML-INCLUDE";

        /// <summary><c>!define</c>, <c>!procedure</c>, <c>!function</c>, variables and other preprocessor lines: dropped.</summary>
        public const string Preprocessor = "PUML-PREPROCESSOR";

        /// <summary><c>skinparam</c>, <c>!theme</c>, <c>&lt;style&gt;</c>, colours: dropped.</summary>
        public const string Styling = "PUML-STYLE";

        /// <summary><c>sprite</c> definitions and sprite references: dropped.</summary>
        public const string Sprite = "PUML-SPRITE";

        /// <summary>A construct converted to the nearest equivalent (e.g. <c>group</c> → <c>opt</c>).</summary>
        public const string Approximated = "PUML-APPROX";

        /// <summary>A statement with no equivalent, dropped.</summary>
        public const string Dropped = "PUML-DROPPED";

        /// <summary>A line that wasn't understood, skipped.</summary>
        public const string Unrecognized = "PUML-UNRECOGNIZED";

        /// <summary>A pattern match timed out (the line is skipped).</summary>
        public const string Timeout = "PUML-TIMEOUT";

        /// <summary>A cap was hit (pages beyond 16 are ignored).</summary>
        public const string Cap = "PUML-CAP";
    }

    /// <summary>One converter warning: a stable <paramref name="Code"/>, the 1-based line in the input (0 when none) and a user message.</summary>
    public sealed record PlantUmlWarning(string Code, int Line, string Message);

    /// <summary>
    /// One PlantUML diagram: the text between <c>@startuml</c> and <c>@enduml</c> (exclusive), or the whole text when
    /// it has no start tag. <paramref name="StartLine"/> is the 1-based line of the first body line in the input.
    /// <paramref name="StartTag"/> is the tag word (<c>uml</c>, <c>mindmap</c>, …; empty for bare text).
    /// </summary>
    public sealed record PlantUmlBlock(int Index, string Name, string StartTag, int StartLine, IReadOnlyList<string> Lines);

    /// <summary>One significant line after comment removal: 1-based input line and trimmed text.</summary>
    public sealed record PlantUmlLine(int Number, string Text);

    /// <summary>Result of <c>PlantUmlDetector.Detect</c> (host method <c>detect</c>).</summary>
    public sealed record PlantUmlDetectResult(bool IsPlantUml, PlantUmlDiagramKind Kind, int PageCount,
                                              IReadOnlyList<PlantUmlDiagramKind> PageKinds, IReadOnlyList<string> PageNames,
                                              bool HasStartTag)
    {
        public static PlantUmlDetectResult None { get; } =
            new(false, PlantUmlDiagramKind.Unknown, 0, Array.Empty<PlantUmlDiagramKind>(), Array.Empty<string>(), false);

        /// <summary>The wire value of <see cref="Kind"/> (<c>sequence</c>, <c>class</c>, <c>activity</c>, <c>usecase</c>, <c>component</c>, <c>state</c>, <c>er</c>, <c>unknown</c>).</summary>
        public string KindName => PlantUmlDiagramKinds.Name(Kind);
    }

    /// <summary>Wire names of <see cref="PlantUmlDiagramKind"/>.</summary>
    public static class PlantUmlDiagramKinds
    {
        public static string Name(PlantUmlDiagramKind kind) => kind switch
        {
            PlantUmlDiagramKind.Sequence => "sequence",
            PlantUmlDiagramKind.Class => "class",
            PlantUmlDiagramKind.Activity => "activity",
            PlantUmlDiagramKind.UseCase => "usecase",
            PlantUmlDiagramKind.Component => "component",
            PlantUmlDiagramKind.State => "state",
            PlantUmlDiagramKind.Er => "er",
            _ => "unknown"
        };

        /// <summary>The Mermaid diagram type a PlantUML kind converts to (<c>flowchart</c> for activity/use case/component).</summary>
        public static string MermaidType(PlantUmlDiagramKind kind) => kind switch
        {
            PlantUmlDiagramKind.Sequence => "sequence",
            PlantUmlDiagramKind.Class => "class",
            PlantUmlDiagramKind.State => "state",
            PlantUmlDiagramKind.Er => "er",
            PlantUmlDiagramKind.Activity or PlantUmlDiagramKind.UseCase or PlantUmlDiagramKind.Component => "flowchart",
            _ => "unknown"
        };
    }

    /// <summary>Options of <c>PlantUmlToMermaidConverter.Convert</c>.</summary>
    public sealed class PlantUmlImportOptions
    {
        /// <summary>0-based page (<c>@startuml</c> block) to convert.</summary>
        public int PageIndex { get; init; }

        /// <summary>Convert every page into one Markdown document (one <c>```mermaid</c> fence per page).</summary>
        public bool AllPages { get; init; }
    }

    /// <summary>Result of a PlantUML → Mermaid conversion. Never null; <see cref="Success"/> false carries <see cref="Error"/>.</summary>
    public sealed class PlantUmlImportResult
    {
        public bool Success { get; init; }

        public string Mermaid { get; init; } = string.Empty;

        public PlantUmlDiagramKind Kind { get; init; }

        public int PageCount { get; init; }

        public int PageIndex { get; init; }

        public IReadOnlyList<string> PageNames { get; init; } = Array.Empty<string>();

        public IReadOnlyList<PlantUmlWarning> Warnings { get; init; } = Array.Empty<PlantUmlWarning>();

        public string? Error { get; init; }

        public static PlantUmlImportResult Fail(string error, IReadOnlyList<PlantUmlWarning>? warnings = null) =>
            new() { Success = false, Error = error, Warnings = warnings ?? Array.Empty<PlantUmlWarning>() };
    }

    /// <summary>Result of a Mermaid → PlantUML conversion. Never null; <see cref="Success"/> false carries <see cref="Error"/>.</summary>
    public sealed class PlantUmlExportResult
    {
        public bool Success { get; init; }

        /// <summary>The PlantUML text, wrapped in <c>@startuml</c>/<c>@enduml</c>, <c>\n</c> line ends, trailing newline.</summary>
        public string PlantUml { get; init; } = string.Empty;

        /// <summary>The Mermaid diagram type that was converted (<c>flowchart</c>, <c>sequence</c>, <c>class</c>, <c>state</c>, <c>er</c>).</summary>
        public string DiagramType { get; init; } = string.Empty;

        /// <summary>The PlantUML flavour written: <c>activity</c>, <c>component</c>, <c>sequence</c>, <c>class</c>, <c>state</c> or <c>er</c>.</summary>
        public string Style { get; init; } = string.Empty;

        public IReadOnlyList<PlantUmlWarning> Warnings { get; init; } = Array.Empty<PlantUmlWarning>();

        public string? Error { get; init; }

        public static PlantUmlExportResult Fail(string error, IReadOnlyList<PlantUmlWarning>? warnings = null) =>
            new() { Success = false, Error = error, Warnings = warnings ?? Array.Empty<PlantUmlWarning>() };
    }
}
