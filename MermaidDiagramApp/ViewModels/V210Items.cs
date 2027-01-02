using System;
using System.Globalization;
using System.Linq;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One row of the Insights Dock Problems list (<c>LintProblemsList</c>, spec §4.8). Display values are pre-formatted
/// for plain-path x:Bind (no converters: CS1503).
/// </summary>
public sealed class LintProblemItem : V180ObservableItem
{
    public LintProblemItem(LintIssue issue, string? fullPath = null)
    {
        Issue = issue ?? throw new ArgumentNullException(nameof(issue));
        FullPath = fullPath;
        Severity = issue.Severity;
        SeverityText = V210Display.SeverityText(issue.Severity);
        RuleId = issue.RuleId;
        RuleName = issue.RuleName;
        Message = issue.Message;
        Line = issue.Line;
        DiagramIndex = issue.DiagramIndex;
        LocationText = V210Display.LintLocationText(issue.Line, issue.DiagramIndex);
        HasFix = issue.FixIds != null && issue.FixIds.Count > 0;
        ElementKey = issue.Elements != null && issue.Elements.Count > 0 ? issue.Elements[0].Key : string.Empty;
        AccessibleName = SeverityText + ", " + RuleId + " " + RuleName + ", " + Message + ", line "
            + Line.ToString(CultureInfo.InvariantCulture) + ", diagram " + DiagramIndex.ToString(CultureInfo.InvariantCulture)
            + (HasFix ? ", fix available" : string.Empty);
    }

    public LintIssue Issue { get; }

    /// <summary>Full path of the document (workspace scope); null for the active document.</summary>
    public string? FullPath { get; }

    public LintSeverity Severity { get; }

    public string SeverityText { get; }

    public string RuleId { get; }

    public string RuleName { get; }

    public string Message { get; }

    public int Line { get; }

    public int DiagramIndex { get; }

    public string LocationText { get; }

    public bool HasFix { get; }

    /// <summary>Key of the first offending element ("n:A", "e:A>B#0"), passed to <c>window.focusLintHotspot</c>.</summary>
    public string ElementKey { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}

/// <summary>One row of the Insights Dock Links list (<c>WorkspaceLinksList</c>, spec §3.5).</summary>
public sealed class WorkspaceLinkItem : V180ObservableItem
{
    public WorkspaceLinkItem(WorkspaceLinkDiagnostic diagnostic)
    {
        Diagnostic = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));
        var d = diagnostic.Detail;
        Severity = diagnostic.Severity;
        SeverityText = V210Display.SeverityText(diagnostic.Severity);
        RuleId = diagnostic.RuleId;
        Message = string.IsNullOrWhiteSpace(d.Message) ? V170Display.BrokenLinkReasonText(d.Reason) : d.Message;
        SourceFullPath = d.SourceFullPath;
        SourceRelativePath = d.SourceRelativePath;
        Line = d.Line;
        Target = d.Target;
        LocationText = d.SourceRelativePath + ":" + d.Line.ToString(CultureInfo.InvariantCulture);
        IsCycle = diagnostic.CyclePath != null && diagnostic.CyclePath.Count > 0;
        AccessibleName = SeverityText + ", " + RuleId + ", " + Message + ", " + LocationText;
    }

    /// <summary>A backlink row (Backlinks scope): an incoming, resolved link to the active file.</summary>
    public WorkspaceLinkItem(WorkspaceGraphEdge backlink, string sourceFullPath, string sourceRelativePath)
    {
        Backlink = backlink ?? throw new ArgumentNullException(nameof(backlink));
        Severity = LintSeverity.Info;
        SeverityText = "Backlink";
        RuleId = string.Empty;
        Message = "Linked from " + sourceRelativePath + " (" + backlink.Link.RawTarget + ")";
        SourceFullPath = sourceFullPath;
        SourceRelativePath = sourceRelativePath;
        Line = backlink.Link.Line;
        Target = backlink.Link.RawTarget;
        LocationText = sourceRelativePath + ":" + Line.ToString(CultureInfo.InvariantCulture);
        AccessibleName = "Backlink, " + Message + ", " + LocationText;
    }

    public WorkspaceLinkDiagnostic? Diagnostic { get; }

    public WorkspaceGraphEdge? Backlink { get; }

    public LintSeverity Severity { get; }

    public string SeverityText { get; }

    public string RuleId { get; }

    public string Message { get; }

    public string SourceFullPath { get; }

    public string SourceRelativePath { get; }

    public int Line { get; }

    public string Target { get; }

    public string LocationText { get; }

    public bool IsCycle { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}

/// <summary>One row of the Insights Dock Changes list (<c>DiffChangesList</c>, spec §7.2).</summary>
public sealed class DiffChangeItem : V180ObservableItem
{
    public DiffChangeItem(StructuralElementChange change, int pairIndex)
    {
        Change = change ?? throw new ArgumentNullException(nameof(change));
        PairIndex = pairIndex;
        ChangeKind = change.Change;
        ChangeText = V210Display.ChangeText(change.Change);
        var label = change.AfterLabel ?? change.BeforeLabel;
        ElementText = V210Display.ElementKindText(change.Kind) + " " + change.Key
            + (!string.IsNullOrEmpty(label) && !string.Equals(label, change.Key, StringComparison.Ordinal) ? " “" + label + "”" : string.Empty);
        var details = V210Display.ElementChangeDetailsText(change.Details);
        if (!string.IsNullOrEmpty(change.RenamedFrom)) details = (details.Length > 0 ? details + ", " : string.Empty) + "renamed from " + change.RenamedFrom;
        if (change.Change == DiagramChangeKind.Modified && change.BeforeLabel != null && change.AfterLabel != null
            && !string.Equals(change.BeforeLabel, change.AfterLabel, StringComparison.Ordinal))
        {
            details = (details.Length > 0 ? details + ": " : string.Empty) + "“" + change.BeforeLabel + "” → “" + change.AfterLabel + "”";
        }
        DetailText = details;
        Line = change.AfterLine ?? change.BeforeLine;
        LineText = Line.HasValue ? "L" + Line.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
        AccessibleName = ChangeText + ", " + ElementText + (DetailText.Length > 0 ? ", " + DetailText : string.Empty)
            + (Line.HasValue ? ", line " + Line.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);
    }

    public StructuralElementChange Change { get; }

    /// <summary>0-based diagram pair index (as in <see cref="StructuralDiagramDiff.PairIndex"/>).</summary>
    public int PairIndex { get; }

    public DiagramChangeKind ChangeKind { get; }

    public string ChangeText { get; }

    public string ElementText { get; }

    public string DetailText { get; }

    public int? Line { get; }

    public string LineText { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}

/// <summary>One entry of the History timeline (commit, local version or working copy; spec §2.8).</summary>
public sealed class LocalVersionItem : V180ObservableItem
{
    public LocalVersionItem(DiagramVersionRef version, DateTimeOffset? when, string subject, DateTimeOffset now, LocalVersionEntry? entry = null)
    {
        Version = version ?? throw new ArgumentNullException(nameof(version));
        Entry = entry;
        When = when;
        Glyph = V210Display.VersionKindGlyph(version.Kind);
        Subject = subject ?? string.Empty;
        KindText = version.Kind switch
        {
            DiagramVersionKind.LocalVersion => entry != null ? V210Display.LocalVersionReasonText(entry.Reason) : "Local version",
            DiagramVersionKind.GitCommit => "Commit",
            DiagramVersionKind.GitRef => "Ref",
            DiagramVersionKind.Disk => "Saved file",
            _ => "Working copy",
        };
        RelativeTimeText = when.HasValue ? V210Display.RelativeTime(when.Value, now) : string.Empty;
        AccessibleName = KindText + (Subject.Length > 0 ? ", " + Subject : string.Empty)
            + (RelativeTimeText.Length > 0 ? ", " + RelativeTimeText : string.Empty);
    }

    public DiagramVersionRef Version { get; }

    public LocalVersionEntry? Entry { get; }

    public DateTimeOffset? When { get; }

    public string Glyph { get; }

    public string KindText { get; }

    public string Subject { get; }

    public string RelativeTimeText { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}

/// <summary>One mdd-wiki block found on a wiki page or in an imported wiki file (WikiSyncDialog, spec §5.7).</summary>
public sealed class WikiBlockItem : V180ObservableItem
{
    public WikiBlockItem(WikiDriftResult result, string providerLabel)
    {
        Result = result ?? throw new ArgumentNullException(nameof(result));
        State = result.State;
        StateGlyph = V210Display.WikiDriftGlyph(result.State);
        StateText = V210Display.WikiDriftText(result.State, providerLabel);
        var header = result.Block?.Header;
        DiagramId = header?.DiagramId ?? string.Empty;
        Title = header != null
            ? "Diagram " + header.DiagramIndex.ToString(CultureInfo.InvariantCulture) + (DiagramId.Length > 0 ? " · " + DiagramId : string.Empty)
            : "Block " + ((result.Block?.Ordinal ?? 0) + 1).ToString(CultureInfo.InvariantCulture);
        DetailsText = "base " + V210Display.ShortHash(result.BaseHash) + " · wiki " + V210Display.ShortHash(result.WikiHash)
            + " · local " + V210Display.ShortHash(result.LocalHash);
        AccessibleName = Title + ", " + StateText;
    }

    public WikiDriftResult Result { get; }

    public WikiDriftState State { get; }

    public string StateGlyph { get; }

    public string StateText { get; }

    public string DiagramId { get; }

    public string Title { get; }

    public string DetailsText { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}
