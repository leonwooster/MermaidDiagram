using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Hand-written <c>.mermaidlint.json</c> validation (NJsonSchema is banned; same style as the plugin
    /// manifest parser). Codes: CFG001 newer version, CFG002 invalid JSON / root / size, CFG003 unknown rule id,
    /// CFG004 wrong type or value, CFG005 number out of range, CFG006 unknown key (warning), CFG007 invalid glob,
    /// CFG008 unknown preset. Every diagnostic carries a JSON pointer and 1-based line/column.
    /// </summary>
    public static class LintConfigSchema
    {
        public const string NewerVersion = "CFG001";
        public const string InvalidJson = "CFG002";
        public const string UnknownRule = "CFG003";
        public const string WrongType = "CFG004";
        public const string OutOfRange = "CFG005";
        public const string UnknownKey = "CFG006";
        public const string InvalidGlob = "CFG007";
        public const string UnknownPreset = "CFG008";

        public const int MinThreshold = 1;
        public const int MaxThreshold = 10000;

        public static IReadOnlyList<string> TopLevelKeys { get; } = new[]
        {
            "$schema", "version", "extends", "diagramTypes", "rules", "thresholds", "naming", "ignore", "ignoreElements", "health", "failOn", "reportOrphanDocuments"
        };

        public static IReadOnlyList<string> PresetNames { get; } = new[] { "recommended", "strict", "none" };
        public static IReadOnlyList<string> SeverityNames { get; } = new[] { "off", "info", "warn", "error" };
        public static IReadOnlyList<string> FailOnNames { get; } = new[] { "error", "warn", "info", "never" };

        /// <summary>Non-threshold rule options (name → JSON kind).</summary>
        public static IReadOnlyDictionary<string, JsonValueKind> ExtraRuleOptions { get; } = new Dictionary<string, JsonValueKind>(StringComparer.Ordinal)
        {
            ["includeState"] = JsonValueKind.True,
            ["allTypes"] = JsonValueKind.True,
            ["legendPattern"] = JsonValueKind.String,
            ["idSource"] = JsonValueKind.String,
            ["requireEdgeLabels"] = JsonValueKind.String
        };

        /// <summary>Validates a parsed document. <paramref name="positions"/> maps JSON pointers to 1-based (line, column).</summary>
        public static IReadOnlyList<LintConfigDiagnostic> Validate(JsonElement root, IReadOnlyDictionary<string, (int Line, int Column)> positions, string? path = null)
        {
            var list = new List<LintConfigDiagnostic>();
            void Add(string code, LintSeverity sev, string message, string pointer)
            {
                positions.TryGetValue(pointer, out var pos);
                list.Add(new LintConfigDiagnostic(code, sev, message, pointer, pos.Line, pos.Column, path));
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                Add(InvalidJson, LintSeverity.Error, "The configuration must be a JSON object", string.Empty);
                return list;
            }

            foreach (var prop in root.EnumerateObject())
            {
                var ptr = "/" + Escape(prop.Name);
                var v = prop.Value;
                switch (prop.Name)
                {
                    case "$schema":
                        if (v.ValueKind != JsonValueKind.String) Add(WrongType, LintSeverity.Error, "\"$schema\" must be a string", ptr);
                        break;
                    case "version":
                        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version < 1)
                            Add(WrongType, LintSeverity.Error, "\"version\" must be the integer 1", ptr);
                        else if (version > 1)
                            Add(NewerVersion, LintSeverity.Error, $"This configuration was written by a newer version (version {version}); defaults are used", ptr);
                        break;
                    case "extends":
                        if (v.ValueKind != JsonValueKind.String) Add(WrongType, LintSeverity.Error, "\"extends\" must be a string", ptr);
                        else if (!PresetNames.Contains(v.GetString())) Add(UnknownPreset, LintSeverity.Error, $"Unknown preset '{v.GetString()}' (use recommended, strict or none)", ptr);
                        break;
                    case "diagramTypes":
                        ValidateStringArray(v, ptr, Add, s => LintEffectiveConfig.SupportedDiagramTypes.Contains(s),
                            s => $"Unknown diagram type '{s}' (supported: {string.Join(", ", LintEffectiveConfig.SupportedDiagramTypes)})");
                        break;
                    case "rules":
                        ValidateRules(v, ptr, Add);
                        break;
                    case "thresholds":
                        if (v.ValueKind != JsonValueKind.Object) { Add(WrongType, LintSeverity.Error, "\"thresholds\" must be an object", ptr); break; }
                        foreach (var t in v.EnumerateObject())
                        {
                            var tptr = ptr + "/" + Escape(t.Name);
                            if (!LintEffectiveConfig.DefaultThresholds.ContainsKey(t.Name)) Add(UnknownKey, LintSeverity.Warn, $"Unknown threshold '{t.Name}' (ignored)", tptr);
                            else ValidateThreshold(t.Value, tptr, t.Name, Add);
                        }

                        break;
                    case "naming":
                        if (v.ValueKind != JsonValueKind.Object) { Add(WrongType, LintSeverity.Error, "\"naming\" must be an object", ptr); break; }
                        foreach (var n in v.EnumerateObject())
                        {
                            var nptr = ptr + "/" + Escape(n.Name);
                            IReadOnlyList<string>? allowed = n.Name switch
                            {
                                "idCasing" => LintEffectiveConfig.IdCasingValues,
                                "requireEdgeLabels" => LintEffectiveConfig.EdgeLabelModes,
                                "direction" => LintEffectiveConfig.DirectionValues,
                                _ => null
                            };
                            if (allowed == null) { Add(UnknownKey, LintSeverity.Warn, $"Unknown naming option '{n.Name}' (ignored)", nptr); continue; }
                            if (n.Value.ValueKind != JsonValueKind.String || !allowed.Contains(n.Value.GetString()))
                                Add(WrongType, LintSeverity.Error, $"\"{n.Name}\" must be one of: {string.Join(", ", allowed)}", nptr);
                        }

                        break;
                    case "ignore":
                        ValidateStringArray(v, ptr, Add, null, null, glob: true);
                        break;
                    case "ignoreElements":
                        ValidateStringArray(v, ptr, Add, null, null);
                        break;
                    case "health":
                        ValidateHealth(v, ptr, Add);
                        break;
                    case "failOn":
                        if (v.ValueKind != JsonValueKind.String || !FailOnNames.Contains(v.GetString()))
                            Add(WrongType, LintSeverity.Error, "\"failOn\" must be one of: error, warn, info, never", ptr);
                        break;
                    case "reportOrphanDocuments":
                        if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) Add(WrongType, LintSeverity.Error, "\"reportOrphanDocuments\" must be true or false", ptr);
                        break;
                    default:
                        Add(UnknownKey, LintSeverity.Warn, $"Unknown key '{prop.Name}' (ignored)", ptr);
                        break;
                }
            }

            return list;
        }

        private static void ValidateRules(JsonElement v, string ptr, Action<string, LintSeverity, string, string> add)
        {
            if (v.ValueKind != JsonValueKind.Object) { add(WrongType, LintSeverity.Error, "\"rules\" must be an object", ptr); return; }
            foreach (var r in v.EnumerateObject())
            {
                var rptr = ptr + "/" + Escape(r.Name);
                if (!LintRuleCatalog.IsKnownId(r.Name)) { add(UnknownRule, LintSeverity.Error, $"Unknown rule id '{r.Name}'", rptr); continue; }
                if (r.Value.ValueKind == JsonValueKind.String)
                {
                    if (!SeverityNames.Contains(r.Value.GetString())) add(WrongType, LintSeverity.Error, $"Severity of {r.Name} must be one of: off, info, warn, error", rptr);
                    continue;
                }

                if (r.Value.ValueKind != JsonValueKind.Object) { add(WrongType, LintSeverity.Error, $"{r.Name} must be a severity string or an object", rptr); continue; }
                foreach (var p in r.Value.EnumerateObject())
                {
                    var pptr = rptr + "/" + Escape(p.Name);
                    if (p.Name == "severity")
                    {
                        if (p.Value.ValueKind != JsonValueKind.String || !SeverityNames.Contains(p.Value.GetString()))
                            add(WrongType, LintSeverity.Error, "\"severity\" must be one of: off, info, warn, error", pptr);
                    }
                    else if (p.Name == "options")
                    {
                        if (p.Value.ValueKind != JsonValueKind.Object) { add(WrongType, LintSeverity.Error, "\"options\" must be an object", pptr); continue; }
                        foreach (var o in p.Value.EnumerateObject())
                        {
                            var optr = pptr + "/" + Escape(o.Name);
                            if (LintEffectiveConfig.DefaultThresholds.ContainsKey(o.Name)) ValidateThreshold(o.Value, optr, o.Name, add);
                            else if (ExtraRuleOptions.TryGetValue(o.Name, out var kind))
                            {
                                var ok = kind == JsonValueKind.True ? o.Value.ValueKind is JsonValueKind.True or JsonValueKind.False : o.Value.ValueKind == kind;
                                if (!ok) add(WrongType, LintSeverity.Error, $"Option '{o.Name}' has the wrong type", optr);
                            }
                            else add(UnknownKey, LintSeverity.Warn, $"Unknown option '{o.Name}' (ignored)", optr);
                        }
                    }
                    else add(UnknownKey, LintSeverity.Warn, $"Unknown key '{p.Name}' (ignored)", pptr);
                }
            }
        }

        private static void ValidateHealth(JsonElement v, string ptr, Action<string, LintSeverity, string, string> add)
        {
            if (v.ValueKind != JsonValueKind.Object) { add(WrongType, LintSeverity.Error, "\"health\" must be an object", ptr); return; }
            foreach (var h in v.EnumerateObject())
            {
                var hptr = ptr + "/" + Escape(h.Name);
                if (h.Name == "minScore")
                {
                    if (h.Value.ValueKind != JsonValueKind.Number || !h.Value.TryGetInt32(out var min)) add(WrongType, LintSeverity.Error, "\"minScore\" must be an integer", hptr);
                    else if (min < 0 || min > 100) add(OutOfRange, LintSeverity.Error, "\"minScore\" must be between 0 and 100", hptr);
                }
                else if (h.Name == "weights")
                {
                    if (h.Value.ValueKind != JsonValueKind.Object) { add(WrongType, LintSeverity.Error, "\"weights\" must be an object", hptr); continue; }
                    var sum = 0;
                    foreach (var w in h.Value.EnumerateObject())
                    {
                        var wptr = hptr + "/" + Escape(w.Name);
                        if (w.Name is not ("structure" or "complexity" or "readability")) { add(UnknownKey, LintSeverity.Warn, $"Unknown weight '{w.Name}' (ignored)", wptr); continue; }
                        if (w.Value.ValueKind != JsonValueKind.Number || !w.Value.TryGetInt32(out var weight)) add(WrongType, LintSeverity.Error, $"Weight '{w.Name}' must be an integer", wptr);
                        else if (weight < 0 || weight > 1000) add(OutOfRange, LintSeverity.Error, $"Weight '{w.Name}' must be between 0 and 1000", wptr);
                        else sum += weight;
                    }

                    if (sum == 0 && h.Value.EnumerateObject().Any()) add(OutOfRange, LintSeverity.Error, "At least one health weight must be greater than 0", hptr);
                }
                else add(UnknownKey, LintSeverity.Warn, $"Unknown key '{h.Name}' (ignored)", hptr);
            }
        }

        private static void ValidateThreshold(JsonElement v, string ptr, string name, Action<string, LintSeverity, string, string> add)
        {
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var value)) add(WrongType, LintSeverity.Error, $"\"{name}\" must be an integer", ptr);
            else if (value < MinThreshold || value > MaxThreshold) add(OutOfRange, LintSeverity.Error, $"\"{name}\" must be between {MinThreshold} and {MaxThreshold}", ptr);
        }

        private static void ValidateStringArray(JsonElement v, string ptr, Action<string, LintSeverity, string, string> add,
            Func<string, bool>? allowed, Func<string, string>? message, bool glob = false)
        {
            if (v.ValueKind != JsonValueKind.Array) { add(WrongType, LintSeverity.Error, $"\"{ptr.TrimStart('/')}\" must be an array of strings", ptr); return; }
            var i = 0;
            foreach (var item in v.EnumerateArray())
            {
                var iptr = ptr + "/" + i++;
                if (item.ValueKind != JsonValueKind.String) { add(WrongType, LintSeverity.Error, "Array items must be strings", iptr); continue; }
                var s = item.GetString() ?? string.Empty;
                if (allowed != null && !allowed(s)) add(WrongType, LintSeverity.Error, message!(s), iptr);
                if (glob && !PathGlob.IsValid(s, out var error)) add(InvalidGlob, LintSeverity.Error, $"Invalid glob '{s}': {error}", iptr);
            }
        }

        /// <summary>RFC 6901 escaping of one pointer segment.</summary>
        public static string Escape(string segment) => segment.Replace("~", "~0").Replace("/", "~1");

        /// <summary>
        /// Maps every value's JSON pointer to its 1-based line/column (the token start) with a
        /// <see cref="Utf8JsonReader"/> pass (comments skipped, trailing commas allowed).
        /// </summary>
        public static IReadOnlyDictionary<string, (int Line, int Column)> MapPositions(byte[] utf8, int maxDepth)
        {
            var map = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = maxDepth });
            var stack = new Stack<(bool IsArray, string Pointer, int Index)>();
            string? pendingProperty = null;
            var lineStarts = new List<int> { 0 };
            for (var i = 0; i < utf8.Length; i++) if (utf8[i] == (byte)'\n') lineStarts.Add(i + 1);
            (int, int) Pos(long offset)
            {
                var idx = lineStarts.BinarySearch((int)offset);
                if (idx < 0) idx = ~idx - 1;
                var start = lineStarts[idx];
                var col = Encoding.UTF8.GetCharCount(utf8, start, (int)offset - start) + 1;
                return (idx + 1, col);
            }

            string CurrentPointer()
            {
                if (stack.Count == 0) return string.Empty;
                var top = stack.Peek();
                if (top.IsArray)
                {
                    stack.Pop();
                    stack.Push((true, top.Pointer, top.Index + 1));
                    return top.Pointer + "/" + top.Index;
                }

                return top.Pointer + "/" + Escape(pendingProperty ?? string.Empty);
            }

            try
            {
                while (reader.Read())
                {
                    switch (reader.TokenType)
                    {
                        case JsonTokenType.PropertyName:
                            pendingProperty = reader.GetString();
                            map.TryAdd(stack.Peek().Pointer + "/" + Escape(pendingProperty ?? string.Empty), Pos(reader.TokenStartIndex));
                            break;
                        case JsonTokenType.StartObject:
                        case JsonTokenType.StartArray:
                        {
                            var ptr = CurrentPointer();
                            if (stack.Count == 0 || stack.Peek().IsArray) map.TryAdd(ptr, Pos(reader.TokenStartIndex));
                            stack.Push((reader.TokenType == JsonTokenType.StartArray, ptr, 0));
                            break;
                        }
                        case JsonTokenType.EndObject:
                        case JsonTokenType.EndArray:
                            stack.Pop();
                            break;
                        default:
                        {
                            var ptr = CurrentPointer();
                            if (stack.Count > 0 && stack.Peek().IsArray) map.TryAdd(ptr, Pos(reader.TokenStartIndex));
                            break;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // positions collected so far are still useful
            }

            return map;
        }
    }
}
