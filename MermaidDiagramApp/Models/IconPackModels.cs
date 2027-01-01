using System.Collections.Generic;

namespace MermaidDiagramApp.Models;

public enum IconPackKind { BuiltIn, LocalFolder }

public enum IconCategory { Compute, Storage, Database, Networking, Messaging, Security, Observability, Client, Container, Orchestration, Serverless, Analytics, Generic }

public enum IconInsertMode { NodeWithIcon, ArchitectureService, IconOnNode }

/// <summary>One icon. ArchitectureFallback is "server" | "database" | "disk" | "cloud" | "internet".</summary>
public sealed record IconDefinition(string PackId, string Name, string Title, IReadOnlyList<string> Keywords,
    IconCategory Category, string ViewBox, string SvgBody, string ArchitectureFallback)
{
    public string Id => PackId + ":" + Name;
}

/// <summary>A reusable Mermaid snippet. DiagramKind is a locator type, e.g. "flowchart".</summary>
public sealed record IconMacro(string PackId, string Name, string Title, string Description,
    string DiagramKind, string Template, IReadOnlyList<string> Placeholders)
{
    public string Id => PackId + ":" + Name;
}

public sealed record IconPack(string Id, string DisplayName, IconPackKind Kind, IReadOnlyList<IconDefinition> Icons,
    IReadOnlyList<IconMacro> Macros, string? SourceFolder);

public sealed record IconPackWarning(string RelativePath, string Message);

public sealed record IconPackLoadResult(bool Success, IconPack? Pack, IReadOnlyList<IconPackWarning> Warnings, string? Error);

public sealed record IconInsertRequest(string? DocumentText, bool IsMarkdown, int CaretLine, int CaretColumn,
    IconInsertMode Mode, string IconId, string? Label, string? NodeId, int? DiagramIndex);
