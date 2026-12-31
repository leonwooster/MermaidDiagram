using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>workspaceNavigateLink: a link clicked in the preview. <paramref name="Source"/> is <c>markdown</c>, <c>mermaid</c> or <c>window.open</c>.</summary>
public sealed record WorkspaceNavigateLinkMessage(string DocId, string Href, string Source, int? DiagramIndex, string? NodeId);

/// <summary>aiFixRequest: "Fix with AI" on a diagram error. Line/column are Mermaid's (1-based) when known.</summary>
public sealed record AiFixRequestMessage(string DocId, int DiagramIndex, string Error, int? Line, int? Column, int DocLine, int FenceLine);

/// <summary>mermaidValidation: the page's answer to a host parse-check request.</summary>
public sealed record MermaidValidationMessage(string RequestId, bool Ok, string? Error);

/// <summary>
/// Typed, capped readers for the v1.7 workspace / AI page → host messages (§5.3). Every reader
/// returns null when the message has another type or a required field is missing, blank, of the
/// wrong type or out of range. Never throws.
/// </summary>
public static class WorkspaceWebMessages
{
    public const int MaxDocIdLength = 200;
    public const int MaxHrefLength = CrossFileLinkResolverService.MaxTargetLength;
    public const int MaxNodeIdLength = 200;
    public const int MaxErrorLength = 2000;
    public const int MaxRequestIdLength = 64;

    /// <summary>Default <c>source</c> when it is missing or unknown.</summary>
    public const string DefaultSource = "markdown";

    /// <summary>Accepted <c>source</c> values.</summary>
    public static IReadOnlyList<string> Sources { get; } = new[] { "markdown", "mermaid", "window.open" };

    private static readonly Regex RequestIdPattern = new(@"^[A-Za-z0-9-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// workspaceNavigateLink. <c>href</c> is required, non-blank and is rejected (not cut) above
    /// 2048 characters, since a cut link would point somewhere else. <c>docId</c> is cut to 200,
    /// <c>nodeId</c> to 200; a negative or non-numeric <c>diagramIndex</c> becomes null.
    /// </summary>
    public static WorkspaceNavigateLinkMessage? ReadNavigateLink(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.WorkspaceNavigateLink)) return null;
        var docId = ReadCutId(message!, "docId", MaxDocIdLength);
        var href = message!.GetString("href");
        if (docId == null || string.IsNullOrWhiteSpace(href) || href.Length > MaxHrefLength) return null;

        var source = DefaultSource;
        var rawSource = message.GetString("source", 32)?.Trim();
        foreach (var candidate in Sources)
        {
            if (string.Equals(candidate, rawSource, StringComparison.OrdinalIgnoreCase)) source = candidate;
        }

        int? diagramIndex = message.GetInt32("diagramIndex") is int index and >= 0 ? index : null;
        return new WorkspaceNavigateLinkMessage(docId, href, source, diagramIndex, ReadCutId(message, "nodeId", MaxNodeIdLength));
    }

    /// <summary>
    /// aiFixRequest. <c>error</c> is required (non-blank, cut to 2000). <c>line</c> / <c>column</c>
    /// are optional (≥ 1, else null). <c>docLine</c> / <c>fenceLine</c> default to 0 when missing and
    /// must be ≥ 0 numbers when present.
    /// </summary>
    public static AiFixRequestMessage? ReadAiFixRequest(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.AiFixRequest)) return null;
        var docId = ReadCutId(message!, "docId", MaxDocIdLength);
        var index = message!.GetInt32("diagramIndex");
        var error = message.GetString("error", MaxErrorLength);
        if (docId == null || index is not >= 0 || string.IsNullOrWhiteSpace(error)) return null;

        var docLine = ReadOptionalNonNegative(message, "docLine", out var docLineValid);
        var fenceLine = ReadOptionalNonNegative(message, "fenceLine", out var fenceLineValid);
        if (!docLineValid || !fenceLineValid) return null;

        int? line = message.GetInt32("line") is int l and >= 1 ? l : null;
        int? column = message.GetInt32("column") is int c and >= 1 ? c : null;
        return new AiFixRequestMessage(docId, index.Value, error, line, column, docLine, fenceLine);
    }

    /// <summary>
    /// mermaidValidation. <c>requestId</c> must be 1..64 characters of <c>[A-Za-z0-9-]</c> (rejected,
    /// not cut); <c>ok</c> must be a JSON bool (or "true"/"false"); <c>error</c> is optional, cut to 2000.
    /// </summary>
    public static MermaidValidationMessage? ReadMermaidValidation(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.MermaidValidation)) return null;
        var requestId = message!.GetString("requestId")?.Trim();
        if (string.IsNullOrEmpty(requestId) || requestId.Length > MaxRequestIdLength) return null;
        try
        {
            if (!RequestIdPattern.IsMatch(requestId)) return null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        var ok = ReadStrictBool(message, "ok");
        if (ok == null) return null;
        var error = message.GetString("error", MaxErrorLength);
        return new MermaidValidationMessage(requestId, ok.Value, string.IsNullOrWhiteSpace(error) ? null : error);
    }

    /// <summary>A JSON bool or "true"/"false" text; null when missing or junk.</summary>
    internal static bool? ReadStrictBool(WebMessage message, string name)
    {
        if (!message.HasProperty(name)) return null;
        var whenFalse = message.GetBoolean(name, false);
        var whenTrue = message.GetBoolean(name, true);
        return whenFalse == whenTrue ? whenTrue : null; // differs only for junk
    }

    private static int ReadOptionalNonNegative(WebMessage message, string name, out bool valid)
    {
        valid = true;
        if (!message.HasProperty(name)) return 0;
        if (message.GetInt32(name) is int value and >= 0) return value;
        valid = false;
        return 0;
    }

    private static bool Is(WebMessage? message, string type) =>
        message != null && string.Equals(message.Type, type, StringComparison.Ordinal);

    private static string? ReadCutId(WebMessage message, string name, int maxLength)
    {
        var value = message.GetString(name)?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length > maxLength)
        {
            var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
            value = value.Substring(0, length);
        }
        return value;
    }
}
