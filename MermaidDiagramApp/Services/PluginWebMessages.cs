using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>pluginActivated: the plugin registered <paramref name="Registrations"/> in <paramref name="Ms"/> milliseconds.</summary>
public sealed record PluginActivatedMessage(string PluginId, IReadOnlyList<(PluginContributionKind Kind, string Id)> Registrations, int Ms);

/// <summary>pluginActivationFailed. <paramref name="Code"/> is one of <see cref="PluginWebMessages.ActivationFailureCodes"/>.</summary>
public sealed record PluginActivationFailedMessage(string PluginId, string Code, string Message);

/// <summary>An error object from the page (<c>{code, message}</c>).</summary>
public sealed record PluginError(string Code, string Message);

/// <summary>pluginResult. <paramref name="Value"/> is a detached clone (validated per kind by the coordinator).</summary>
public sealed record PluginResultMessage(string CallId, string PluginId, bool Ok, JsonElement? Value, PluginError? Error);

/// <summary>pluginHostRequest. <paramref name="Params"/> is always an object (a detached clone).</summary>
public sealed record PluginHostRequestMessage(string RequestId, string PluginId, string? InvocationId, string Method, JsonElement Params);

/// <summary>pluginFault. <paramref name="Code"/> is one of <see cref="PluginWebMessages.FaultCodes"/>.</summary>
public sealed record PluginFaultMessage(string PluginId, string Code, string Message);

/// <summary>pluginLog.</summary>
public sealed record PluginLogMessage(string PluginId, PluginLogLevel Level, string Message);

/// <summary>pluginOverlayState (status only).</summary>
public sealed record PluginOverlayStateMessage(string PluginId, string OverlayId, int DiagramIndex, int Count);

/// <summary>
/// Typed, capped readers for the v1.9 plugin page → host messages (spec §3.6.5, §9.3). Every reader returns null
/// when the message has another type or a required field is missing, of the wrong type, out of range or not in its
/// enum. Never throws. The readers that need nested JSON (registrations, result values, host request params) take
/// the raw <c>WebMessageAsJson</c> text (objects and string-wrapped objects are both accepted), because
/// <see cref="WebMessage"/> exposes scalars only; the scalar-only readers also accept a parsed <see cref="WebMessage"/>.
/// The host additionally checks that the plugin is loaded and the call / request id is outstanding.
/// </summary>
public static class PluginWebMessages
{
    public const int MaxPluginIdLength = PluginIdRules.MaxIdLength;
    public const int MaxMessageLength = 500;
    public const int MaxRegistrations = 140;
    public const int MaxRequestIdLength = 64;
    public const int MaxErrorCodeLength = 40;
    public const int MaxOverlayCount = 500;
    public const int MaxDiagramIndex = 10000;
    public const int SupportedProtocol = 1;

    /// <summary>Raw result value cap (16 MB); the whole message may carry a little envelope on top.</summary>
    public const int MaxResultValueLength = 16 * 1024 * 1024;

    /// <summary>Cap on the raw JSON text of a result or host request message (value cap + 64 KB envelope).</summary>
    public const int MaxLargeMessageLength = MaxResultValueLength + 64 * 1024;

    /// <summary>Cap on the raw JSON text of every other plugin message.</summary>
    public const int MaxSmallMessageLength = 1024 * 1024;

    public static IReadOnlyList<string> ActivationFailureCodes { get; } = new[] { "timeout", "exception", "undeclared", "protocol", "load" };

    public static IReadOnlyList<string> FaultCodes { get; } = new[] { "timeout", "protocol", "crash", "navigation", "quota" };

    public static IReadOnlyList<string> LogLevels { get; } = new[] { "info", "warn", "error" };

    /// <summary>Registration kind names used by the page (singular, camelCase).</summary>
    public static IReadOnlyList<string> RegistrationKinds { get; } = new[] { "importer", "exporter", "linter", "theme", "iconPack", "command", "overlay" };

    private static readonly Regex RequestIdPattern = new(@"^[A-Za-z0-9-]{1,64}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    // ---- scalar readers (WebMessage or raw JSON) ----

    /// <summary>pluginRuntimeReady: <c>protocol</c> must be 1 → 1; otherwise null.</summary>
    public static int? ReadRuntimeReady(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.PluginRuntimeReady)) return null;
        var protocol = message!.GetInt32("protocol");
        return protocol == SupportedProtocol && IsNumber(message, "protocol") ? protocol : null;
    }

    public static int? ReadRuntimeReady(string? json) => ReadRuntimeReady(ParseSmall(json));

    /// <summary>pluginActivationFailed: code enum, message cut to 500.</summary>
    public static PluginActivationFailedMessage? ReadActivationFailed(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.PluginActivationFailed)) return null;
        var id = ReadPluginId(message!);
        var code = ReadEnum(message!, "code", ActivationFailureCodes);
        if (id == null || code == null) return null;
        return new PluginActivationFailedMessage(id, code, ReadMessage(message!));
    }

    public static PluginActivationFailedMessage? ReadActivationFailed(string? json) => ReadActivationFailed(ParseSmall(json));

    /// <summary>pluginFault: code enum, message cut to 500.</summary>
    public static PluginFaultMessage? ReadFault(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.PluginFault)) return null;
        var id = ReadPluginId(message!);
        var code = ReadEnum(message!, "code", FaultCodes);
        if (id == null || code == null) return null;
        return new PluginFaultMessage(id, code, ReadMessage(message!));
    }

    public static PluginFaultMessage? ReadFault(string? json) => ReadFault(ParseSmall(json));

    /// <summary>pluginLog: level enum (info|warn|error), message cut to 500 (not yet sanitized; use <see cref="PluginLogFilter"/>).</summary>
    public static PluginLogMessage? ReadLog(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.PluginLog)) return null;
        var id = ReadPluginId(message!);
        var level = ReadEnum(message!, "level", LogLevels);
        if (id == null || level == null) return null;
        var parsed = level switch { "warn" => PluginLogLevel.Warning, "error" => PluginLogLevel.Error, _ => PluginLogLevel.Info };
        return new PluginLogMessage(id, parsed, ReadMessage(message!));
    }

    public static PluginLogMessage? ReadLog(string? json) => ReadLog(ParseSmall(json));

    /// <summary>pluginOverlayState: overlayId is a contribution id, diagramIndex ≥ 0, count 0–500.</summary>
    public static PluginOverlayStateMessage? ReadOverlayState(WebMessage? message)
    {
        if (!Is(message, WebMessageTypes.PluginOverlayState)) return null;
        var id = ReadPluginId(message!);
        var overlayId = message!.GetString("overlayId");
        if (id == null || !PluginIdRules.IsValidContributionId(overlayId)) return null;
        if (!IsNumber(message, "diagramIndex") || !IsNumber(message, "count")) return null;
        var index = message.GetInt32("diagramIndex");
        var count = message.GetInt32("count");
        if (index is not int i || i < 0 || i > MaxDiagramIndex) return null;
        if (count is not int c || c < 0 || c > MaxOverlayCount) return null;
        return new PluginOverlayStateMessage(id, overlayId!, i, c);
    }

    public static PluginOverlayStateMessage? ReadOverlayState(string? json) => ReadOverlayState(ParseSmall(json));

    // ---- structured readers (raw JSON) ----

    /// <summary>pluginActivated: registrations [{kind, id}] (≤ 140, kinds enum, contribution-id shape), ms ≥ 0 (missing → 0).</summary>
    public static PluginActivatedMessage? ReadActivated(string? json)
    {
        if (!TryParseRoot(json, MaxSmallMessageLength, WebMessageTypes.PluginActivated, out var root)) return null;
        var id = ReadPluginId(root);
        if (id == null) return null;

        var registrations = new List<(PluginContributionKind, string)>();
        if (root.TryGetProperty("registrations", out var list) && list.ValueKind != JsonValueKind.Null)
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxRegistrations) return null;
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return null;
                var kindText = GetString(item, "kind");
                var contributionId = GetString(item, "id");
                if (!TryParseKind(kindText, out var kind) || !PluginIdRules.IsValidContributionId(contributionId)) return null;
                registrations.Add((kind, contributionId!));
            }
        }

        var ms = 0;
        if (root.TryGetProperty("ms", out var msElement) && msElement.ValueKind != JsonValueKind.Null)
        {
            if (msElement.ValueKind != JsonValueKind.Number || !msElement.TryGetDouble(out var msValue) || double.IsNaN(msValue) || msValue < 0) return null;
            ms = msValue > int.MaxValue ? int.MaxValue : (int)msValue;
        }

        return new PluginActivatedMessage(id, registrations, ms);
    }

    /// <summary>
    /// pluginResult: callId in GUID form, ok boolean, value (any JSON, ≤ 16 MB raw — the message text length is checked
    /// before parsing), error {code ≤ 40, message ≤ 500} (a failed result without one gets <c>plugin-error</c>).
    /// </summary>
    public static PluginResultMessage? ReadResult(string? json)
    {
        if (!TryParseRoot(json, MaxLargeMessageLength, WebMessageTypes.PluginResult, out var root)) return null;
        var id = ReadPluginId(root);
        var callId = GetString(root, "callId");
        if (id == null || callId == null || !Guid.TryParseExact(callId, "D", out _)) return null;
        if (!root.TryGetProperty("ok", out var okElement) || (okElement.ValueKind != JsonValueKind.True && okElement.ValueKind != JsonValueKind.False)) return null;
        var ok = okElement.ValueKind == JsonValueKind.True;

        JsonElement? value = null;
        if (root.TryGetProperty("value", out var valueElement) && valueElement.ValueKind != JsonValueKind.Undefined)
        {
            if (valueElement.GetRawText().Length > MaxResultValueLength) return null;
            value = valueElement.Clone();
        }

        PluginError? error = null;
        if (root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.Object)
        {
            error = ReadError(errorElement);
        }
        if (!ok && error == null) error = new PluginError("plugin-error", string.Empty);

        return new PluginResultMessage(callId.ToLowerInvariant(), id, ok, value, ok ? null : error);
    }

    /// <summary>
    /// pluginHostRequest: requestId ≤ 64 <c>[A-Za-z0-9-]</c>, method in the §3.6.5 set, params an object (missing → {}),
    /// invocationId optional (same shape as requestId).
    /// </summary>
    public static PluginHostRequestMessage? ReadHostRequest(string? json)
    {
        if (!TryParseRoot(json, MaxLargeMessageLength, WebMessageTypes.PluginHostRequest, out var root)) return null;
        var id = ReadPluginId(root);
        var requestId = GetString(root, "requestId");
        var method = GetString(root, "method");
        if (id == null || !IsRequestId(requestId) || !PluginHostMethods.IsKnown(method)) return null;

        string? invocationId = null;
        if (root.TryGetProperty("invocationId", out var invocation) && invocation.ValueKind != JsonValueKind.Null)
        {
            if (invocation.ValueKind != JsonValueKind.String || !IsRequestId(invocation.GetString())) return null;
            invocationId = invocation.GetString();
        }

        JsonElement parameters;
        if (!root.TryGetProperty("params", out var p) || p.ValueKind == JsonValueKind.Null)
        {
            parameters = EmptyObject();
        }
        else if (p.ValueKind == JsonValueKind.Object)
        {
            parameters = p.Clone();
        }
        else
        {
            return null;
        }

        return new PluginHostRequestMessage(requestId!, id, invocationId, method!, parameters);
    }

    /// <summary>Maps a page kind name (<c>importer</c>, <c>iconPack</c>, …) to the model enum.</summary>
    public static bool TryParseKind(string? text, out PluginContributionKind kind)
    {
        switch (text)
        {
            case "importer": kind = PluginContributionKind.Importer; return true;
            case "exporter": kind = PluginContributionKind.Exporter; return true;
            case "linter": kind = PluginContributionKind.Linter; return true;
            case "theme": kind = PluginContributionKind.Theme; return true;
            case "iconPack": kind = PluginContributionKind.IconPack; return true;
            case "command": kind = PluginContributionKind.Command; return true;
            case "overlay": kind = PluginContributionKind.Overlay; return true;
            default: kind = default; return false;
        }
    }

    /// <summary>The page kind name for a model kind (inverse of <see cref="TryParseKind"/>).</summary>
    public static string KindName(PluginContributionKind kind) => kind switch
    {
        PluginContributionKind.Importer => "importer",
        PluginContributionKind.Exporter => "exporter",
        PluginContributionKind.Linter => "linter",
        PluginContributionKind.Theme => "theme",
        PluginContributionKind.IconPack => "iconPack",
        PluginContributionKind.Command => "command",
        _ => "overlay",
    };

    public static bool IsValidPluginId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= MaxPluginIdLength && PluginIdRules.IsValidIdFormat(id);

    // ---- helpers ----

    private static bool Is(WebMessage? message, string type) =>
        message != null && string.Equals(message.Type, type, StringComparison.Ordinal);

    private static WebMessage? ParseSmall(string? json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxSmallMessageLength) return null;
        return WebMessageParser.TryParse(json, out var message) ? message : null;
    }

    private static bool IsNumber(WebMessage message, string name) => message.GetDouble(name).HasValue;

    private static string? ReadPluginId(WebMessage message)
    {
        var id = message.GetString("pluginId");
        return IsValidPluginId(id) ? id : null;
    }

    private static string? ReadPluginId(JsonElement root)
    {
        var id = GetString(root, "pluginId");
        return IsValidPluginId(id) ? id : null;
    }

    private static string? ReadEnum(WebMessage message, string name, IReadOnlyList<string> allowed)
    {
        if (!message.HasProperty(name)) return null;
        var value = message.GetString(name, 64);
        if (value == null) return null;
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, value, StringComparison.Ordinal)) return candidate;
        }
        return null;
    }

    private static string ReadMessage(WebMessage message) => message.GetString("message", MaxMessageLength) ?? string.Empty;

    private static PluginError ReadError(JsonElement error)
    {
        var code = GetString(error, "code");
        if (string.IsNullOrWhiteSpace(code) || code.Length > MaxErrorCodeLength || !IsRequestIdLike(code)) code = "plugin-error";
        var text = GetString(error, "message") ?? string.Empty;
        if (text.Length > MaxMessageLength)
        {
            var length = char.IsHighSurrogate(text[MaxMessageLength - 1]) ? MaxMessageLength - 1 : MaxMessageLength;
            text = text.Substring(0, length);
        }
        return new PluginError(code, text);
    }

    private static bool IsRequestIdLike(string code)
    {
        foreach (var c in code)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || c == '.')) return false;
        }
        return true;
    }

    private static bool IsRequestId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxRequestIdLength) return false;
        try { return RequestIdPattern.IsMatch(value); } catch (RegexMatchTimeoutException) { return false; }
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    /// <summary>Parses an object (or a string holding one) of the given type, after a length check. Never throws.</summary>
    private static bool TryParseRoot(string? json, int maxLength, string type, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(json) || json.Length > maxLength) return false;
        try
        {
            JsonElement parsed;
            using (var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 }))
            {
                parsed = document.RootElement.Clone();
            }
            if (parsed.ValueKind == JsonValueKind.String)
            {
                var inner = parsed.GetString();
                if (string.IsNullOrWhiteSpace(inner) || inner.Length > maxLength) return false;
                using var innerDocument = JsonDocument.Parse(inner, new JsonDocumentOptions { MaxDepth = 64 });
                parsed = innerDocument.RootElement.Clone();
            }
            if (parsed.ValueKind != JsonValueKind.Object) return false;
            if (!string.Equals(GetString(parsed, "type"), type, StringComparison.Ordinal)) return false;
            root = parsed;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
