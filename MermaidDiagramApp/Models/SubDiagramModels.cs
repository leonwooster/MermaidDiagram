using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models;

/// <summary>How a node → child diagram link was written.</summary>
public enum SubDiagramLinkSource { ClickDirective, ClickHrefDirective, FrontMatter, LinkComment }

/// <summary>
/// One node → child link found in a diagram block. Line is 1-based in the document
/// (0 for front matter map entries without a line).
/// </summary>
public sealed record SubDiagramLink(int DiagramIndex, string NodeId, string Target, string? Title,
                                    SubDiagramLinkSource Source, int Line);

public enum SubDiagramLinkState { Ok, Broken, Blocked, NotADiagram }

public sealed record SubDiagramResolution(SubDiagramLinkState State, string? FullPath, string? RelativePath,
                                          int? TargetDiagramIndex, string? Reason);

public sealed record BreadcrumbItem(string Title, string FilePath, string? SourceNodeId, int DiagramIndex, int Depth);

public enum DrillPushOutcome { Pushed, JumpedBackToAncestor, SameDiagram, DepthLimitReached }

public enum DrillAction { Back, Forward, Up, JumpTo }

public enum SubDiagramTemplate { Flowchart, Sequence, Architecture, Blank }

public enum SubDiagramFolderMode { SameFolder, ParentStemSubfolder, Custom }

public sealed record SubDiagramCreateRequest(
    string ParentText, bool IsMarkdown, string? ParentFilePath, string? WorkspaceRoot,
    int DiagramIndex, string NodeId, string Title, string? FileName,
    SubDiagramFolderMode FolderMode, string? CustomFolder, SubDiagramTemplate Template, string ParentTitle);

public sealed record SubDiagramCreationPlan(
    bool Success, string? Error,
    string? ChildFullPath, string? ChildRelativeHref, string? ChildContent,
    SourceEdit? ParentEdit, bool ReplacesExistingLink, string? ClickLine);
