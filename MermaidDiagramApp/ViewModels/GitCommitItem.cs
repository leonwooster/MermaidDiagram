using System;
using System.Globalization;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One row of the Diagram History timeline (<c>DiagramHistoryTimelineList</c>) and of the
/// Before/After commit pickers. Plain pre-formatted strings only, so the DataTemplate binds
/// paths with no converters (CS1503 rule).
/// </summary>
public sealed class GitCommitItem
{
    public GitCommitItem(string hash, string shortHash, string subject, string author, DateTimeOffset date, string pathAtCommit, string metaLine)
    {
        Hash = hash ?? string.Empty;
        ShortHash = shortHash ?? string.Empty;
        Subject = string.IsNullOrWhiteSpace(subject) ? "(no message)" : subject;
        Author = author ?? string.Empty;
        Date = date;
        PathAtCommit = pathAtCommit ?? string.Empty;
        MetaLine = metaLine ?? string.Empty;
    }

    /// <summary>Builds the item for <paramref name="commit"/>; the relative date is measured from <paramref name="now"/>.</summary>
    public static GitCommitItem FromCommit(GitCommitInfo commit, DateTimeOffset now)
    {
        if (commit == null) throw new ArgumentNullException(nameof(commit));
        var meta = string.Join(" · ", commit.ShortHash, commit.Author, V160Display.RelativeDate(commit.Date, now));
        return new GitCommitItem(commit.Hash, commit.ShortHash, commit.Subject, commit.Author, commit.Date, commit.PathAtCommit, meta);
    }

    public string Hash { get; }

    public string ShortHash { get; }

    public string Subject { get; }

    public string Author { get; }

    public DateTimeOffset Date { get; }

    /// <summary>Repository-relative path of the file at this commit (differs from today's path across renames).</summary>
    public string PathAtCommit { get; }

    /// <summary>"a1b2c3d · Ada Lovelace · 3 days ago".</summary>
    public string MetaLine { get; }

    /// <summary>Before/After picker text: "a1b2c3d · subject (2026-12-01)".</summary>
    public string PickerText => $"{ShortHash} · {Subject} ({Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})";

    /// <summary>Report / status label: "a1b2c3d (2026-12-01)".</summary>
    public string ShortLabel => $"{ShortHash} ({Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})";

    public override string ToString() => PickerText;
}
