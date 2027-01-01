using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>The kind of a host-started plugin call (spec §3.6.5 <c>invoke</c>).</summary>
    public enum PluginCallKind { Import, Export, Lint, Command, Overlay }

    /// <summary>An outstanding call. <paramref name="InvocationId"/> is set for command calls (clipboard token).</summary>
    public sealed record PluginCall(
        string CallId, string PluginId, PluginCallKind Kind, string ContributionId, DateTimeOffset Started, DateTimeOffset Deadline, string? InvocationId);

    /// <summary>Why <see cref="PluginRuntimeCoordinator.BeginCall"/> refused a call.</summary>
    public enum PluginCallRefusal { None, InvalidArguments, Busy, Suspended }

    /// <summary>Outcome of <see cref="PluginRuntimeCoordinator.BeginCall"/>.</summary>
    public sealed record PluginCallStart(PluginCall? Call, PluginCallRefusal Refusal, string? Message)
    {
        public bool Started => Call != null;
    }

    public sealed record PluginImportResult(string Mermaid, string? SuggestedName, IReadOnlyList<string> Warnings);

    /// <summary>Exporter output. <paramref name="Bytes"/> is set for <c>encoding: "base64"</c>; otherwise <paramref name="Text"/>.</summary>
    public sealed record PluginExportResult(string? Text, byte[]? Bytes, IReadOnlyList<string> Warnings);

    public enum PluginLintSeverity { Info, Warning, Error }

    /// <summary>A linter diagnostic; <paramref name="Line"/> is 1-based within the diagram source.</summary>
    public sealed record PluginLintDiagnostic(int Line, int? Column, PluginLintSeverity Severity, string Message, string? Code);

    /// <summary>
    /// A completed (or failed / expired) call with the value validated for its kind. Exactly one of the typed results is
    /// set when <see cref="Ok"/> is true (none for commands); <see cref="ErrorCode"/>/<see cref="ErrorMessage"/> otherwise.
    /// </summary>
    public sealed record PluginCallCompletion(PluginCall Call, bool Ok, string? ErrorCode, string? ErrorMessage, IReadOnlyList<string> Warnings)
    {
        public PluginImportResult? Import { get; init; }
        public PluginExportResult? Export { get; init; }
        public IReadOnlyList<PluginLintDiagnostic>? Diagnostics { get; init; }
        public string? OverlayJson { get; init; }
        public int OverlayCount { get; init; }
    }

    /// <summary>A host request the host is working on (10 s round-trip budget).</summary>
    public sealed record PluginPendingHostRequest(string PluginId, string RequestId, string Method, DateTimeOffset Deadline);

    /// <summary>
    /// Host-side bookkeeping for Tier 1 plugins (spec §3.6.7, T6, T7): call ids and deadlines (page limits + a grace so the
    /// page's own watchdog normally reports first), per-plugin concurrency cap (4 running + 32 queued on the page → 36
    /// outstanding), command invocation tokens for the clipboard (10 s, same plugin), host request deadlines (10 s),
    /// fault accounting (3 faults within 10 minutes → suspended until <see cref="ResetFaults"/>), the <c>load</c> /
    /// <c>invoke</c> / <c>reply</c> payload builders, and per-kind result validation. All times come from the injected
    /// clock. Pure (no WebView). Thread-safe. Never throws from public members.
    /// </summary>
    public sealed class PluginRuntimeCoordinator
    {
        public const int ActivationTimeoutMs = 3000;
        public const int CallTimeoutMs = 5000;
        public const int IoCallTimeoutMs = 15000;
        public const int HostGraceMs = 2000;
        public const int HostRequestTimeoutMs = 10000;
        public const int InvocationLifetimeMs = 10000;
        public const int MaxConcurrentCalls = 4;
        public const int MaxQueuedCalls = 32;
        public const int MaxOutstandingCalls = MaxConcurrentCalls + MaxQueuedCalls;
        public const int MaxMessageBytes = 1024 * 1024;
        public const int MaxIoBytes = 16 * 1024 * 1024;
        public const int MaxCodeLength = 2 * 1024 * 1024;
        public const int MaxMermaidLength = 2 * 1024 * 1024;
        public const int MaxSuggestedNameLength = 100;
        public const int MaxExportLength = 16 * 1024 * 1024;
        public const int MaxLintDiagnostics = 200;
        public const int MaxLintMessageLength = 500;
        public const int MaxLintCodeLength = 40;
        public const int MaxOverlayDecorations = 500;
        public const int MaxWarnings = 20;
        public const int MaxWarningLength = 300;
        public const int SuspendFaultCount = 3;
        public static readonly TimeSpan FaultWindow = TimeSpan.FromMinutes(10);

        public const string NotMermaidWarning = "The importer returned text that doesn't look like Mermaid";
        public const string LintTruncatedWarning = "The linter returned more than 200 diagnostics; the rest were dropped.";
        public const string OverlayTruncatedWarning = "The overlay returned more than 500 decorations; the rest were dropped.";
        public const string SuspendedMessage = "Stopped after 3 errors in 10 minutes. Reload to try again.";

        /// <summary>First words of a Mermaid diagram (after front matter, comments and directives).</summary>
        public static IReadOnlyList<string> DiagramKeywords { get; } = new[]
        {
            "flowchart", "graph", "sequenceDiagram", "classDiagram", "classDiagram-v2", "stateDiagram", "stateDiagram-v2",
            "erDiagram", "gantt", "pie", "mindmap", "timeline", "gitGraph", "journey", "quadrantChart", "requirementDiagram",
            "C4Context", "C4Container", "C4Component", "C4Dynamic", "C4Deployment", "sankey-beta", "sankey", "xychart-beta", "xychart",
            "block-beta", "block", "packet-beta", "packet", "kanban", "architecture-beta", "architecture", "radar-beta", "treemap-beta",
            "treemap", "zenuml", "info",
        };

        private readonly object _gate = new();
        private readonly Func<DateTimeOffset> _clock;
        private readonly Dictionary<string, PluginCall> _calls = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string PluginId, DateTimeOffset Expires)> _invocations = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PluginPendingHostRequest> _hostRequests = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<PluginFaultRecord>> _faults = new(StringComparer.Ordinal);
        private readonly HashSet<string> _suspended = new(StringComparer.Ordinal);

        public PluginRuntimeCoordinator(Func<DateTimeOffset>? clock = null)
        {
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            NotifyLimiter = new PluginNotifyRateLimiter(_clock);
        }

        /// <summary>The per-plugin <c>ui.notify</c> limiter to put in <see cref="PluginHostRequestContext"/>.</summary>
        public PluginNotifyRateLimiter NotifyLimiter { get; }

        public DateTimeOffset Now => _clock();

        /// <summary>Page-side time limit for a call kind (command / lint / overlay 5 s, import / export 15 s).</summary>
        public static int PageTimeoutMs(PluginCallKind kind) =>
            kind is PluginCallKind.Import or PluginCallKind.Export ? IoCallTimeoutMs : CallTimeoutMs;

        /// <summary>Host-side deadline offset: page limit + <see cref="HostGraceMs"/>.</summary>
        public static TimeSpan HostTimeout(PluginCallKind kind) => TimeSpan.FromMilliseconds(PageTimeoutMs(kind) + HostGraceMs);

        #region Calls

        /// <summary>
        /// Registers a call and returns its id + deadline. Refused when the plugin is suspended or already has
        /// <see cref="MaxOutstandingCalls"/> outstanding calls (the plugin gets <c>busy</c>). A command call also gets an
        /// invocation token (<see cref="PluginCall.InvocationId"/>).
        /// </summary>
        public PluginCallStart BeginCall(string? pluginId, PluginCallKind kind, string? contributionId, string? contextJson = null)
        {
            if (!PluginWebMessages.IsValidPluginId(pluginId) || !PluginIdRules.IsValidContributionId(contributionId))
            {
                return new PluginCallStart(null, PluginCallRefusal.InvalidArguments, "Unknown plugin or contribution.");
            }

            lock (_gate)
            {
                if (_suspended.Contains(pluginId!))
                {
                    return new PluginCallStart(null, PluginCallRefusal.Suspended, SuspendedMessage);
                }
                if (_calls.Values.Count(c => c.PluginId == pluginId) >= MaxOutstandingCalls)
                {
                    return new PluginCallStart(null, PluginCallRefusal.Busy, "The plugin is busy. Try again in a moment.");
                }

                var now = _clock();
                string? invocation = null;
                if (kind == PluginCallKind.Command)
                {
                    invocation = Guid.NewGuid().ToString("D");
                    _invocations[invocation] = (pluginId!, now.AddMilliseconds(InvocationLifetimeMs));
                }

                var call = new PluginCall(Guid.NewGuid().ToString("D"), pluginId!, kind, contributionId!, now, now + HostTimeout(kind), invocation);
                _calls[call.CallId] = call;
                return new PluginCallStart(call, PluginCallRefusal.None, null);
            }
        }

        public bool IsOutstanding(string? callId)
        {
            if (string.IsNullOrEmpty(callId)) return false;
            lock (_gate) return _calls.ContainsKey(callId);
        }

        public int OutstandingCount(string? pluginId)
        {
            lock (_gate) return _calls.Values.Count(c => c.PluginId == pluginId);
        }

        /// <summary>
        /// Completes an outstanding call with a <c>pluginResult</c>. Null when the call id is unknown or belongs to another
        /// plugin (the message is ignored). A successful result whose value fails validation becomes an error completion
        /// with code <c>invalid-result</c>.
        /// </summary>
        public PluginCallCompletion? Complete(PluginResultMessage? result)
        {
            if (result == null) return null;
            PluginCall call;
            lock (_gate)
            {
                if (!_calls.TryGetValue(result.CallId, out var found) || !string.Equals(found.PluginId, result.PluginId, StringComparison.Ordinal))
                {
                    return null;
                }
                call = found;
                _calls.Remove(result.CallId);
            }

            try
            {
                if (!result.Ok)
                {
                    var error = result.Error ?? new PluginError("plugin-error", string.Empty);
                    return new PluginCallCompletion(call, false, error.Code, error.Message, Array.Empty<string>());
                }
                return ValidateResult(call, result.Value);
            }
            catch (Exception)
            {
                return new PluginCallCompletion(call, false, "invalid-result", "The plugin returned a result the app couldn't read.", Array.Empty<string>());
            }
        }

        /// <summary>Removes and returns calls past their deadline (as <c>timeout</c> completions).</summary>
        public IReadOnlyList<PluginCallCompletion> Expire(DateTimeOffset? now = null)
        {
            var at = now ?? _clock();
            var expired = new List<PluginCallCompletion>();
            lock (_gate)
            {
                foreach (var call in _calls.Values.Where(c => c.Deadline <= at).ToList())
                {
                    _calls.Remove(call.CallId);
                    expired.Add(new PluginCallCompletion(call, false, PluginHostErrorCodes.Timeout, "The plugin didn't answer in time.", Array.Empty<string>()));
                }
                foreach (var pair in _invocations.Where(p => p.Value.Expires <= at).ToList()) _invocations.Remove(pair.Key);
            }
            return expired;
        }

        /// <summary>Unload / reload / fault: fails every outstanding call, host request and invocation of the plugin.</summary>
        public IReadOnlyList<PluginCallCompletion> CancelAll(string? pluginId)
        {
            var cancelled = new List<PluginCallCompletion>();
            if (string.IsNullOrEmpty(pluginId)) return cancelled;
            lock (_gate)
            {
                foreach (var call in _calls.Values.Where(c => c.PluginId == pluginId).ToList())
                {
                    _calls.Remove(call.CallId);
                    cancelled.Add(new PluginCallCompletion(call, false, PluginHostErrorCodes.Cancelled, "The plugin was stopped.", Array.Empty<string>()));
                }
                foreach (var key in _invocations.Where(p => p.Value.PluginId == pluginId).Select(p => p.Key).ToList()) _invocations.Remove(key);
                foreach (var key in _hostRequests.Where(p => p.Value.PluginId == pluginId).Select(p => p.Key).ToList()) _hostRequests.Remove(key);
            }
            return cancelled;
        }

        #endregion

        #region Invocations (clipboard tokens)

        /// <summary>A fresh invocation token for a user-initiated command of <paramref name="pluginId"/> (valid 10 s).</summary>
        public string BeginInvocation(string pluginId)
        {
            var id = Guid.NewGuid().ToString("D");
            lock (_gate) _invocations[id] = (pluginId ?? string.Empty, _clock().AddMilliseconds(InvocationLifetimeMs));
            return id;
        }

        /// <summary>True when <paramref name="invocationId"/> was issued to <paramref name="pluginId"/> less than 10 s before <paramref name="now"/>.</summary>
        public bool IsLiveInvocation(string? pluginId, string? invocationId, DateTimeOffset? now = null)
        {
            if (string.IsNullOrEmpty(pluginId) || string.IsNullOrEmpty(invocationId)) return false;
            var at = now ?? _clock();
            lock (_gate)
            {
                return _invocations.TryGetValue(invocationId, out var entry)
                    && string.Equals(entry.PluginId, pluginId, StringComparison.Ordinal)
                    && at < entry.Expires;
            }
        }

        public void EndInvocation(string? invocationId)
        {
            if (string.IsNullOrEmpty(invocationId)) return;
            lock (_gate) _invocations.Remove(invocationId);
        }

        /// <summary>A validator context for one host request of <paramref name="pluginId"/> (wires invocation + notify limits).</summary>
        public PluginHostRequestContext CreateRequestContext(string pluginId, IReadOnlyCollection<string> grantedPermissions, string? activeDocId,
            string? invocationId = null, Func<string, int, string?>? getDiagramSource = null, IReadOnlyCollection<string>? knownServices = null) =>
            new(pluginId, grantedPermissions, activeDocId, invocationId,
                id => IsLiveInvocation(pluginId, id), NotifyLimiter, getDiagramSource, knownServices);

        #endregion

        #region Host requests

        /// <summary>Tracks a host request (10 s budget). False for a duplicate or malformed id.</summary>
        public bool BeginHostRequest(string? pluginId, string? requestId, string? method)
        {
            if (string.IsNullOrEmpty(pluginId) || string.IsNullOrEmpty(requestId)) return false;
            var key = pluginId + "\n" + requestId;
            lock (_gate)
            {
                if (_hostRequests.ContainsKey(key)) return false;
                _hostRequests[key] = new PluginPendingHostRequest(pluginId, requestId, method ?? string.Empty, _clock().AddMilliseconds(HostRequestTimeoutMs));
                return true;
            }
        }

        /// <summary>Stops tracking a host request; false when it was unknown (already expired or answered).</summary>
        public bool EndHostRequest(string? pluginId, string? requestId)
        {
            if (string.IsNullOrEmpty(pluginId) || string.IsNullOrEmpty(requestId)) return false;
            lock (_gate) return _hostRequests.Remove(pluginId + "\n" + requestId);
        }

        /// <summary>Removes and returns host requests past their 10 s budget (the host replies <c>timeout</c>).</summary>
        public IReadOnlyList<PluginPendingHostRequest> ExpireHostRequests(DateTimeOffset? now = null)
        {
            var at = now ?? _clock();
            lock (_gate)
            {
                var expired = _hostRequests.Where(p => p.Value.Deadline <= at).ToList();
                foreach (var pair in expired) _hostRequests.Remove(pair.Key);
                return expired.Select(p => p.Value).ToList();
            }
        }

        #endregion

        #region Faults

        /// <summary>
        /// Records a fault (<paramref name="code"/> only, no message) and returns true when the plugin is now suspended
        /// (≥ 3 faults within 10 minutes). Outstanding calls are not touched (call <see cref="CancelAll"/>).
        /// </summary>
        public bool RecordFault(string? pluginId, string? code, DateTimeOffset? now = null)
        {
            if (string.IsNullOrEmpty(pluginId)) return false;
            var at = now ?? _clock();
            var safeCode = string.IsNullOrWhiteSpace(code) ? "error" : (code.Length > 40 ? code.Substring(0, 40) : code);
            lock (_gate)
            {
                if (!_faults.TryGetValue(pluginId, out var list))
                {
                    list = new List<PluginFaultRecord>();
                    _faults[pluginId] = list;
                }
                list.Add(new PluginFaultRecord(at, safeCode));
                list.RemoveAll(f => at - f.Utc > FaultWindow || f.Utc > at);
                // keep the last few for display / persistence
                if (list.Count > SuspendFaultCount) list.RemoveRange(0, list.Count - SuspendFaultCount);
                if (list.Count >= SuspendFaultCount) _suspended.Add(pluginId);
                return _suspended.Contains(pluginId);
            }
        }

        public bool IsSuspended(string? pluginId)
        {
            if (string.IsNullOrEmpty(pluginId)) return false;
            lock (_gate) return _suspended.Contains(pluginId);
        }

        /// <summary>Faults of the last 10 minutes (at most 3, oldest first).</summary>
        public IReadOnlyList<PluginFaultRecord> GetRecentFaults(string? pluginId, DateTimeOffset? now = null)
        {
            if (string.IsNullOrEmpty(pluginId)) return Array.Empty<PluginFaultRecord>();
            var at = now ?? _clock();
            lock (_gate)
            {
                return _faults.TryGetValue(pluginId, out var list)
                    ? list.Where(f => at - f.Utc <= FaultWindow).ToList()
                    : Array.Empty<PluginFaultRecord>();
            }
        }

        /// <summary>Seeds faults persisted in plugins-state.json (app start) so the 3-in-10-minutes rule spans restarts.</summary>
        public void SeedFaults(string? pluginId, IEnumerable<PluginFaultRecord>? faults)
        {
            if (string.IsNullOrEmpty(pluginId) || faults == null) return;
            lock (_gate)
            {
                _faults[pluginId] = faults.OrderBy(f => f.Utc).TakeLast(SuspendFaultCount).ToList();
            }
        }

        /// <summary>Reload / app restart: clears faults and the suspended flag.</summary>
        public void ResetFaults(string? pluginId)
        {
            if (string.IsNullOrEmpty(pluginId)) return;
            lock (_gate)
            {
                _faults.Remove(pluginId);
                _suspended.Remove(pluginId);
            }
            NotifyLimiter.Reset(pluginId);
        }

        #endregion

        #region Payloads

        /// <summary>
        /// JSON for <c>window.mddPlugins.load(p)</c> (spec §3.6.5). <paramref name="grantedPermissions"/> defaults to the
        /// manifest permissions (an enabled plugin has them all granted). Null for a descriptor without a valid web
        /// manifest or code over 2 MB.
        /// </summary>
        public static string? BuildLoadPayload(PluginDescriptor? descriptor, string? code, IReadOnlyCollection<string>? grantedPermissions = null)
        {
            var manifest = descriptor?.Manifest;
            if (manifest == null || manifest.Tier != PluginTier.Web || code == null || code.Length > MaxCodeLength) return null;
            try
            {
                var c = manifest.Contributes;
                var permissions = (grantedPermissions ?? manifest.Permissions).Where(p => manifest.Permissions.Contains(p, StringComparer.Ordinal))
                    .Distinct(StringComparer.Ordinal).ToList();
                var payload = new Dictionary<string, object?>
                {
                    ["pluginId"] = manifest.Id,
                    ["version"] = manifest.Version.ToString(),
                    ["entry"] = (manifest.Entry ?? string.Empty).Replace('\\', '/'),
                    ["code"] = code,
                    ["permissions"] = permissions,
                    ["activation"] = manifest.Activation == PluginActivation.Startup ? "startup" : "onUse",
                    ["contributions"] = new Dictionary<string, object?>
                    {
                        ["importers"] = c.Importers.Select(i => i.Id).ToList(),
                        ["exporters"] = c.Exporters.Select(i => i.Id).ToList(),
                        ["linters"] = c.Linters.Select(l => new Dictionary<string, object?>
                        {
                            ["id"] = l.Id,
                            ["diagramTypes"] = l.DiagramTypes,
                            ["runOn"] = l.RunOn == PluginLinterRunOn.Render ? "render" : "check",
                        }).ToList(),
                        ["commands"] = c.Commands.Select(i => i.Id).ToList(),
                        ["overlays"] = c.Overlays.Select(o => new Dictionary<string, object?>
                        {
                            ["id"] = o.Id,
                            ["diagramTypes"] = o.DiagramTypes,
                        }).ToList(),
                    },
                    ["limits"] = new Dictionary<string, object?>
                    {
                        ["activationMs"] = ActivationTimeoutMs,
                        ["callMs"] = CallTimeoutMs,
                        ["ioCallMs"] = IoCallTimeoutMs,
                        ["maxMessageBytes"] = MaxMessageBytes,
                        ["maxIoBytes"] = MaxIoBytes,
                    },
                };
                return JsonSerializer.Serialize(payload);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// JSON for <c>window.mddPlugins.invoke(c)</c>: <c>{callId, pluginId, kind, contributionId, context}</c>.
        /// <paramref name="contextJson"/> must be a JSON object (the page fills svg/layout for export/overlay); a command
        /// call's context gets its <c>invocationId</c>. Null when the context isn't an object.
        /// </summary>
        public static string? BuildInvokePayload(PluginCall? call, string? contextJson)
        {
            if (call == null) return null;
            try
            {
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteString("callId", call.CallId);
                    writer.WriteString("pluginId", call.PluginId);
                    writer.WriteString("kind", KindName(call.Kind));
                    writer.WriteString("contributionId", call.ContributionId);
                    writer.WritePropertyName("context");
                    using (var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(contextJson) ? "{}" : contextJson))
                    {
                        if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
                        writer.WriteStartObject();
                        foreach (var property in document.RootElement.EnumerateObject())
                        {
                            if (call.InvocationId != null && property.NameEquals("invocationId")) continue;
                            property.WriteTo(writer);
                        }
                        if (call.InvocationId != null) writer.WriteString("invocationId", call.InvocationId);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndObject();
                }
                return Encoding.UTF8.GetString(stream.ToArray());
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>JSON for <c>window.mddPlugins.reply(r)</c>. <paramref name="resultJson"/> is raw JSON (null → JSON null).</summary>
        public static string BuildReplyPayload(string requestId, string pluginId, bool ok, string? resultJson = null, string? errorCode = null, string? errorMessage = null)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("requestId", requestId ?? string.Empty);
                writer.WriteString("pluginId", pluginId ?? string.Empty);
                writer.WriteBoolean("ok", ok);
                if (ok)
                {
                    writer.WritePropertyName("result");
                    if (string.IsNullOrWhiteSpace(resultJson)) writer.WriteNullValue();
                    else
                    {
                        try
                        {
                            writer.WriteRawValue(resultJson, skipInputValidation: false);
                        }
                        catch (Exception)
                        {
                            writer.WriteNullValue();
                        }
                    }
                }
                else
                {
                    writer.WriteStartObject("error");
                    writer.WriteString("code", string.IsNullOrWhiteSpace(errorCode) ? PluginHostErrorCodes.HostError : errorCode);
                    writer.WriteString("message", errorMessage ?? string.Empty);
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public static string KindName(PluginCallKind kind) => kind switch
        {
            PluginCallKind.Import => "import",
            PluginCallKind.Export => "export",
            PluginCallKind.Lint => "lint",
            PluginCallKind.Command => "command",
            _ => "overlay",
        };

        #endregion

        #region Result validation

        private static PluginCallCompletion ValidateResult(PluginCall call, JsonElement? value)
        {
            switch (call.Kind)
            {
                case PluginCallKind.Import: return ValidateImport(call, value);
                case PluginCallKind.Export: return ValidateExport(call, value);
                case PluginCallKind.Lint: return ValidateLint(call, value);
                case PluginCallKind.Overlay: return ValidateOverlay(call, value);
                default: return new PluginCallCompletion(call, true, null, null, Array.Empty<string>()); // command result ignored
            }
        }

        private static PluginCallCompletion Bad(PluginCall call, string message) =>
            new(call, false, "invalid-result", message, Array.Empty<string>());

        private static PluginCallCompletion ValidateImport(PluginCall call, JsonElement? value)
        {
            if (value is not { ValueKind: JsonValueKind.Object } v) return Bad(call, "The importer didn't return a result.");
            var mermaid = GetString(v, "mermaid");
            if (string.IsNullOrWhiteSpace(mermaid)) return Bad(call, "The importer returned no Mermaid text.");
            if (mermaid.Length > MaxMermaidLength) return Bad(call, "The importer returned more than 2 MB of text.");

            var warnings = ReadWarnings(v);
            if (!LooksLikeMermaid(mermaid)) warnings.Insert(0, NotMermaidWarning);

            var suggested = GetString(v, "suggestedName");
            if (suggested != null && suggested.Length > MaxSuggestedNameLength) suggested = suggested.Substring(0, MaxSuggestedNameLength);

            return new PluginCallCompletion(call, true, null, null, warnings) { Import = new PluginImportResult(mermaid, suggested, warnings) };
        }

        private static PluginCallCompletion ValidateExport(PluginCall call, JsonElement? value)
        {
            if (value is not { ValueKind: JsonValueKind.Object } v) return Bad(call, "The exporter didn't return a result.");
            var content = GetString(v, "content");
            if (content == null) return Bad(call, "The exporter returned no content.");
            if (content.Length > MaxExportLength) return Bad(call, "The exporter returned more than 16 MB.");

            var encoding = "utf8";
            if (v.TryGetProperty("encoding", out var enc) && enc.ValueKind != JsonValueKind.Null)
            {
                encoding = enc.ValueKind == JsonValueKind.String ? enc.GetString() ?? string.Empty : string.Empty;
                if (encoding != "utf8" && encoding != "base64") return Bad(call, "The exporter used an unknown encoding.");
            }

            var warnings = ReadWarnings(v);
            if (encoding == "base64")
            {
                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(content);
                }
                catch (FormatException)
                {
                    return Bad(call, "The exporter returned invalid base64 content.");
                }
                return new PluginCallCompletion(call, true, null, null, warnings) { Export = new PluginExportResult(null, bytes, warnings) };
            }
            return new PluginCallCompletion(call, true, null, null, warnings) { Export = new PluginExportResult(content, null, warnings) };
        }

        private static PluginCallCompletion ValidateLint(PluginCall call, JsonElement? value)
        {
            if (value is not { ValueKind: JsonValueKind.Array } v) return Bad(call, "The linter didn't return a list.");
            var diagnostics = new List<PluginLintDiagnostic>();
            var warnings = new List<string>();
            var dropped = 0;
            foreach (var item in v.EnumerateArray())
            {
                if (diagnostics.Count >= MaxLintDiagnostics)
                {
                    warnings.Add(LintTruncatedWarning);
                    break;
                }
                var diagnostic = ReadDiagnostic(item);
                if (diagnostic == null) dropped++;
                else diagnostics.Add(diagnostic);
            }
            if (dropped > 0) warnings.Add($"{dropped} invalid diagnostic(s) from the linter were ignored.");
            return new PluginCallCompletion(call, true, null, null, warnings) { Diagnostics = diagnostics };
        }

        private static PluginLintDiagnostic? ReadDiagnostic(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object) return null;
            if (!item.TryGetProperty("line", out var lineElement) || lineElement.ValueKind != JsonValueKind.Number
                || !lineElement.TryGetDouble(out var lineValue) || double.IsNaN(lineValue) || lineValue < 1 || lineValue > 1_000_000)
            {
                return null;
            }
            int? column = null;
            if (item.TryGetProperty("column", out var columnElement) && columnElement.ValueKind == JsonValueKind.Number
                && columnElement.TryGetDouble(out var columnValue) && columnValue >= 1 && columnValue <= 1_000_000)
            {
                column = (int)columnValue;
            }
            var severity = GetString(item, "severity") switch
            {
                "info" => PluginLintSeverity.Info,
                "warning" => PluginLintSeverity.Warning,
                "error" => PluginLintSeverity.Error,
                _ => (PluginLintSeverity?)null,
            };
            if (severity == null) return null;
            var message = GetString(item, "message");
            if (string.IsNullOrWhiteSpace(message)) return null;
            message = PluginLogFilter.FlattenControlCharacters(message.Trim());
            if (message.Length > MaxLintMessageLength) message = message.Substring(0, MaxLintMessageLength);
            var code = GetString(item, "code");
            if (code != null)
            {
                code = PluginLogFilter.FlattenControlCharacters(code.Trim());
                if (code.Length == 0) code = null;
                else if (code.Length > MaxLintCodeLength) code = code.Substring(0, MaxLintCodeLength);
            }
            return new PluginLintDiagnostic((int)lineValue, column, severity.Value, message, code);
        }

        private static PluginCallCompletion ValidateOverlay(PluginCall call, JsonElement? value)
        {
            if (value is not { ValueKind: JsonValueKind.Array } v) return Bad(call, "The overlay didn't return a list.");
            var warnings = new List<string>();
            var count = v.GetArrayLength();
            string json;
            if (count > MaxOverlayDecorations)
            {
                warnings.Add(OverlayTruncatedWarning);
                json = JsonSerializer.Serialize(v.EnumerateArray().Take(MaxOverlayDecorations).ToList());
                count = MaxOverlayDecorations;
            }
            else
            {
                json = v.GetRawText();
            }
            return new PluginCallCompletion(call, true, null, null, warnings) { OverlayJson = json, OverlayCount = count };
        }

        private static List<string> ReadWarnings(JsonElement v)
        {
            var warnings = new List<string>();
            if (!v.TryGetProperty("warnings", out var list) || list.ValueKind != JsonValueKind.Array) return warnings;
            foreach (var item in list.EnumerateArray())
            {
                if (warnings.Count >= MaxWarnings) break;
                if (item.ValueKind != JsonValueKind.String) continue;
                var text = PluginLogFilter.FlattenControlCharacters((item.GetString() ?? string.Empty).Trim());
                if (text.Length == 0) continue;
                warnings.Add(text.Length > MaxWarningLength ? text.Substring(0, MaxWarningLength) : text);
            }
            return warnings;
        }

        /// <summary>
        /// True when the first meaningful line (after a <c>---</c> front matter block, blank lines, <c>%%</c> comments and
        /// <c>%%{…}%%</c> directives) starts with a known diagram keyword.
        /// </summary>
        public static bool LooksLikeMermaid(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var i = 0;
            while (i < lines.Length && lines[i].Trim().Length == 0) i++;
            if (i < lines.Length && lines[i].Trim() == "---")
            {
                i++;
                while (i < lines.Length && lines[i].Trim() != "---") i++;
                i++;
            }
            for (; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal)) continue;
                var end = 0;
                while (end < line.Length && !char.IsWhiteSpace(line[end]) && line[end] != ';' && line[end] != '{' && line[end] != ':') end++;
                var word = line.Substring(0, end);
                return DiagramKeywords.Contains(word, StringComparer.Ordinal);
            }
            return false;
        }

        private static string? GetString(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;

        #endregion
    }
}
