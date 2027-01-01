using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>Host request method names a Tier 1 plugin may send (spec §3.6.5).</summary>
    public static class PluginHostMethods
    {
        public const string UiNotify = "ui.notify";
        public const string DocumentGetActive = "document.getActive";
        public const string DocumentReplaceDiagram = "document.replaceDiagram";
        public const string DocumentInsertDiagram = "document.insertDiagram";
        public const string DocumentOpenNew = "document.openNew";
        public const string ClipboardWriteText = "clipboard.writeText";
        public const string StorageGet = "storage.get";
        public const string StorageSet = "storage.set";
        public const string StorageDelete = "storage.delete";
        public const string HostInvoke = "host.invoke";
        public const string ThemeRegister = "theme.register";
        public const string IconPackRegister = "iconPack.register";

        public static IReadOnlyList<string> All { get; } = new[]
        {
            UiNotify, DocumentGetActive, DocumentReplaceDiagram, DocumentInsertDiagram, DocumentOpenNew, ClipboardWriteText,
            StorageGet, StorageSet, StorageDelete, HostInvoke, ThemeRegister, IconPackRegister,
        };

        public static bool IsKnown(string? method) => method != null && All.Contains(method, StringComparer.Ordinal);

        /// <summary>
        /// The permission a method needs; for <see cref="HostInvoke"/> this is <c>host.&lt;service&gt;</c> and depends on
        /// the params, so null is returned here. Unknown method → null.
        /// </summary>
        public static string? RequiredPermission(string? method) => method switch
        {
            UiNotify => "ui.notify",
            DocumentGetActive => "document.read",
            DocumentReplaceDiagram or DocumentInsertDiagram or DocumentOpenNew => "document.write",
            ClipboardWriteText => "clipboard.write",
            StorageGet or StorageSet or StorageDelete => "storage",
            ThemeRegister => "ui.theme",
            IconPackRegister => "ui.iconPack",
            _ => null,
        };
    }

    /// <summary>Error codes returned to plugins (spec §3.6.5).</summary>
    public static class PluginHostErrorCodes
    {
        public const string PermissionDenied = "permission-denied";
        public const string InvalidParams = "invalid-params";
        public const string TooLarge = "too-large";
        public const string Stale = "stale";
        public const string NotAllowed = "not-allowed";
        public const string RateLimited = "rate-limited";
        public const string UnknownMethod = "unknown-method";
        public const string UnknownService = "unknown-service";
        public const string HostError = "host-error";
        public const string Timeout = "timeout";
        public const string Busy = "busy";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = new[]
        {
            PermissionDenied, InvalidParams, TooLarge, Stale, NotAllowed, RateLimited, UnknownMethod, UnknownService,
            HostError, Timeout, Busy, Cancelled,
        };
    }

    /// <summary>Notification tone for <c>ui.notify</c>.</summary>
    public enum PluginNotifyTone { Info, Success, Warning, Error }

    /// <summary>Where <c>document.insertDiagram</c> inserts.</summary>
    public enum PluginInsertPosition { Caret, End }

    /// <summary>A validated host request (one subtype per method).</summary>
    public abstract record PluginHostRequest(string Method);

    public sealed record PluginNotifyRequest(string Message, PluginNotifyTone Tone) : PluginHostRequest(PluginHostMethods.UiNotify);

    public sealed record PluginGetActiveDocumentRequest() : PluginHostRequest(PluginHostMethods.DocumentGetActive);

    public sealed record PluginReplaceDiagramRequest(string DocId, int DiagramIndex, string ExpectedSource, string NewSource)
        : PluginHostRequest(PluginHostMethods.DocumentReplaceDiagram);

    public sealed record PluginInsertDiagramRequest(string DocId, string Source, PluginInsertPosition At)
        : PluginHostRequest(PluginHostMethods.DocumentInsertDiagram);

    /// <summary><paramref name="FileName"/> is the sanitized suggested name with <c>.mmd</c> appended.</summary>
    public sealed record PluginOpenNewDocumentRequest(string Source, string FileName) : PluginHostRequest(PluginHostMethods.DocumentOpenNew);

    public sealed record PluginClipboardWriteRequest(string Text, string InvocationId) : PluginHostRequest(PluginHostMethods.ClipboardWriteText);

    public sealed record PluginStorageGetRequest(string Key) : PluginHostRequest(PluginHostMethods.StorageGet);

    /// <summary><paramref name="ValueJson"/> is the raw JSON of the value (≤ 16 KB).</summary>
    public sealed record PluginStorageSetRequest(string Key, string ValueJson) : PluginHostRequest(PluginHostMethods.StorageSet);

    public sealed record PluginStorageDeleteRequest(string Key) : PluginHostRequest(PluginHostMethods.StorageDelete);

    /// <summary><paramref name="ParamsJson"/> is the raw JSON object passed to the service method.</summary>
    public sealed record PluginHostInvokeRequest(string Service, string ServiceMethod, string ParamsJson) : PluginHostRequest(PluginHostMethods.HostInvoke);

    /// <summary><paramref name="ThemeJson"/> is the raw theme definition, validated further by <c>ThemePresetJson.TryRead</c>.</summary>
    public sealed record PluginThemeRegisterRequest(string ThemeId, string ThemeJson) : PluginHostRequest(PluginHostMethods.ThemeRegister);

    public sealed record PluginIconDefinition(string Name, string Svg, IReadOnlyList<string> Keywords);

    public sealed record PluginIconPackRegisterRequest(string PackId, string Label, IReadOnlyList<PluginIconDefinition> Icons)
        : PluginHostRequest(PluginHostMethods.IconPackRegister);

    /// <summary>Validation outcome: either <see cref="Request"/> or an error code + message for the plugin.</summary>
    public sealed record PluginHostValidationResult(bool IsValid, PluginHostRequest? Request, string? ErrorCode, string? ErrorMessage)
    {
        public static PluginHostValidationResult Ok(PluginHostRequest request) => new(true, request, null, null);

        public static PluginHostValidationResult Fail(string code, string message) => new(false, null, code, message);
    }

    /// <summary>
    /// Host state the validator needs for one request. Delegates are optional: without
    /// <see cref="GetDiagramSource"/> the stale check happens later in the host (which always re-checks anyway).
    /// </summary>
    public sealed record PluginHostRequestContext(
        string PluginId,
        IReadOnlyCollection<string> GrantedPermissions,
        string? ActiveDocId,
        string? InvocationId = null,
        Func<string, bool>? IsLiveInvocation = null,
        PluginNotifyRateLimiter? NotifyLimiter = null,
        Func<string, int, string?>? GetDiagramSource = null,
        IReadOnlyCollection<string>? KnownServices = null);

    /// <summary>
    /// <c>ui.notify</c> limit: 5 notifications per 10 seconds per plugin (spec §3.2.3), a <see cref="TokenBucket"/>
    /// per plugin. Thread-safe.
    /// </summary>
    public sealed class PluginNotifyRateLimiter
    {
        public const int Capacity = 5;
        public const double WindowSeconds = 10;

        private readonly object _gate = new();
        private readonly Func<DateTimeOffset> _clock;
        private readonly Dictionary<string, TokenBucket> _buckets = new(StringComparer.Ordinal);

        public PluginNotifyRateLimiter(Func<DateTimeOffset>? clock = null)
        {
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public bool TryTake(string pluginId)
        {
            lock (_gate)
            {
                if (!_buckets.TryGetValue(pluginId ?? string.Empty, out var bucket))
                {
                    bucket = new TokenBucket(Capacity / WindowSeconds, Capacity, _clock);
                    _buckets[pluginId ?? string.Empty] = bucket;
                }
                return bucket.TryTake();
            }
        }

        public void Reset(string pluginId)
        {
            lock (_gate) _buckets.Remove(pluginId ?? string.Empty);
        }
    }

    /// <summary>
    /// Validates every Tier 1 host request (spec §3.6.5, T7, T8) before the host acts: known method → permission
    /// granted (the renderer check is UX only) → params shape and caps → docId is the active tab → optional stale
    /// check against the current diagram source → clipboard only inside a live command invocation → rate limits.
    /// Pure and static (state lives in the context). Never throws.
    /// </summary>
    public static class PluginHostRequestValidator
    {
        public const int MaxTextLength = 2 * 1024 * 1024;
        public const int MaxNotifyLength = 300;
        public const int MaxSuggestedNameLength = 100;
        public const int MaxDocIdLength = 200;
        public const int MaxStorageKeyLength = 100;
        public const int MaxStorageValueBytes = 16 * 1024;
        public const int MaxServiceParamsBytes = 16 * 1024 * 1024;
        public const int MaxThemeBytes = 64 * 1024;
        public const int MaxIcons = 500;
        public const int MaxIconSvgLength = 64 * 1024;
        public const int MaxIconKeywords = 16;
        public const int MaxKeywordLength = 40;
        public const int MaxDiagramIndex = 10000;
        public const string DefaultDocumentName = "Imported";
        public const string NewDocumentExtension = ".mmd";

        /// <summary>Host services plugins may call through <c>host.invoke</c> in v1.9.</summary>
        public static IReadOnlyCollection<string> DefaultServices { get; } = new[] { "drawio", "plantuml" };

        private static readonly Regex ContributionIdPattern = new(@"^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        private static readonly Regex IconNamePattern = new(@"^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        private static readonly Regex ServiceMethodPattern = new(@"^[A-Za-z][A-Za-z0-9._/-]{0,63}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        private static readonly Regex ServiceNamePattern = new(@"^[a-z][a-z0-9-]{0,31}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        public static PluginHostValidationResult Validate(string? method, JsonElement parameters, PluginHostRequestContext context)
        {
            try
            {
                return ValidateCore(method, parameters, context);
            }
            catch (Exception)
            {
                return PluginHostValidationResult.Fail(PluginHostErrorCodes.InvalidParams, "The request couldn't be read.");
            }
        }

        private static PluginHostValidationResult ValidateCore(string? method, JsonElement p, PluginHostRequestContext context)
        {
            if (context == null) return PluginHostValidationResult.Fail(PluginHostErrorCodes.HostError, "No request context.");
            if (!PluginHostMethods.IsKnown(method))
            {
                return PluginHostValidationResult.Fail(PluginHostErrorCodes.UnknownMethod, $"Unknown host method '{Cut(method, 64)}'.");
            }

            var granted = context.GrantedPermissions ?? Array.Empty<string>();
            var needed = PluginHostMethods.RequiredPermission(method);
            if (needed != null && !granted.Contains(needed, StringComparer.Ordinal))
            {
                return Denied(needed);
            }

            if (p.ValueKind == JsonValueKind.Undefined || p.ValueKind == JsonValueKind.Null)
            {
                p = EmptyObject;
            }
            if (p.ValueKind != JsonValueKind.Object)
            {
                return Invalid("The request parameters must be an object.");
            }

            switch (method)
            {
                case PluginHostMethods.UiNotify:
                    return ValidateNotify(p, context);
                case PluginHostMethods.DocumentGetActive:
                    return PluginHostValidationResult.Ok(new PluginGetActiveDocumentRequest());
                case PluginHostMethods.DocumentReplaceDiagram:
                    return ValidateReplace(p, context);
                case PluginHostMethods.DocumentInsertDiagram:
                    return ValidateInsert(p, context);
                case PluginHostMethods.DocumentOpenNew:
                    return ValidateOpenNew(p);
                case PluginHostMethods.ClipboardWriteText:
                    return ValidateClipboard(p, context);
                case PluginHostMethods.StorageGet:
                case PluginHostMethods.StorageDelete:
                {
                    var key = ReadStorageKey(p, out var error);
                    if (key == null) return error!;
                    return PluginHostValidationResult.Ok(method == PluginHostMethods.StorageGet
                        ? new PluginStorageGetRequest(key)
                        : new PluginStorageDeleteRequest(key));
                }
                case PluginHostMethods.StorageSet:
                    return ValidateStorageSet(p);
                case PluginHostMethods.HostInvoke:
                    return ValidateHostInvoke(p, context, granted);
                case PluginHostMethods.ThemeRegister:
                    return ValidateTheme(p);
                case PluginHostMethods.IconPackRegister:
                    return ValidateIconPack(p);
                default:
                    return PluginHostValidationResult.Fail(PluginHostErrorCodes.UnknownMethod, "Unknown host method.");
            }
        }

        private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();

        private static PluginHostValidationResult ValidateNotify(JsonElement p, PluginHostRequestContext context)
        {
            if (!TryGetString(p, "message", out var message) || string.IsNullOrWhiteSpace(message))
            {
                return Invalid("'message' is required.");
            }
            if (message.Length > MaxNotifyLength) return TooLarge($"Notifications are limited to {MaxNotifyLength} characters.");

            var tone = PluginNotifyTone.Info;
            if (p.TryGetProperty("tone", out var toneElement) && toneElement.ValueKind != JsonValueKind.Null)
            {
                if (toneElement.ValueKind != JsonValueKind.String) return Invalid("'tone' must be info, success, warning or error.");
                switch (toneElement.GetString())
                {
                    case "info": tone = PluginNotifyTone.Info; break;
                    case "success": tone = PluginNotifyTone.Success; break;
                    case "warning": tone = PluginNotifyTone.Warning; break;
                    case "error": tone = PluginNotifyTone.Error; break;
                    default: return Invalid("'tone' must be info, success, warning or error.");
                }
            }

            if (context.NotifyLimiter != null && !context.NotifyLimiter.TryTake(context.PluginId))
            {
                return PluginHostValidationResult.Fail(PluginHostErrorCodes.RateLimited, "Too many notifications. Try again in a few seconds.");
            }

            return PluginHostValidationResult.Ok(new PluginNotifyRequest(PluginLogFilter.FlattenControlCharacters(message.Trim()), tone));
        }

        private static PluginHostValidationResult? CheckActiveDoc(string? docId, PluginHostRequestContext context)
        {
            if (string.IsNullOrEmpty(docId)) return Invalid("'docId' is required.");
            if (docId.Length > MaxDocIdLength) return Invalid("'docId' is too long.");
            if (string.IsNullOrEmpty(context.ActiveDocId) || !string.Equals(docId, context.ActiveDocId, StringComparison.Ordinal))
            {
                return PluginHostValidationResult.Fail(PluginHostErrorCodes.NotAllowed, "Plugins can only change the active document.");
            }
            return null;
        }

        private static PluginHostValidationResult ValidateReplace(JsonElement p, PluginHostRequestContext context)
        {
            TryGetString(p, "docId", out var docId);
            var docError = CheckActiveDoc(docId, context);
            if (docError != null) return docError;

            if (!TryGetInt(p, "diagramIndex", out var index) || index < 0 || index > MaxDiagramIndex)
            {
                return Invalid("'diagramIndex' must be a whole number ≥ 0.");
            }
            if (!TryGetString(p, "expectedSource", out var expected)) return Invalid("'expectedSource' is required.");
            if (!TryGetString(p, "newSource", out var newSource)) return Invalid("'newSource' is required.");
            if (expected.Length > MaxTextLength || newSource.Length > MaxTextLength) return TooLarge("Diagram text is limited to 2 MB.");
            if (string.IsNullOrWhiteSpace(newSource)) return Invalid("'newSource' can't be empty.");

            if (context.GetDiagramSource != null)
            {
                var current = context.GetDiagramSource(docId!, index);
                if (current == null) return Invalid("There's no diagram at that index.");
                if (!string.Equals(current, expected, StringComparison.Ordinal))
                {
                    return PluginHostValidationResult.Fail(PluginHostErrorCodes.Stale, "The diagram changed. Try again.");
                }
            }

            return PluginHostValidationResult.Ok(new PluginReplaceDiagramRequest(docId!, index, expected, newSource));
        }

        private static PluginHostValidationResult ValidateInsert(JsonElement p, PluginHostRequestContext context)
        {
            TryGetString(p, "docId", out var docId);
            var docError = CheckActiveDoc(docId, context);
            if (docError != null) return docError;

            if (!TryGetString(p, "source", out var source) || string.IsNullOrWhiteSpace(source)) return Invalid("'source' is required.");
            if (source.Length > MaxTextLength) return TooLarge("Diagram text is limited to 2 MB.");

            var at = PluginInsertPosition.Caret;
            if (p.TryGetProperty("at", out var atElement) && atElement.ValueKind != JsonValueKind.Null)
            {
                var atText = atElement.ValueKind == JsonValueKind.String ? atElement.GetString() : null;
                if (atText == "caret") at = PluginInsertPosition.Caret;
                else if (atText == "end") at = PluginInsertPosition.End;
                else return Invalid("'at' must be 'caret' or 'end'.");
            }

            return PluginHostValidationResult.Ok(new PluginInsertDiagramRequest(docId!, source, at));
        }

        private static PluginHostValidationResult ValidateOpenNew(JsonElement p)
        {
            if (!TryGetString(p, "source", out var source) || string.IsNullOrWhiteSpace(source)) return Invalid("'source' is required.");
            if (source.Length > MaxTextLength) return TooLarge("Documents opened by plugins are limited to 2 MB.");

            string? suggested = null;
            if (p.TryGetProperty("suggestedName", out var nameElement) && nameElement.ValueKind != JsonValueKind.Null)
            {
                if (nameElement.ValueKind != JsonValueKind.String) return Invalid("'suggestedName' must be a string.");
                suggested = nameElement.GetString();
                if (suggested != null && suggested.Length > MaxSuggestedNameLength) return TooLarge($"'suggestedName' is limited to {MaxSuggestedNameLength} characters.");
            }

            return PluginHostValidationResult.Ok(new PluginOpenNewDocumentRequest(source, SanitizeDocumentName(suggested)));
        }

        private static PluginHostValidationResult ValidateClipboard(JsonElement p, PluginHostRequestContext context)
        {
            if (!TryGetString(p, "text", out var text)) return Invalid("'text' is required.");
            if (text.Length > MaxTextLength) return TooLarge("Clipboard text is limited to 2 MB.");

            var invocation = context.InvocationId;
            if (string.IsNullOrEmpty(invocation) || context.IsLiveInvocation == null || !context.IsLiveInvocation(invocation))
            {
                return PluginHostValidationResult.Fail(PluginHostErrorCodes.NotAllowed, "Plugins can only copy to the clipboard while you run one of their commands.");
            }

            return PluginHostValidationResult.Ok(new PluginClipboardWriteRequest(text, invocation));
        }

        private static string? ReadStorageKey(JsonElement p, out PluginHostValidationResult? error)
        {
            error = null;
            if (!TryGetString(p, "key", out var key) || key.Length == 0)
            {
                error = Invalid("'key' is required.");
                return null;
            }
            if (key.Length > MaxStorageKeyLength)
            {
                error = TooLarge($"Storage keys are limited to {MaxStorageKeyLength} characters.");
                return null;
            }
            if (key.Any(char.IsControl))
            {
                error = Invalid("Storage keys can't contain control characters.");
                return null;
            }
            return key;
        }

        private static PluginHostValidationResult ValidateStorageSet(JsonElement p)
        {
            var key = ReadStorageKey(p, out var error);
            if (key == null) return error!;
            if (!p.TryGetProperty("value", out var value)) return Invalid("'value' is required.");
            var raw = value.GetRawText();
            if (Encoding.UTF8.GetByteCount(raw) > MaxStorageValueBytes) return TooLarge("Stored values are limited to 16 KB.");
            return PluginHostValidationResult.Ok(new PluginStorageSetRequest(key, raw));
        }

        private static PluginHostValidationResult ValidateHostInvoke(JsonElement p, PluginHostRequestContext context, IReadOnlyCollection<string> granted)
        {
            if (!TryGetString(p, "service", out var service) || !IsMatch(ServiceNamePattern, service))
            {
                return Invalid("'service' is required.");
            }
            var known = context.KnownServices ?? DefaultServices;
            if (!known.Contains(service, StringComparer.Ordinal))
            {
                return PluginHostValidationResult.Fail(PluginHostErrorCodes.UnknownService, $"Unknown host service '{service}'.");
            }
            var permission = "host." + service;
            if (!granted.Contains(permission, StringComparer.Ordinal)) return Denied(permission);

            if (!TryGetString(p, "method", out var serviceMethod) || !IsMatch(ServiceMethodPattern, serviceMethod))
            {
                return Invalid("'method' is required.");
            }

            var paramsJson = "{}";
            if (p.TryGetProperty("params", out var inner) && inner.ValueKind != JsonValueKind.Null)
            {
                if (inner.ValueKind != JsonValueKind.Object) return Invalid("'params' must be an object.");
                paramsJson = inner.GetRawText();
                if (paramsJson.Length > MaxServiceParamsBytes) return TooLarge("Service parameters are limited to 16 MB.");
            }

            return PluginHostValidationResult.Ok(new PluginHostInvokeRequest(service, serviceMethod, paramsJson));
        }

        private static PluginHostValidationResult ValidateTheme(JsonElement p)
        {
            var raw = p.GetRawText();
            if (Encoding.UTF8.GetByteCount(raw) > MaxThemeBytes) return TooLarge("Theme definitions are limited to 64 KB.");
            if (!TryGetString(p, "id", out var id) || !IsMatch(ContributionIdPattern, id))
            {
                return Invalid("Theme 'id' must use lowercase letters, digits and '-'.");
            }
            return PluginHostValidationResult.Ok(new PluginThemeRegisterRequest(id, raw));
        }

        private static PluginHostValidationResult ValidateIconPack(JsonElement p)
        {
            if (!TryGetString(p, "id", out var id) || !IsMatch(ContributionIdPattern, id))
            {
                return Invalid("Icon pack 'id' must use lowercase letters, digits and '-'.");
            }
            if (!TryGetString(p, "label", out var label) || string.IsNullOrWhiteSpace(label) || label.Trim().Length > 60)
            {
                return Invalid("Icon pack 'label' must be 1–60 characters.");
            }
            if (!p.TryGetProperty("icons", out var icons) || icons.ValueKind != JsonValueKind.Array)
            {
                return Invalid("'icons' must be a list.");
            }
            if (icons.GetArrayLength() == 0) return Invalid("'icons' can't be empty.");
            if (icons.GetArrayLength() > MaxIcons) return TooLarge($"Icon packs are limited to {MaxIcons} icons.");

            var list = new List<PluginIconDefinition>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var icon in icons.EnumerateArray())
            {
                if (icon.ValueKind != JsonValueKind.Object) return Invalid($"icons[{index}] must be an object.");
                if (!TryGetString(icon, "name", out var name) || !IsMatch(IconNamePattern, name))
                {
                    return Invalid($"icons[{index}].name must use lowercase letters, digits and '-'.");
                }
                if (!names.Add(name)) return Invalid($"Two icons use the name '{name}'.");
                if (!TryGetString(icon, "svg", out var svg) || string.IsNullOrWhiteSpace(svg)) return Invalid($"icons[{index}].svg is required.");
                if (svg.Length > MaxIconSvgLength) return TooLarge($"icons[{index}].svg is larger than 64 KB.");

                var keywords = new List<string>();
                if (icon.TryGetProperty("keywords", out var kw) && kw.ValueKind != JsonValueKind.Null)
                {
                    if (kw.ValueKind != JsonValueKind.Array) return Invalid($"icons[{index}].keywords must be a list of strings.");
                    foreach (var k in kw.EnumerateArray())
                    {
                        if (k.ValueKind != JsonValueKind.String) return Invalid($"icons[{index}].keywords must be a list of strings.");
                        var text = k.GetString() ?? string.Empty;
                        if (text.Length == 0 || text.Length > MaxKeywordLength || text.Any(char.IsControl)) continue;
                        if (keywords.Count < MaxIconKeywords) keywords.Add(text);
                    }
                }

                list.Add(new PluginIconDefinition(name, svg, keywords));
                index++;
            }

            return PluginHostValidationResult.Ok(new PluginIconPackRegisterRequest(id, label.Trim(), list));
        }

        /// <summary>
        /// <c>document.openNew</c> name rule: keep <c>[\w .-]</c>, trim dots/spaces, cut to 100, drop a trailing
        /// <c>.mmd</c>, guard device names, default "Imported", append <c>.mmd</c>.
        /// </summary>
        public static string SanitizeDocumentName(string? suggested)
        {
            var builder = new StringBuilder();
            foreach (var c in suggested ?? string.Empty)
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == ' ' || c == '.' || c == '-') builder.Append(c);
            }
            var name = builder.ToString().Trim(' ', '.');
            while (name.Contains("..", StringComparison.Ordinal)) name = name.Replace("..", ".", StringComparison.Ordinal);
            if (name.EndsWith(NewDocumentExtension, StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - NewDocumentExtension.Length).Trim(' ', '.');
            }
            if (name.Length > MaxSuggestedNameLength) name = name.Substring(0, MaxSuggestedNameLength).Trim(' ', '.');
            if (name.Length == 0) name = DefaultDocumentName;
            if (PluginPathSafety.IsDeviceName(name)) name = "_" + name;
            return name + NewDocumentExtension;
        }

        private static bool TryGetString(JsonElement obj, string name, out string value)
        {
            value = string.Empty;
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String) return false;
            value = element.GetString() ?? string.Empty;
            return true;
        }

        private static bool TryGetInt(JsonElement obj, string name, out int value)
        {
            value = 0;
            if (!obj.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Number) return false;
            return element.TryGetInt32(out value);
        }

        private static bool IsMatch(Regex regex, string value)
        {
            try { return regex.IsMatch(value); } catch (RegexMatchTimeoutException) { return false; }
        }

        private static string Cut(string? text, int max) =>
            string.IsNullOrEmpty(text) ? string.Empty : PluginLogFilter.FlattenControlCharacters(text.Length > max ? text.Substring(0, max) : text);

        private static PluginHostValidationResult Denied(string permission) =>
            PluginHostValidationResult.Fail(PluginHostErrorCodes.PermissionDenied, $"This plugin doesn't have the '{permission}' permission.");

        private static PluginHostValidationResult Invalid(string message) =>
            PluginHostValidationResult.Fail(PluginHostErrorCodes.InvalidParams, message);

        private static PluginHostValidationResult TooLarge(string message) =>
            PluginHostValidationResult.Fail(PluginHostErrorCodes.TooLarge, message);
    }
}
