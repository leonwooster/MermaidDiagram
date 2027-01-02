using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>Kind of a git ref listed by <see cref="GitRepositoryService.ListRefsAsync"/>.</summary>
    public enum GitRefKind { Branch, RemoteBranch, Tag }

    /// <summary>A branch, remote branch or tag. <paramref name="Name"/> is the short name ("main", "origin/main", "v1.0").</summary>
    public sealed record GitRefInfo(string Name, GitRefKind Kind, string Hash, bool IsHead);

    /// <summary>One commit of <c>git log</c>. <paramref name="PathAtCommit"/> is set only for path-filtered logs.</summary>
    public sealed record GitCommitSummary(string Hash, string ShortHash, string Author, DateTimeOffset Date,
                                          string Subject, IReadOnlyList<string> Parents, string? PathAtCommit);

    /// <summary>A page of history: optional ref (default HEAD), optional repository-relative path ('/' separators).</summary>
    public sealed record GitLogQuery(string? Ref = null, string? RelativePath = null, int Skip = 0, int MaxCount = 50, bool Follow = true);

    /// <summary>Why a local version was captured.</summary>
    public enum LocalVersionReason { Save, Manual, BeforeAutoFix, BeforeRestore, BeforeWikiPull }

    /// <summary>
    /// A local version ("Local Versions", C3). <paramref name="Id"/> is <c>yyyyMMddTHHmmssfffZ-hash12</c>
    /// (optionally <c>-N</c> for same-millisecond captures); <paramref name="Sha256"/> is the full hex hash of the UTF-8 text.
    /// </summary>
    public sealed record LocalVersionEntry(string Id, string FileKey, DateTimeOffset SavedUtc, string Sha256, int Bytes,
                                           LocalVersionReason Reason, string? Label);

    /// <summary>Retention limits applied by <see cref="LocalVersionStore.Prune"/> (the newest version of a file is always kept).</summary>
    public sealed record LocalVersionRetention(int MaxPerFile = 50, int MaxAgeDays = 90, long MaxTotalBytes = 50L * 1024 * 1024);

    /// <summary>Where a compared version comes from.</summary>
    public enum DiagramVersionKind { WorkingCopy, Disk, GitCommit, GitRef, LocalVersion }

    /// <summary>
    /// A version picker entry / CLI spec. <paramref name="Value"/> is the commit hash, ref name, local version id or
    /// (for <see cref="DiagramVersionKind.Disk"/>) an explicit file path.
    /// </summary>
    public sealed record DiagramVersionRef(DiagramVersionKind Kind, string? Value, string DisplayLabel)
    {
        /// <summary>Git specs: repository-relative path ('/' separators) given in the spec (<c>git:main:docs/a.md</c>); null = the compared file.</summary>
        public string? RelativePath { get; init; }
    }
}
