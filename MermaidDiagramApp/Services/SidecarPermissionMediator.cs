using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>A plugin as the mediator sees it: its descriptor and the permissions the user granted.</summary>
    public sealed record SidecarPluginContext(PluginDescriptor Descriptor, IReadOnlyCollection<string> GrantedPermissions);

    /// <summary>A validated outbound request for <c>host/httpFetch</c> (secrets already resolved).</summary>
    public sealed record SidecarHttpRequest(Uri Url, string Method, IReadOnlyDictionary<string, string> Headers, string? Body);

    /// <summary>The response of <c>host/httpFetch</c> before the mediator's caps and header filtering.</summary>
    public sealed record SidecarHttpResponse(int Status, IReadOnlyDictionary<string, string> Headers, string BodyText);

    /// <summary>
    /// What the app provides behind the mediator (implemented in <c>MainWindow.Plugins.cs</c>, Pass 2;
    /// faked in tests). The mediator has already checked permissions, shapes and caps when these run.
    /// </summary>
    public interface ISidecarHostServices
    {
        /// <summary>The open workspace folder, or null when none is open.</summary>
        string? WorkspaceFolder { get; }

        /// <summary>True when <paramref name="fullPath"/> is open in a tab with unsaved changes.</summary>
        bool IsOpenWithUnsavedChanges(string fullPath);

        /// <summary>InfoBar "&lt;Plugin&gt; wants to write docs/out.svg (12 KB). Allow / Deny".</summary>
        Task<bool> ConfirmWorkspaceWriteAsync(string pluginName, string displayPath, long sizeBytes, CancellationToken cancellationToken);

        /// <summary>
        /// <c>host/getActiveDocument</c>, <c>host/replaceDiagram</c>, <c>host/insertDiagram</c>,
        /// <c>host/openNewDocument</c>: same semantics as Tier 1 (active docId, expected source,
        /// one undoable edit).
        /// </summary>
        Task<SidecarHostReply> HandleDocumentRequestAsync(string pluginId, string method, JsonElement? parameters, CancellationToken cancellationToken);

        /// <summary>True while a user-initiated command invocation of the plugin is live (clipboard token).</summary>
        bool IsLiveInvocation(string pluginId, string invocationId);

        Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken);

        void Notify(string pluginId, string pluginName, string level, string message);

        /// <summary>Receives already sanitized, truncated and redacted log lines.</summary>
        void Log(string pluginId, string level, string message);

        /// <summary>InfoBar "Allow &lt;Plugin&gt; to use '&lt;label&gt;'?" (Allow for this session / Deny).</summary>
        Task<bool> ApproveSecretAsync(string pluginId, string pluginName, string secretLabel, CancellationToken cancellationToken);

        /// <summary>Secret value from <c>ProtectedFilePluginSecretStore</c> (key <c>&lt;pluginId&gt;/&lt;name&gt;</c>), or null when not set.</summary>
        string? GetSecret(string pluginId, string secretName);

        Task<SidecarHttpResponse> FetchAsync(SidecarHttpRequest request, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Gatekeeper for sidecar → host requests (spec §3.7.2 / §3.7.3): every method is checked
    /// against the plugin's granted ∩ requested permissions, parameter shapes and size caps, then
    /// delegated to <see cref="ISidecarHostServices"/>. Workspace files are resolved with
    /// <see cref="SidecarPathRules"/> (containment + reparse rejection, T15) and writes need a
    /// per-call confirmation; <c>host/httpFetch</c> accepts https only with the publish-target SSRF
    /// host rules (T14), an allowlist of headers and <c>{{secret:name}}</c> tokens for
    /// <c>Authorization</c>; secrets must be declared in the manifest and approved once per session;
    /// every secret handed out is registered for log redaction. Logs are sanitized, capped at
    /// 500 characters, redacted and rate limited (20/s); notifications are limited to 5 per 10 s.
    /// </summary>
    public sealed class SidecarPermissionMediator : ISidecarRequestHandler
    {
        public const int MaxLogChars = 500;
        public const int MaxNotifyChars = 300;
        public const int MaxTextChars = 2 * 1024 * 1024;
        public const long MaxWorkspaceFileBytes = 2L * 1024 * 1024;
        public const int MaxUrlChars = 2_000;
        public const int MaxRequestBodyBytes = 1024 * 1024;
        public const int MaxResponseBodyChars = 4 * 1024 * 1024;
        public const int MaxHeaderValueChars = 1_000;

        public static IReadOnlyList<string> AllowedRequestHeaders { get; } = new[] { "Accept", "Content-Type", "Authorization" };

        public static IReadOnlyList<string> ForwardedResponseHeaders { get; } = new[]
        {
            "Content-Type", "Content-Length", "ETag", "Last-Modified", "Location", "Retry-After", "Cache-Control"
        };

        /// <summary>Host methods and the permission each needs (null = always allowed).</summary>
        public static IReadOnlyDictionary<string, string?> MethodPermissions { get; } = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["host/log"] = null,
            ["host/notify"] = null,
            ["host/getActiveDocument"] = PluginPermissionCatalog.DocumentRead,
            ["host/replaceDiagram"] = PluginPermissionCatalog.DocumentWrite,
            ["host/insertDiagram"] = PluginPermissionCatalog.DocumentWrite,
            ["host/openNewDocument"] = PluginPermissionCatalog.DocumentWrite,
            ["host/copyText"] = PluginPermissionCatalog.ClipboardWrite,
            ["host/readWorkspaceFile"] = PluginPermissionCatalog.FsWorkspaceRead,
            ["host/writeWorkspaceFile"] = PluginPermissionCatalog.FsWorkspaceWrite,
            ["host/httpFetch"] = PluginPermissionCatalog.NetworkMediated,
            ["host/getSecret"] = PluginPermissionCatalog.Secrets
        };

        private static readonly Regex SecretToken = new(@"\{\{secret:([^{}]*)\}\}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        private static readonly Regex AuthorizationTemplate = new(@"^(?:[A-Za-z][A-Za-z0-9-]{0,30} )?\{\{secret:([a-z0-9][a-z0-9-]{0,31})\}\}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        private readonly Func<string, SidecarPluginContext?> _resolvePlugin;
        private readonly ISidecarHostServices _services;
        private readonly ISidecarFileSystem _files;
        private readonly Func<DateTimeOffset> _clock;
        private readonly ConcurrentDictionary<string, TokenBucket> _logBuckets = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, TokenBucket> _notifyBuckets = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _secretDecisions = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _knownSecrets = new(StringComparer.Ordinal);
        private readonly SemaphoreSlim _approvalLock = new(1, 1);

        public SidecarPermissionMediator(
            Func<string, SidecarPluginContext?> resolvePlugin,
            ISidecarHostServices services,
            ISidecarFileSystem? files = null,
            Func<DateTimeOffset>? clock = null)
        {
            _resolvePlugin = resolvePlugin ?? throw new ArgumentNullException(nameof(resolvePlugin));
            _services = services ?? throw new ArgumentNullException(nameof(services));
            _files = files ?? PhysicalSidecarFileSystem.Instance;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>Every secret value handed to a sidecar this session (for redaction of logs and stderr).</summary>
        public IReadOnlyCollection<string> KnownSecrets => _knownSecrets.Keys.ToList();

        /// <summary>Log lines dropped by the rate limit (diagnostics).</summary>
        public int DroppedLogLines => _droppedLogLines;
        private int _droppedLogLines;

        /// <summary>Forgets the per-session secret approvals of a plugin (disable, reload, uninstall).</summary>
        public void ResetSession(string pluginId)
        {
            foreach (var key in _secretDecisions.Keys.Where(k => k.StartsWith(pluginId + "/", StringComparison.Ordinal)).ToList())
            {
                _secretDecisions.TryRemove(key, out _);
            }
        }

        /// <summary>Sanitizes, truncates and redacts a plugin-originated line.</summary>
        public string Redact(string? text, int maxLength = MaxLogChars) =>
            AiSecretRedactor.Redact(SidecarSession.StripControlCharacters(LogSanitizer.Sanitize(text, maxLength)), _knownSecrets.Keys);

        #region Dispatch

        public void HandleNotification(string pluginId, JsonRpcNotification notification)
        {
            if (notification == null || notification.Method != "host/log") return;
            var context = _resolvePlugin(pluginId);
            if (context?.Descriptor.Manifest == null) return;

            var bucket = _logBuckets.GetOrAdd(pluginId, _ => new TokenBucket(20, 20, _clock));
            if (!bucket.TryTake())
            {
                Interlocked.Increment(ref _droppedLogLines);
                return;
            }
            var p = notification.Params;
            var level = NormalizeLevel(GetString(p, "level"));
            var message = GetString(p, "message");
            if (string.IsNullOrEmpty(message)) return;
            _services.Log(pluginId, level, Redact(message));
        }

        public async Task<SidecarHostReply> HandleRequestAsync(string pluginId, JsonRpcRequest request, CancellationToken cancellationToken)
        {
            if (request == null) return Fail(JsonRpcErrorCodes.InvalidRequest, "Empty request.");
            var context = _resolvePlugin(pluginId);
            var manifest = context?.Descriptor.Manifest;
            if (context == null || manifest == null)
                return Fail(JsonRpcErrorCodes.NotAllowed, "The plugin isn't available.");
            if (context.Descriptor.State is not (PluginState.Enabled or PluginState.Faulted))
                return Fail(JsonRpcErrorCodes.NotAllowed, "The plugin isn't enabled.");

            if (!MethodPermissions.TryGetValue(request.Method, out var permission))
                return Fail(JsonRpcErrorCodes.MethodNotFound, $"Unknown method '{LogSanitizer.Sanitize(request.Method, 60)}'.");
            if (permission != null && !HasPermission(context, permission))
                return Fail(JsonRpcErrorCodes.PermissionDenied, $"{manifest.Name} doesn't have the '{permission}' permission.");
            if (request.Params is { } p && p.ValueKind != JsonValueKind.Object)
                return Fail(JsonRpcErrorCodes.InvalidParams, "'params' must be an object.");

            try
            {
                return request.Method switch
                {
                    "host/log" => LogAsRequest(pluginId, request.Params),
                    "host/notify" => Notify(context, request.Params),
                    "host/getActiveDocument" or "host/replaceDiagram" or "host/insertDiagram" or "host/openNewDocument"
                        => await DocumentAsync(pluginId, request.Method, request.Params, cancellationToken).ConfigureAwait(false),
                    "host/copyText" => await CopyTextAsync(pluginId, request.Params, cancellationToken).ConfigureAwait(false),
                    "host/readWorkspaceFile" => ReadWorkspaceFile(request.Params),
                    "host/writeWorkspaceFile" => await WriteWorkspaceFileAsync(context, request.Params, cancellationToken).ConfigureAwait(false),
                    "host/httpFetch" => await HttpFetchAsync(context, request.Params, cancellationToken).ConfigureAwait(false),
                    "host/getSecret" => await GetSecretAsync(context, request.Params, cancellationToken).ConfigureAwait(false),
                    _ => Fail(JsonRpcErrorCodes.MethodNotFound, "Unknown method.")
                };
            }
            catch (OperationCanceledException)
            {
                return Fail(JsonRpcErrorCodes.Timeout, "The request was cancelled or timed out.");
            }
        }

        /// <summary>True when the permission is both requested in the manifest and granted by the user.</summary>
        public static bool HasPermission(SidecarPluginContext context, string permission) =>
            context.Descriptor.Manifest != null &&
            context.Descriptor.Manifest.Permissions.Contains(permission, StringComparer.Ordinal) &&
            context.GrantedPermissions.Contains(permission, StringComparer.Ordinal);

        private static SidecarHostReply Fail(int code, string message) => SidecarHostReply.Fail(code, message);

        #endregion

        #region Log, notify, document, clipboard

        private SidecarHostReply LogAsRequest(string pluginId, JsonElement? parameters)
        {
            HandleNotification(pluginId, new JsonRpcNotification("host/log", parameters));
            return SidecarHostReply.Ok();
        }

        private SidecarHostReply Notify(SidecarPluginContext context, JsonElement? parameters)
        {
            var manifest = context.Descriptor.Manifest!;
            var message = GetString(parameters, "message");
            if (string.IsNullOrWhiteSpace(message)) return Fail(JsonRpcErrorCodes.InvalidParams, "'message' is required.");
            var bucket = _notifyBuckets.GetOrAdd(manifest.Id, _ => new TokenBucket(0.5, 5, _clock));
            if (!bucket.TryTake()) return Fail(JsonRpcErrorCodes.RateLimited, "Too many notifications. Try again later.");
            var level = NormalizeLevel(GetString(parameters, "level"));
            _services.Notify(manifest.Id, manifest.Name, level, Redact(message, MaxNotifyChars));
            return SidecarHostReply.Ok();
        }

        private async Task<SidecarHostReply> DocumentAsync(string pluginId, string method, JsonElement? parameters, CancellationToken cancellationToken)
        {
            if (parameters is { } p && LongestString(p, 0) > MaxTextChars)
                return Fail(JsonRpcErrorCodes.TooLarge, "The text is larger than 2 MB.");
            return await _services.HandleDocumentRequestAsync(pluginId, method, parameters, cancellationToken).ConfigureAwait(false)
                ?? SidecarHostReply.Ok();
        }

        private async Task<SidecarHostReply> CopyTextAsync(string pluginId, JsonElement? parameters, CancellationToken cancellationToken)
        {
            var invocationId = GetString(parameters, "invocationId");
            var text = GetString(parameters, "text");
            if (string.IsNullOrEmpty(invocationId)) return Fail(JsonRpcErrorCodes.InvalidParams, "'invocationId' is required.");
            if (text == null) return Fail(JsonRpcErrorCodes.InvalidParams, "'text' is required.");
            if (text.Length > MaxTextChars) return Fail(JsonRpcErrorCodes.TooLarge, "The text is larger than 2 MB.");
            if (!_services.IsLiveInvocation(pluginId, invocationId))
                return Fail(JsonRpcErrorCodes.NotAllowed, "Clipboard access is only allowed while one of the plugin's commands runs.");
            var copied = await _services.CopyTextAsync(text, cancellationToken).ConfigureAwait(false);
            return copied ? SidecarHostReply.Ok() : Fail(JsonRpcErrorCodes.InternalError, "The clipboard isn't available.");
        }

        #endregion

        #region Workspace files

        private SidecarHostReply ReadWorkspaceFile(JsonElement? parameters)
        {
            var workspace = _services.WorkspaceFolder;
            if (string.IsNullOrWhiteSpace(workspace)) return Fail(JsonRpcErrorCodes.NoWorkspace, "No workspace folder is open.");
            var relative = GetString(parameters, "relativePath");
            if (!SidecarPathRules.TryResolveInside(workspace, relative, _files, out var fullPath, out var display, out var error))
                return Fail(relative == null ? JsonRpcErrorCodes.InvalidParams : JsonRpcErrorCodes.NotAllowed, error);

            var encoding = GetString(parameters, "encoding") ?? "utf8";
            if (encoding is not ("utf8" or "base64")) return Fail(JsonRpcErrorCodes.InvalidParams, "'encoding' must be 'utf8' or 'base64'.");
            if (!_files.FileExists(fullPath)) return Fail(JsonRpcErrorCodes.InvalidParams, $"'{display}' doesn't exist.");

            byte[] bytes;
            try
            {
                if (_files.GetLength(fullPath) > MaxWorkspaceFileBytes) return Fail(JsonRpcErrorCodes.TooLarge, $"'{display}' is larger than 2 MB.");
                bytes = _files.ReadAllBytes(fullPath, MaxWorkspaceFileBytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail(JsonRpcErrorCodes.InternalError, $"'{display}' couldn't be read.");
            }
            if (bytes.LongLength > MaxWorkspaceFileBytes) return Fail(JsonRpcErrorCodes.TooLarge, $"'{display}' is larger than 2 MB.");

            if (encoding == "base64")
                return SidecarHostReply.Ok(new Dictionary<string, object?> { ["relativePath"] = display, ["bytesBase64"] = Convert.ToBase64String(bytes) });
            string text;
            try
            {
                var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                text = StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException)
            {
                return Fail(JsonRpcErrorCodes.InvalidParams, $"'{display}' isn't UTF-8 text; ask for base64.");
            }
            return SidecarHostReply.Ok(new Dictionary<string, object?> { ["relativePath"] = display, ["text"] = text });
        }

        private async Task<SidecarHostReply> WriteWorkspaceFileAsync(SidecarPluginContext context, JsonElement? parameters, CancellationToken cancellationToken)
        {
            var workspace = _services.WorkspaceFolder;
            if (string.IsNullOrWhiteSpace(workspace)) return Fail(JsonRpcErrorCodes.NoWorkspace, "No workspace folder is open.");
            var relative = GetString(parameters, "relativePath");
            if (!SidecarPathRules.TryResolveInside(workspace, relative, _files, out var fullPath, out var display, out var error))
                return Fail(relative == null ? JsonRpcErrorCodes.InvalidParams : JsonRpcErrorCodes.NotAllowed, error);

            var text = GetString(parameters, "text");
            var base64 = GetString(parameters, "bytesBase64");
            if ((text == null) == (base64 == null)) return Fail(JsonRpcErrorCodes.InvalidParams, "Send exactly one of 'text' or 'bytesBase64'.");
            if ((text?.Length ?? base64!.Length) > MaxTextChars * 2L) return Fail(JsonRpcErrorCodes.TooLarge, "The content is larger than 2 MB.");

            byte[] bytes;
            if (text != null)
            {
                bytes = new UTF8Encoding(false).GetBytes(text);
            }
            else
            {
                try
                {
                    bytes = Convert.FromBase64String(base64!);
                }
                catch (FormatException)
                {
                    return Fail(JsonRpcErrorCodes.InvalidParams, "'bytesBase64' isn't valid base64.");
                }
            }
            if (bytes.LongLength > MaxWorkspaceFileBytes) return Fail(JsonRpcErrorCodes.TooLarge, "The content is larger than 2 MB.");
            if (_files.DirectoryExists(fullPath)) return Fail(JsonRpcErrorCodes.InvalidParams, $"'{display}' is a folder.");
            if (_services.IsOpenWithUnsavedChanges(fullPath))
                return Fail(JsonRpcErrorCodes.NotAllowed, $"'{display}' is open with unsaved changes.");

            var allowed = await _services.ConfirmWorkspaceWriteAsync(context.Descriptor.Manifest!.Name, display, bytes.LongLength, cancellationToken).ConfigureAwait(false);
            if (!allowed) return Fail(JsonRpcErrorCodes.UserDenied, "You denied the write.");

            // Re-check after the (slow) confirmation: the path may have become a link meanwhile
            if (!SidecarPathRules.TryResolveInside(workspace, relative, _files, out var recheck, out _, out error) ||
                !string.Equals(recheck, fullPath, SidecarPathRules.PathComparison))
                return Fail(JsonRpcErrorCodes.NotAllowed, error);
            try
            {
                _files.WriteAllBytesAtomic(fullPath, bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail(JsonRpcErrorCodes.InternalError, $"'{display}' couldn't be written.");
            }
            return SidecarHostReply.Ok(new Dictionary<string, object?> { ["relativePath"] = display, ["bytes"] = bytes.LongLength });
        }

        #endregion

        #region Secrets

        private async Task<SidecarHostReply> GetSecretAsync(SidecarPluginContext context, JsonElement? parameters, CancellationToken cancellationToken)
        {
            var name = GetString(parameters, "name");
            if (string.IsNullOrEmpty(name)) return Fail(JsonRpcErrorCodes.InvalidParams, "'name' is required.");
            var (value, error) = await ResolveSecretAsync(context, name, cancellationToken).ConfigureAwait(false);
            if (error != null) return error;
            return SidecarHostReply.Ok(new Dictionary<string, object?> { ["name"] = name, ["value"] = value });
        }

        /// <summary>Declared-only, approved once per session, must be set. Registers the value for redaction.</summary>
        private async Task<(string? Value, SidecarHostReply? Error)> ResolveSecretAsync(SidecarPluginContext context, string name, CancellationToken cancellationToken)
        {
            var manifest = context.Descriptor.Manifest!;
            var declared = manifest.Sidecar?.Secrets?.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
            if (declared == null)
                return (null, Fail(JsonRpcErrorCodes.NotAllowed, $"'{LogSanitizer.Sanitize(name, 40)}' isn't a secret declared in plugin.json."));

            var key = manifest.Id + "/" + name;
            if (!_secretDecisions.TryGetValue(key, out var approved))
            {
                if (!await _approvalLock.WaitAsync(TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false))
                    return (null, Fail(JsonRpcErrorCodes.Timeout, "Another approval is pending."));
                try
                {
                    if (!_secretDecisions.TryGetValue(key, out approved))
                    {
                        approved = await _services.ApproveSecretAsync(manifest.Id, manifest.Name, declared.Label, cancellationToken).ConfigureAwait(false);
                        _secretDecisions[key] = approved;
                    }
                }
                finally
                {
                    _approvalLock.Release();
                }
            }
            if (!approved) return (null, Fail(JsonRpcErrorCodes.UserDenied, $"You didn't allow {manifest.Name} to use '{declared.Label}'."));

            var value = _services.GetSecret(manifest.Id, name);
            if (string.IsNullOrEmpty(value))
                return (null, Fail(JsonRpcErrorCodes.NotAllowed, $"'{declared.Label}' isn't set. Set it in the Plugin Manager."));
            _knownSecrets.TryAdd(value, 0);
            return (value, null);
        }

        #endregion

        #region HTTP

        private async Task<SidecarHostReply> HttpFetchAsync(SidecarPluginContext context, JsonElement? parameters, CancellationToken cancellationToken)
        {
            var url = GetString(parameters, "url");
            if (string.IsNullOrWhiteSpace(url)) return Fail(JsonRpcErrorCodes.InvalidParams, "'url' is required.");
            if (url.Length > MaxUrlChars) return Fail(JsonRpcErrorCodes.TooLarge, $"The URL is longer than {MaxUrlChars} characters.");
            var urlError = ValidateFetchUrl(url, out var uri);
            if (urlError != null) return Fail(JsonRpcErrorCodes.NotAllowed, urlError);

            var method = (GetString(parameters, "method") ?? "GET").ToUpperInvariant();
            if (method is not ("GET" or "POST")) return Fail(JsonRpcErrorCodes.InvalidParams, "'method' must be GET or POST.");

            var body = GetString(parameters, "body");
            if (body != null && method != "POST") return Fail(JsonRpcErrorCodes.InvalidParams, "Only POST requests can have a body.");
            if (body != null && Encoding.UTF8.GetByteCount(body) > MaxRequestBodyBytes) return Fail(JsonRpcErrorCodes.TooLarge, "The request body is larger than 1 MB.");

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (parameters is { } p && p.TryGetProperty("headers", out var headerElement) && headerElement.ValueKind != JsonValueKind.Null)
            {
                if (headerElement.ValueKind != JsonValueKind.Object) return Fail(JsonRpcErrorCodes.InvalidParams, "'headers' must be an object.");
                foreach (var header in headerElement.EnumerateObject())
                {
                    var name = AllowedRequestHeaders.FirstOrDefault(h => string.Equals(h, header.Name, StringComparison.OrdinalIgnoreCase));
                    if (name == null) return Fail(JsonRpcErrorCodes.NotAllowed, $"The header '{LogSanitizer.Sanitize(header.Name, 40)}' isn't allowed.");
                    if (header.Value.ValueKind != JsonValueKind.String) return Fail(JsonRpcErrorCodes.InvalidParams, $"The header '{name}' must be a string.");
                    var value = header.Value.GetString() ?? string.Empty;
                    if (value.Length > MaxHeaderValueChars || value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                        return Fail(JsonRpcErrorCodes.InvalidParams, $"The header '{name}' isn't valid.");
                    if (headers.ContainsKey(name)) return Fail(JsonRpcErrorCodes.InvalidParams, $"The header '{name}' appears twice.");

                    if (name == "Authorization")
                    {
                        var match = AuthorizationTemplate.Match(value);
                        if (!match.Success)
                            return Fail(JsonRpcErrorCodes.NotAllowed, "Authorization must use a {{secret:name}} token (for example \"Bearer {{secret:api-token}}\").");
                        if (!HasPermission(context, PluginPermissionCatalog.Secrets))
                            return Fail(JsonRpcErrorCodes.PermissionDenied, $"{context.Descriptor.Manifest!.Name} doesn't have the 'secrets' permission.");
                        var (secret, secretError) = await ResolveSecretAsync(context, match.Groups[1].Value, cancellationToken).ConfigureAwait(false);
                        if (secretError != null) return secretError;
                        // "Bearer {{secret:x}}" → "Bearer <value>"
                        value = value.Substring(0, value.IndexOf("{{", StringComparison.Ordinal)) + secret;
                    }
                    else if (SecretToken.IsMatch(value))
                    {
                        return Fail(JsonRpcErrorCodes.NotAllowed, "Secret tokens are only allowed in the Authorization header.");
                    }
                    headers[name] = value;
                }
            }

            SidecarHttpResponse response;
            try
            {
                response = await _services.FetchAsync(new SidecarHttpRequest(uri!, method, headers, body), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Fail(JsonRpcErrorCodes.Timeout, "The request timed out.");
            }
            catch (SidecarHttpException ex)
            {
                return Fail(ex.Code, ex.Message);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or SocketException)
            {
                return Fail(JsonRpcErrorCodes.InternalError, "The request failed.");
            }
            if (response == null) return Fail(JsonRpcErrorCodes.InternalError, "The request failed.");
            if ((response.BodyText?.Length ?? 0) > MaxResponseBodyChars) return Fail(JsonRpcErrorCodes.TooLarge, "The response is larger than 4 MB.");

            var forwarded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in response.Headers ?? new Dictionary<string, string>())
            {
                var allowedName = ForwardedResponseHeaders.FirstOrDefault(h => string.Equals(h, pair.Key, StringComparison.OrdinalIgnoreCase));
                if (allowedName != null) forwarded[allowedName] = pair.Value;
            }
            return SidecarHostReply.Ok(new Dictionary<string, object?>
            {
                ["status"] = response.Status,
                ["headers"] = forwarded,
                ["bodyText"] = response.BodyText ?? string.Empty
            });
        }

        /// <summary>
        /// https only, ≤ 2,000 characters, no userinfo / fragment, and a public host (no loopback,
        /// link-local / metadata, unspecified, private LAN, IPv4-mapped or non-canonical numeric
        /// forms) — the publish-target SSRF rules with private hosts refused. Null when allowed.
        /// </summary>
        public static string? ValidateFetchUrl(string? url, out Uri? uri)
        {
            uri = null;
            if (string.IsNullOrWhiteSpace(url)) return "Enter a URL.";
            if (url.Length > MaxUrlChars) return $"The URL is longer than {MaxUrlChars} characters.";
            var warnings = new List<string>();
            var error = PublishTargetValidator.ValidateHttpsUrl(url, allowPrivate: false, warnings, out uri, out _, allowQuery: true);
            if (error != null)
            {
                uri = null;
                return error;
            }
            return null;
        }

        /// <summary>True when a resolved address may be connected to (public unicast only).</summary>
        public static bool IsPublicAddress(IPAddress address)
        {
            if (address == null) return false;
            var text = address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();
            return PublishTargetValidator.CheckHost(text, text, allowPrivate: false, new List<string>()) == null;
        }

        #endregion

        #region JSON helpers

        private static string? GetString(JsonElement? parameters, string name)
        {
            if (parameters is not { ValueKind: JsonValueKind.Object } p) return null;
            return p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        private static string NormalizeLevel(string? level) => level?.ToLowerInvariant() switch
        {
            "debug" or "trace" => "debug",
            "warn" or "warning" => "warning",
            "error" => "error",
            _ => "info"
        };

        private static int LongestString(JsonElement element, int depth)
        {
            if (depth > 32) return 0;
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    return element.GetString()?.Length ?? 0;
                case JsonValueKind.Object:
                    var maxObject = 0;
                    foreach (var property in element.EnumerateObject()) maxObject = System.Math.Max(maxObject, LongestString(property.Value, depth + 1));
                    return maxObject;
                case JsonValueKind.Array:
                    var maxArray = 0;
                    foreach (var item in element.EnumerateArray()) maxArray = System.Math.Max(maxArray, LongestString(item, depth + 1));
                    return maxArray;
                default:
                    return 0;
            }
        }

        #endregion
    }

    /// <summary>An HTTP failure with a JSON-RPC code (for <see cref="ISidecarHostServices.FetchAsync"/> implementations).</summary>
    public sealed class SidecarHttpException : Exception
    {
        public SidecarHttpException(int code, string message) : base(message)
        {
            Code = code;
        }

        public int Code { get; }
    }

    /// <summary>
    /// Default <c>host/httpFetch</c> transport for <see cref="ISidecarHostServices.FetchAsync"/>:
    /// no redirects, no cookies, no proxy credentials, 15 s timeout, 4 MB response cap, and a
    /// connect callback that re-checks every resolved address with
    /// <see cref="SidecarPermissionMediator.IsPublicAddress"/> (DNS rebinding guard).
    /// </summary>
    public sealed class SidecarHttpFetcher : IDisposable
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

        private readonly HttpClient _client;

        public SidecarHttpFetcher(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
        {
            _client = new HttpClient(handler ?? CreateHandler(), disposeHandler: true) { Timeout = timeout ?? DefaultTimeout };
        }

        public static SocketsHttpHandler CreateHandler() => new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
                var allowed = addresses.FirstOrDefault(SidecarPermissionMediator.IsPublicAddress)
                    ?? throw new SidecarHttpException(JsonRpcErrorCodes.NotAllowed, "The host resolves to a local or private address.");
                var socket = new Socket(allowed.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(allowed, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        public async Task<SidecarHttpResponse> FetchAsync(SidecarHttpRequest request, CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (SidecarPermissionMediator.ValidateFetchUrl(request.Url.OriginalString, out _) is { } error)
                throw new SidecarHttpException(JsonRpcErrorCodes.NotAllowed, error);

            using var message = new HttpRequestMessage(request.Method == "POST" ? HttpMethod.Post : HttpMethod.Get, request.Url);
            string? contentType = null;
            foreach (var header in request.Headers)
            {
                if (string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = header.Value;
                else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            if (request.Body != null)
            {
                message.Content = new StringContent(request.Body, Encoding.UTF8);
                if (contentType != null) message.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            try
            {
                using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var header in response.Headers.Concat(response.Content.Headers))
                {
                    headers[header.Key] = string.Join(", ", header.Value);
                }
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var limit = SidecarPermissionMediator.MaxResponseBodyChars;
                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > limit) throw new SidecarHttpException(JsonRpcErrorCodes.TooLarge, "The response is larger than 4 MB.");
                }
                var body = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                return new SidecarHttpResponse((int)response.StatusCode, headers, body);
            }
            catch (HttpRequestException ex) when (ex.InnerException is SidecarHttpException inner)
            {
                throw inner;
            }
        }

        public void Dispose() => _client.Dispose();
    }
}
