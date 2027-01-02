using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Models;

public enum PublishProviderKind { ConfluenceCloud, ConfluenceServer, GitHubPullRequest, Notion, JiraCloud }

/// <summary>v2.1: where a Jira Cloud profile writes the diagram.</summary>
public enum JiraPublishTarget { Comment, DescriptionSection }

public enum PublishSyncState { NeverPublished, UpToDate, OutOfSync, Failed }

public enum PublishErrorKind
{
    None, InvalidConfig, MissingToken, Unauthorized, Forbidden, NotFound, Conflict,
    RateLimited, PayloadTooLarge, Network, Timeout, ServerError, UnexpectedResponse, Cancelled
}

public enum PublishAttachmentFormat { Svg, Png }

/// <summary>A publish target. Never holds a token (tokens live in IPublishSecretStore).</summary>
public sealed record PublishTargetProfile(string Id, string Name, PublishProviderKind Provider)
{
    /// <summary>Confluence / GitHub API base.</summary>
    public string? BaseUrl { get; init; }
    /// <summary>Confluence / Notion.</summary>
    public string? PageId { get; init; }
    /// <summary>Confluence Cloud (not secret).</summary>
    public string? Email { get; init; }
    /// <summary>owner/repo</summary>
    public string? Repository { get; init; }
    public int? PullRequestNumber { get; init; }
    public string? ImageUrlTemplate { get; init; }
    public PublishAttachmentFormat AttachmentFormat { get; init; } = PublishAttachmentFormat.Svg;
    public bool IncludeSource { get; init; } = true;
    public bool IncludeMetadata { get; init; } = true;
    /// <summary>v2.1 Jira Cloud: issue key such as "ARCH-42".</summary>
    public string? IssueKey { get; init; }
    /// <summary>v2.1 Jira Cloud: comment (default) or a section of the issue description.</summary>
    public JiraPublishTarget JiraTarget { get; init; } = JiraPublishTarget.Comment;
    /// <summary>v2.1: embed the <c>%% mdd-wiki</c> round-trip header (opt-in; existing profiles stay unchanged).</summary>
    public bool RoundTripMetadata { get; init; }
}

/// <summary>Per file + diagram + profile sync state. RemoteObjectId = comment id / block id / attachment id.</summary>
public sealed record PublishFileState(string ProfileId, string FileKey, int DiagramIndex, string MarkerId,
    string? RemoteUrl, string? RemoteObjectId, int? RemoteVersion,
    string? LastPublishedHash, DateTimeOffset? LastPublishedUtc, string? LastError, DateTimeOffset? LastAttemptUtc);

public sealed record PublishRequest(PublishTargetProfile Profile, string FileDisplayName, string DiagramTitle,
    string MermaidSource, string? RenderedSvg, byte[]? RenderedPng, string MarkerId, string ContentHash,
    string AppVersion, DateTimeOffset NowUtc)
{
    public override string ToString() =>
        $"PublishRequest {{ Profile = {Profile.Id}, File = {FileDisplayName}, Diagram = {DiagramTitle}, Marker = {MarkerId} }}";
}

/// <summary>One HTTP call a publish would make. Headers have auth redacted; BodyPreview ≤ 8 KB, secrets redacted.</summary>
public sealed record PublishPlannedCall(string Method, string Url, IReadOnlyList<KeyValuePair<string, string>> Headers,
    string? BodyPreview, long? BodyBytes, string Purpose)
{
    public override string ToString() => $"{Method} {Url} ({Purpose})";
}

public sealed record PublishDryRun(bool IsValid, string? Error, IReadOnlyList<PublishPlannedCall> Calls, string Summary);

public sealed record PublishResult(bool Success, PublishErrorKind ErrorKind, string Message, string? RemoteUrl,
    string? RemoteObjectId, int? RemoteVersion, bool Created, TimeSpan? RetryAfter);

public sealed record PublishConnectionTestResult(bool Success, PublishErrorKind ErrorKind, string Message);
