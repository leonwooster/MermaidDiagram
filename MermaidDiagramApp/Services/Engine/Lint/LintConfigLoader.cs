using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>Loader output: the config to use and everything found while reading it.</summary>
    public sealed record LintConfigLoadResult(LintEffectiveConfig Config, IReadOnlyList<LintConfigDiagnostic> Diagnostics)
    {
        public bool HasErrors => Diagnostics.Any(d => d.Severity == LintSeverity.Error);
    }

    /// <summary>
    /// Reads <c>.mermaidlint.json</c> (spec §4.5): comments and trailing commas allowed, depth 16, 256 KB cap,
    /// hand-validated by <see cref="LintConfigSchema"/>. A config with errors is not applied: the recommended
    /// defaults are returned together with the CFG errors. Also finds the file and generates the default
    /// file and the JSON Schema shipped as <c>Assets/mermaidlint.schema.json</c>.
    /// </summary>
    public static class LintConfigLoader
    {
        public const string FileName = ".mermaidlint.json";
        public const string SchemaFileName = "mermaidlint.schema.json";
        public const int MaxBytes = 256 * 1024;
        public const int MaxDepth = 16;

        public static LintConfigLoadResult Load(string? jsonText, string? path)
        {
            var defaults = LintEffectiveConfig.Default with { SourcePath = path };
            LintConfigLoadResult Fail(LintConfigDiagnostic d) => new(defaults with { Diagnostics = new[] { d } }, new[] { d });

            var bytes = Encoding.UTF8.GetBytes(jsonText ?? string.Empty);
            if (bytes.Length > MaxBytes)
                return Fail(new LintConfigDiagnostic(LintConfigSchema.InvalidJson, LintSeverity.Error, $"The configuration is larger than {MaxBytes / 1024} KB", string.Empty, 1, 1, path));
            if (string.IsNullOrWhiteSpace(jsonText))
                return Fail(new LintConfigDiagnostic(LintConfigSchema.InvalidJson, LintSeverity.Error, "The configuration is empty", string.Empty, 1, 1, path));

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = MaxDepth });
            }
            catch (JsonException ex)
            {
                var line = (int)(ex.LineNumber ?? 0) + 1;
                var col = (int)(ex.BytePositionInLine ?? 0) + 1;
                return Fail(new LintConfigDiagnostic(LintConfigSchema.InvalidJson, LintSeverity.Error, "Invalid JSON: " + FirstSentence(ex.Message), string.Empty, line, col, path));
            }

            using (doc)
            {
                var positions = LintConfigSchema.MapPositions(bytes, MaxDepth);
                var diagnostics = LintConfigSchema.Validate(doc.RootElement, positions, path);
                if (diagnostics.Any(d => d.Severity == LintSeverity.Error))
                {
                    return new LintConfigLoadResult(defaults with { Diagnostics = diagnostics }, diagnostics);
                }

                var config = Apply(doc.RootElement) with { SourcePath = path, Diagnostics = diagnostics };
                return new LintConfigLoadResult(config, diagnostics);
            }
        }

        /// <summary>Reads and loads a file (missing/unreadable → recommended defaults with a CFG002 error).</summary>
        public static LintConfigLoadResult LoadFile(string path, Func<string, string?>? readText = null)
        {
            string? text;
            try
            {
                if (readText != null) text = readText(path);
                else
                {
                    var info = new FileInfo(path);
                    text = !info.Exists ? null : info.Length > MaxBytes ? new string(' ', MaxBytes + 1) : File.ReadAllText(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                text = null;
            }

            if (text == null)
            {
                var d = new LintConfigDiagnostic(LintConfigSchema.InvalidJson, LintSeverity.Error, "The configuration file can't be read", string.Empty, 0, 0, path);
                return new LintConfigLoadResult(LintEffectiveConfig.Default with { SourcePath = path, Diagnostics = new[] { d } }, new[] { d });
            }

            return Load(text, path);
        }

        /// <summary>
        /// Nearest <c>.mermaidlint.json</c> from <paramref name="startFolder"/> upward. The search stops after the
        /// workspace root, a folder containing <c>.git</c>, or the filesystem root. Null when none.
        /// </summary>
        public static string? FindConfigFile(string startFolder, string? workspaceRoot = null, Func<string, bool>? fileExists = null, Func<string, bool>? directoryExists = null)
        {
            if (string.IsNullOrEmpty(startFolder)) return null;
            fileExists ??= File.Exists;
            directoryExists ??= Directory.Exists;
            var root = string.IsNullOrEmpty(workspaceRoot) ? null : Trim(workspaceRoot!);
            var dir = Trim(startFolder);
            for (var guard = 0; guard < 256 && !string.IsNullOrEmpty(dir); guard++)
            {
                var candidate = Path.Combine(dir, FileName);
                if (fileExists(candidate)) return candidate;
                if (root != null && string.Equals(dir, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return null;
                var git = Path.Combine(dir, ".git");
                if (directoryExists(git) || fileExists(git)) return null;
                var parent = Path.GetDirectoryName(dir);
                if (string.IsNullOrEmpty(parent) || parent == dir) return null;
                dir = Trim(parent);
            }

            return null;

            static string Trim(string p) => p.Length > 1 ? p.TrimEnd('/', '\\') is { Length: > 0 } t ? (t.EndsWith(":", StringComparison.Ordinal) ? t + Path.DirectorySeparatorChar : t) : p : p;
        }

        private static LintEffectiveConfig Apply(JsonElement root)
        {
            var preset = LintPreset.Recommended;
            if (root.TryGetProperty("extends", out var ext))
            {
                preset = ext.GetString() switch { "strict" => LintPreset.Strict, "none" => LintPreset.None, _ => LintPreset.Recommended };
            }

            var cfg = LintEffectiveConfig.ForPreset(preset);
            if (root.TryGetProperty("diagramTypes", out var types))
                cfg = cfg with { DiagramTypes = types.EnumerateArray().Select(t => t.GetString()!).Distinct(StringComparer.Ordinal).ToList() };

            if (root.TryGetProperty("thresholds", out var thresholds))
            {
                var dict = new Dictionary<string, int>(cfg.Thresholds, StringComparer.Ordinal);
                foreach (var t in thresholds.EnumerateObject())
                {
                    if (dict.ContainsKey(t.Name)) dict[t.Name] = t.Value.GetInt32();
                }

                cfg = cfg with { Thresholds = dict };
            }

            if (root.TryGetProperty("rules", out var rules))
            {
                var dict = new Dictionary<string, LintRuleSetting>(StringComparer.Ordinal);
                foreach (var r in rules.EnumerateObject())
                {
                    LintSeverity? severity = null;
                    var options = new Dictionary<string, object>(StringComparer.Ordinal);
                    if (r.Value.ValueKind == JsonValueKind.String)
                    {
                        if (LintEffectiveConfig.TryParseSeverity(r.Value.GetString(), out var s)) severity = s;
                    }
                    else
                    {
                        if (r.Value.TryGetProperty("severity", out var sv) && LintEffectiveConfig.TryParseSeverity(sv.GetString(), out var s)) severity = s;
                        if (r.Value.TryGetProperty("options", out var opts))
                        {
                            foreach (var o in opts.EnumerateObject())
                            {
                                object? value = o.Value.ValueKind switch
                                {
                                    JsonValueKind.Number when o.Value.TryGetInt32(out var i) => i,
                                    JsonValueKind.Number => o.Value.GetDouble(),
                                    JsonValueKind.String => o.Value.GetString(),
                                    JsonValueKind.True => true,
                                    JsonValueKind.False => false,
                                    _ => null
                                };
                                if (value != null) options[o.Name] = value;
                            }
                        }
                    }

                    dict[r.Name] = new LintRuleSetting(severity, options);
                }

                cfg = cfg with { Rules = dict };
            }

            if (root.TryGetProperty("naming", out var naming))
            {
                if (naming.TryGetProperty("idCasing", out var ic)) cfg = cfg with { IdCasing = ic.GetString()! };
                if (naming.TryGetProperty("requireEdgeLabels", out var rel)) cfg = cfg with { RequireEdgeLabels = rel.GetString()! };
                if (naming.TryGetProperty("direction", out var dir)) cfg = cfg with { DefaultDirection = dir.GetString()! };
            }

            if (root.TryGetProperty("ignore", out var ignore)) cfg = cfg with { Ignore = ignore.EnumerateArray().Select(i => i.GetString()!).ToList() };
            if (root.TryGetProperty("ignoreElements", out var ie)) cfg = cfg with { IgnoreElements = ie.EnumerateArray().Select(i => i.GetString()!).ToList() };
            if (root.TryGetProperty("health", out var health))
            {
                if (health.TryGetProperty("minScore", out var ms)) cfg = cfg with { MinScore = ms.GetInt32() };
                if (health.TryGetProperty("weights", out var w))
                {
                    int Get(string n, int d) => w.TryGetProperty(n, out var x) && x.TryGetInt32(out var v) ? v : d;
                    cfg = cfg with { WeightStructure = Get("structure", 40), WeightComplexity = Get("complexity", 30), WeightReadability = Get("readability", 30) };
                }
            }

            if (root.TryGetProperty("failOn", out var fo))
            {
                cfg = cfg with
                {
                    FailOn = fo.GetString() switch { "never" => null, "warn" => LintSeverity.Warn, "info" => LintSeverity.Info, _ => LintSeverity.Error }
                };
            }

            if (root.TryGetProperty("reportOrphanDocuments", out var rod)) cfg = cfg with { ReportOrphanDocuments = rod.GetBoolean() };
            return cfg;
        }

        private static string FirstSentence(string message)
        {
            var i = message.IndexOf(". ", StringComparison.Ordinal);
            return i > 0 ? message.Substring(0, i + 1) : message;
        }

        /// <summary>
        /// The canonical default <c>.mermaidlint.json</c> for a preset: 2-space indent, stable key order, LF,
        /// trailing newline. <paramref name="includeComments"/> adds <c>//</c> explanations (the loader skips them).
        /// </summary>
        public static string GenerateDefault(LintPreset preset, bool includeComments = false)
        {
            var cfg = LintEffectiveConfig.ForPreset(preset);
            var sb = new StringBuilder();
            void C(string text) { if (includeComments) sb.Append("  // ").Append(text).Append('\n'); }
            sb.Append("{\n");
            C("MermaidDiagram architecture linter configuration. Docs: docs/USER_GUIDE.md#lint");
            sb.Append("  \"$schema\": \"./").Append(SchemaFileName).Append("\",\n");
            sb.Append("  \"version\": 1,\n");
            C("Preset: recommended | strict | none");
            sb.Append("  \"extends\": \"").Append(LintEffectiveConfig.PresetName(preset)).Append("\",\n");
            sb.Append("  \"diagramTypes\": [").Append(string.Join(", ", cfg.DiagramTypes.Select(Q))).Append("],\n");
            C("Per-rule overrides, e.g. \"ARCH001\": \"error\" or \"ARCH004\": { \"severity\": \"warn\", \"options\": { \"maxNodesPerSubgraph\": 15 } }");
            sb.Append("  \"rules\": {},\n");
            sb.Append("  \"thresholds\": {\n");
            var keys = LintEffectiveConfig.ThresholdKeys;
            for (var i = 0; i < keys.Count; i++)
            {
                sb.Append("    ").Append(Q(keys[i])).Append(": ").Append(cfg.Thresholds[keys[i]]).Append(i + 1 < keys.Count ? ",\n" : "\n");
            }

            sb.Append("  },\n");
            C("idCasing: auto | camel | pascal | snake | kebab; requireEdgeLabels: decisions | all | off");
            sb.Append("  \"naming\": {\n    \"idCasing\": \"auto\",\n    \"requireEdgeLabels\": \"decisions\"\n  },\n");
            C("Workspace-relative globs of files to skip");
            sb.Append("  \"ignore\": [],\n");
            sb.Append("  \"ignoreElements\": [],\n");
            sb.Append("  \"health\": {\n    \"weights\": {\n      \"structure\": 40,\n      \"complexity\": 30,\n      \"readability\": 30\n    },\n    \"minScore\": 0\n  },\n");
            C("Lowest severity that fails the CLI: error | warn | info | never");
            sb.Append("  \"failOn\": \"error\"\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        /// <summary>The JSON Schema (draft 2020-12) for editors, byte-identical to <c>Assets/mermaidlint.schema.json</c>.</summary>
        public static string GenerateSchema()
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, EngineJson.WriterOptions()))
            {
                void WriteEnum(IEnumerable<string> values)
                {
                    w.WriteString("type", "string");
                    w.WriteStartArray("enum");
                    foreach (var v in values) w.WriteStringValue(v);
                    w.WriteEndArray();
                }

                void EnumProperty(string name, IEnumerable<string> values, string description)
                {
                    w.WriteStartObject(name);
                    w.WriteString("description", description);
                    WriteEnum(values);
                    w.WriteEndObject();
                }

                void Threshold(string name)
                {
                    w.WriteStartObject(name);
                    w.WriteString("type", "integer");
                    w.WriteNumber("minimum", LintConfigSchema.MinThreshold);
                    w.WriteNumber("maximum", LintConfigSchema.MaxThreshold);
                    w.WriteNumber("default", LintEffectiveConfig.DefaultThresholds[name]);
                    w.WriteEndObject();
                }

                void StringArray(string name, string description)
                {
                    w.WriteStartObject(name);
                    w.WriteString("description", description);
                    w.WriteString("type", "array");
                    w.WriteStartObject("items");
                    w.WriteString("type", "string");
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                void IntProperty(string name, int min, int max, int def)
                {
                    w.WriteStartObject(name);
                    w.WriteString("type", "integer");
                    w.WriteNumber("minimum", min);
                    w.WriteNumber("maximum", max);
                    w.WriteNumber("default", def);
                    w.WriteEndObject();
                }

                w.WriteStartObject();
                w.WriteString("$schema", "https://json-schema.org/draft/2020-12/schema");
                w.WriteString("$id", "mermaidlint.schema.json");
                w.WriteString("title", "MermaidDiagram .mermaidlint.json");
                w.WriteString("description", "Configuration of the MermaidDiagram architecture linter and workspace link checks (version 1).");
                w.WriteString("type", "object");

                w.WriteStartObject("$defs");
                w.WriteStartObject("severity");
                WriteEnum(LintConfigSchema.SeverityNames);
                w.WriteEndObject();
                w.WriteStartObject("ruleSetting");
                w.WriteStartArray("oneOf");
                w.WriteStartObject();
                w.WriteString("$ref", "#/$defs/severity");
                w.WriteEndObject();
                w.WriteStartObject();
                w.WriteString("type", "object");
                w.WriteStartObject("properties");
                w.WriteStartObject("severity");
                w.WriteString("$ref", "#/$defs/severity");
                w.WriteEndObject();
                w.WriteStartObject("options");
                w.WriteString("type", "object");
                w.WriteStartObject("properties");
                foreach (var key in LintEffectiveConfig.ThresholdKeys) Threshold(key);
                w.WriteStartObject("includeState"); w.WriteString("type", "boolean"); w.WriteEndObject();
                w.WriteStartObject("allTypes"); w.WriteString("type", "boolean"); w.WriteEndObject();
                w.WriteStartObject("legendPattern"); w.WriteString("type", "string"); w.WriteEndObject();
                w.WriteStartObject("idSource"); w.WriteString("type", "string"); w.WriteEndObject();
                EnumProperty("requireEdgeLabels", LintEffectiveConfig.EdgeLabelModes, "STYLE003 mode.");
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteBoolean("additionalProperties", false);
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();

                w.WriteStartObject("properties");
                w.WriteStartObject("$schema");
                w.WriteString("type", "string");
                w.WriteEndObject();
                w.WriteStartObject("version");
                w.WriteString("type", "integer");
                w.WriteNumber("const", 1);
                w.WriteEndObject();
                EnumProperty("extends", LintConfigSchema.PresetNames, "Preset the file starts from.");

                w.WriteStartObject("diagramTypes");
                w.WriteString("type", "array");
                w.WriteStartObject("items");
                WriteEnum(LintEffectiveConfig.SupportedDiagramTypes);
                w.WriteEndObject();
                w.WriteBoolean("uniqueItems", true);
                w.WriteEndObject();

                w.WriteStartObject("rules");
                w.WriteString("type", "object");
                w.WriteStartObject("properties");
                foreach (var id in LintRuleCatalog.AllConfigurableIds)
                {
                    var desc = LintRuleCatalog.Find(id)?.Description ?? LintRuleCatalog.FindLinkRule(id)?.Description;
                    w.WriteStartObject(id);
                    w.WriteString("description", $"{LintRuleCatalog.NameOf(id)}: {desc}");
                    w.WriteString("$ref", "#/$defs/ruleSetting");
                    w.WriteEndObject();
                }

                w.WriteEndObject();
                w.WriteBoolean("additionalProperties", false);
                w.WriteEndObject();

                w.WriteStartObject("thresholds");
                w.WriteString("type", "object");
                w.WriteStartObject("properties");
                foreach (var key in LintEffectiveConfig.ThresholdKeys) Threshold(key);
                w.WriteEndObject();
                w.WriteEndObject();

                w.WriteStartObject("naming");
                w.WriteString("type", "object");
                w.WriteStartObject("properties");
                EnumProperty("idCasing", LintEffectiveConfig.IdCasingValues, "STYLE002 id style.");
                EnumProperty("requireEdgeLabels", LintEffectiveConfig.EdgeLabelModes, "STYLE003 mode.");
                EnumProperty("direction", LintEffectiveConfig.DirectionValues, "Direction the add-direction fix appends.");
                w.WriteEndObject();
                w.WriteEndObject();

                StringArray("ignore", "Workspace-relative globs of files to skip (**, *, ?, [abc], !negation).");
                StringArray("ignoreElements", "Element ids every rule skips.");

                w.WriteStartObject("health");
                w.WriteString("type", "object");
                w.WriteStartObject("properties");
                w.WriteStartObject("weights");
                w.WriteString("type", "object");
                w.WriteStartObject("properties");
                IntProperty("structure", 0, 1000, 40);
                IntProperty("complexity", 0, 1000, 30);
                IntProperty("readability", 0, 1000, 30);
                w.WriteEndObject();
                w.WriteEndObject();
                IntProperty("minScore", 0, 100, 0);
                w.WriteEndObject();
                w.WriteEndObject();

                EnumProperty("failOn", LintConfigSchema.FailOnNames, "Lowest severity that fails the CLI.");
                w.WriteStartObject("reportOrphanDocuments");
                w.WriteString("type", "boolean");
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            }

            return EngineJson.NormalizeNewlines(Encoding.UTF8.GetString(stream.ToArray())) + "\n";
        }

        private static string Q(string s) => "\"" + s + "\"";
    }
}
