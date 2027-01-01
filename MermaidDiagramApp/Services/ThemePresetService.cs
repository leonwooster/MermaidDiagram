using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Outcome of <see cref="ThemePresetService.SaveCustom"/>.</summary>
    /// <param name="Preset">The stored preset (with its final id); null when validation failed.</param>
    /// <param name="Error">Why the preset was rejected; null on success.</param>
    /// <param name="Persisted">False when the preset is kept for this session but <c>themes.json</c> could not be written.</param>
    public sealed record ThemePresetSaveResult(ThemePreset? Preset, string? Error, bool Persisted)
    {
        public bool Success => Preset != null && Error == null;
    }

    /// <summary>
    /// Diagram theme presets for Theme Studio: six built-ins defined in code plus up to
    /// <see cref="MaxCustomPresets"/> custom presets in <c>Data\themes.json</c>, and the active
    /// preset id (<c>Appearance.ThemePreset</c> in the settings store). Never throws on a missing,
    /// unreadable or corrupt file: an unparseable file is kept as <c>themes.json.corrupt</c>
    /// (<see cref="LastLoadWasCorrupt"/>) and only the built-ins are offered.
    /// </summary>
    public sealed class ThemePresetService
    {
        public const string FileName = "themes.json";
        public const string ActivePresetKey = "Appearance.ThemePreset";
        public const string BuiltInIdPrefix = "builtin-";
        public const string CustomIdPrefix = "custom-";
        /// <summary>Read-only presets contributed by plugins: <c>plugin:&lt;pluginId&gt;:&lt;themeId&gt;</c> (v1.9).</summary>
        public const string PluginIdPrefix = "plugin:";
        public const int MaxPluginPresets = 200;
        public const string DefaultPresetId = "builtin-default";
        public const int MaxCustomPresets = 50;
        public const int MaxNameLength = 60;
        public const int MaxFontFamilyLength = 200;

        private const int FileFormatVersion = 1;

        private static readonly Regex CustomIdPattern = new(@"^custom-[a-z0-9-]{6,32}$", RegexOptions.Compiled);

        private readonly object _gate = new();
        private readonly IKeyValueStore? _store;
        private readonly Func<string> _newId;
        private List<ThemePreset>? _custom;
        private readonly List<ThemePreset> _plugin = new();

        /// <summary>Uses <c>themes.json</c> in the app's local data folder and the shared settings store.</summary>
        public ThemePresetService()
            : this(Path.Combine(AppEnvironment.LocalDataPath, FileName), TryGetDefaultStore())
        {
        }

        /// <summary>
        /// Uses an explicit file, or <c>themes.json</c> inside an explicit directory, and an explicit
        /// settings store (null keeps the active preset for this session only).
        /// <paramref name="idGenerator"/> makes custom preset ids predictable in tests.
        /// </summary>
        public ThemePresetService(string filePathOrDirectory, IKeyValueStore? store, Func<string>? idGenerator = null)
        {
            if (string.IsNullOrWhiteSpace(filePathOrDirectory))
            {
                throw new ArgumentException("A themes file or folder path is required.", nameof(filePathOrDirectory));
            }

            FilePath = Path.GetExtension(filePathOrDirectory).Equals(".json", StringComparison.OrdinalIgnoreCase)
                ? filePathOrDirectory
                : Path.Combine(filePathOrDirectory, FileName);
            _store = store;
            _newId = idGenerator ?? (() => CustomIdPrefix + Guid.NewGuid().ToString("N").Substring(0, 12));
        }

        public string FilePath { get; }

        /// <summary>True when the last load found unparseable JSON (and moved it to <c>.corrupt</c>).</summary>
        public bool LastLoadWasCorrupt { get; private set; }

        /// <summary>False when the last write of <c>themes.json</c> failed.</summary>
        public bool LastSaveSucceeded { get; private set; } = true;

        /// <summary>Raised after custom presets were saved, deleted or reloaded.</summary>
        public event EventHandler? PresetsChanged;

        #region Built-ins

        /// <summary>The built-in presets, in menu order (<see cref="DefaultPresetId"/> first).</summary>
        public static IReadOnlyList<ThemePreset> BuiltIns { get; } = CreateBuiltIns();

        public static ThemePreset DefaultPreset => BuiltIns[0];

        /// <summary>Theme Studio live preview sources (Flowchart first).</summary>
        public static IReadOnlyList<KeyValuePair<string, string>> SampleDiagrams { get; } = new[]
        {
            new KeyValuePair<string, string>("Flowchart",
                "flowchart LR\n    A[Start] --> B{Ready?}\n    B -- Yes --> C(Ship it)\n    B -- No --> D[[Fix]]\n    D --> B\n    subgraph Team\n        C\n    end"),
            new KeyValuePair<string, string>("Sequence",
                "sequenceDiagram\n    participant U as User\n    participant A as App\n    U->>A: Open file\n    A-->>U: Rendered preview\n    Note over U,A: Live reload"),
            new KeyValuePair<string, string>("State",
                "stateDiagram-v2\n    [*] --> Draft\n    Draft --> Review : submit\n    Review --> Published : approve\n    Review --> Draft : changes\n    Published --> [*]"),
            new KeyValuePair<string, string>("Class",
                "classDiagram\n    class Document {\n        +string Title\n        +Save()\n    }\n    class Diagram\n    Document \"1\" --> \"*\" Diagram : contains")
        };

        private static IReadOnlyList<ThemePreset> CreateBuiltIns()
        {
            static ThemePalette P(string primary, string secondary, string tertiary, string line, string background) =>
                new(ThemeColor.Parse(primary), ThemeColor.Parse(secondary), ThemeColor.Parse(tertiary), ThemeColor.Parse(line), ThemeColor.Parse(background));

            var warmPaper = P("#F6E7C8", "#EFD9B4", "#F3EEDC", "#7A5230", "#FBF6EA");
            var midnightNeon = P("#12263A", "#3A1236", "#0F2E2E", "#00E5FF", "#0B0D12");

            return new[]
            {
                new ThemePreset
                {
                    Id = DefaultPresetId, Name = "Default (Light / Dark)", IsBuiltIn = true, Mode = ThemePresetMode.Paired,
                    Light = P("#ECECFF", "#FFFFDE", "#F4FCE8", "#333333", "#FFFFFF"),
                    Dark = P("#1F2020", "#3A3A3A", "#2E3A2E", "#CCCCCC", "#202020")
                },
                new ThemePreset
                {
                    Id = "builtin-slate-editorial", Name = "Slate Editorial", IsBuiltIn = true, Mode = ThemePresetMode.Paired,
                    FontFamily = "Georgia, 'Times New Roman', serif",
                    Light = P("#DCE7F7", "#F3EBDD", "#E6F1EA", "#44546A", "#FFFFFF"),
                    Dark = P("#2B3A52", "#4A3F2E", "#2F4537", "#A8B8D0", "#1E1E1E")
                },
                new ThemePreset
                {
                    Id = "builtin-forest-sketch", Name = "Forest Sketch", IsBuiltIn = true, Mode = ThemePresetMode.Paired,
                    Look = DiagramLook.HandDrawn, FontFamily = "'Segoe Print', 'Comic Sans MS', cursive",
                    Light = P("#DDEFD9", "#F1E6CF", "#E9F2E1", "#3E5C3A", "#FBFCF7"),
                    Dark = P("#2E4A2C", "#4A3E28", "#263B2A", "#A9C79F", "#1A2119")
                },
                new ThemePreset
                {
                    Id = "builtin-midnight-neon", Name = "Midnight Neon", IsBuiltIn = true, Mode = ThemePresetMode.Dark,
                    FontFamily = "'Cascadia Code', Consolas, monospace",
                    Light = midnightNeon, Dark = midnightNeon
                },
                new ThemePreset
                {
                    Id = "builtin-warm-paper", Name = "Warm Paper", IsBuiltIn = true, Mode = ThemePresetMode.Light,
                    FontFamily = "'Segoe UI', sans-serif",
                    Light = warmPaper, Dark = warmPaper
                },
                new ThemePreset
                {
                    Id = "builtin-high-contrast", Name = "High Contrast", IsBuiltIn = true, Mode = ThemePresetMode.Paired,
                    FontFamily = "'Segoe UI', sans-serif",
                    Light = P("#FFFFFF", "#FFFFFF", "#F2F2F2", "#000000", "#FFFFFF"),
                    Dark = P("#000000", "#000000", "#0D0D0D", "#FFFFFF", "#000000")
                }
            };
        }

        #endregion

        #region Queries

        /// <summary>Built-ins first (menu order), then custom presets in saved order, then read-only plugin presets.</summary>
        public IReadOnlyList<ThemePreset> GetAll()
        {
            lock (_gate)
            {
                return BuiltIns.Concat(EnsureLoaded()).Concat(_plugin).ToList();
            }
        }

        /// <summary>Read-only presets contributed by enabled plugins (never written to <c>themes.json</c>).</summary>
        public IReadOnlyList<ThemePreset> GetPluginPresets()
        {
            lock (_gate)
            {
                return _plugin.ToList();
            }
        }

        /// <summary>True for <c>plugin:&lt;pluginId&gt;:&lt;themeId&gt;</c> ids.</summary>
        public static bool IsPluginPresetId(string? id) =>
            id != null && id.StartsWith(PluginIdPrefix, StringComparison.Ordinal);

        /// <summary>
        /// Adds (or replaces) the read-only presets of one plugin. Only presets whose id is
        /// <c>plugin:&lt;pluginId&gt;:…</c> are accepted; they are kept in memory only. Returns the number added.
        /// </summary>
        public int AddPluginPresets(string pluginId, IEnumerable<ThemePreset> presets)
        {
            if (string.IsNullOrWhiteSpace(pluginId) || presets == null) return 0;
            var prefix = PluginIdPrefix + pluginId + ":";
            int added;
            lock (_gate)
            {
                _plugin.RemoveAll(p => p.Id.StartsWith(prefix, StringComparison.Ordinal));
                added = 0;
                foreach (var preset in presets)
                {
                    if (preset == null || preset.Id == null || !preset.Id.StartsWith(prefix, StringComparison.Ordinal) || preset.Id.Length == prefix.Length) continue;
                    if (_plugin.Count >= MaxPluginPresets || _plugin.Any(p => p.Id == preset.Id)) continue;
                    _plugin.Add(Normalize(preset with
                    {
                        IsBuiltIn = false,
                        Name = string.IsNullOrWhiteSpace(preset.Name) ? preset.Id : preset.Name.Trim()
                    }));
                    added++;
                }
            }
            PresetsChanged?.Invoke(this, EventArgs.Empty);
            return added;
        }

        /// <summary>Removes every preset of a plugin (disabled / uninstalled / reloaded). Returns the number removed.</summary>
        public int RemovePluginPresets(string pluginId)
        {
            if (string.IsNullOrWhiteSpace(pluginId)) return 0;
            var prefix = PluginIdPrefix + pluginId + ":";
            int removed;
            lock (_gate)
            {
                removed = _plugin.RemoveAll(p => p.Id.StartsWith(prefix, StringComparison.Ordinal));
            }
            if (removed > 0) PresetsChanged?.Invoke(this, EventArgs.Empty);
            return removed;
        }

        public IReadOnlyList<ThemePreset> GetCustom()
        {
            lock (_gate)
            {
                return EnsureLoaded().ToList();
            }
        }

        /// <summary>True when no more custom presets can be added.</summary>
        public bool IsAtLimit => GetCustom().Count >= MaxCustomPresets;

        /// <summary>Exact id (case-insensitive).</summary>
        public ThemePreset? Find(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            return GetAll().FirstOrDefault(p => string.Equals(p.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Resolves a CLI / settings value: a preset id, a built-in's short slug
        /// (<c>forest-sketch</c> = <c>builtin-forest-sketch</c>) or a display name, all case-insensitive.
        /// </summary>
        public bool TryResolve(string? idSlugOrName, out ThemePreset preset)
        {
            preset = DefaultPreset;
            if (string.IsNullOrWhiteSpace(idSlugOrName)) return false;

            var value = idSlugOrName.Trim();
            var all = GetAll();
            var match = all.FirstOrDefault(p => string.Equals(p.Id, value, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(p => p.IsBuiltIn && string.Equals(p.Id, BuiltInIdPrefix + value, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(p => string.Equals(p.Name, value, StringComparison.OrdinalIgnoreCase));
            if (match == null) return false;

            preset = match;
            return true;
        }

        /// <summary>Names accepted by <c>--theme</c>: built-in slugs, then custom ids.</summary>
        public IReadOnlyList<string> GetCliThemeNames() =>
            GetAll().Select(p => p.IsBuiltIn ? p.Id.Substring(BuiltInIdPrefix.Length) : p.Id).ToList();

        /// <summary>Console message for an unknown <c>--theme</c> value.</summary>
        public string DescribeUnknownTheme(string? value) =>
            $"Unknown theme '{value}'. Available: {string.Join(", ", GetCliThemeNames())}";

        #endregion

        #region Active preset

        /// <summary>The saved active preset id; unknown, deleted or missing ids give <see cref="DefaultPresetId"/>.</summary>
        public string LoadActiveId()
        {
            string? value = null;
            if (_store != null)
            {
                try
                {
                    if (_store.TryGetValue(ActivePresetKey, out var raw)) value = raw as string;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to read {ActivePresetKey}: {ex.Message}");
                }
            }
            return Find(value)?.Id ?? DefaultPresetId;
        }

        /// <summary>The preset for <see cref="LoadActiveId"/>.</summary>
        public ThemePreset GetActivePreset() => Find(LoadActiveId()) ?? DefaultPreset;

        /// <summary>Saves the active preset id; unknown ids are stored as <see cref="DefaultPresetId"/>.</summary>
        public void SaveActiveId(string? id)
        {
            if (_store == null) return;
            var resolved = Find(id)?.Id ?? DefaultPresetId;
            try
            {
                _store.Set(ActivePresetKey, resolved);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save {ActivePresetKey}: {ex.Message}");
            }
        }

        #endregion

        #region Editing

        /// <summary>
        /// Creates and saves the custom preset "Copy of {Name}" (with a " (2)", " (3)", … suffix
        /// when taken). Null for unknown ids or when <see cref="MaxCustomPresets"/> is reached.
        /// </summary>
        public ThemePreset? Duplicate(string id)
        {
            var source = Find(id);
            if (source == null) return null;

            lock (_gate)
            {
                var custom = EnsureLoaded();
                if (custom.Count >= MaxCustomPresets) return null;

                var copy = source with
                {
                    Id = UniqueId(custom),
                    Name = UniqueName("Copy of " + source.Name, custom),
                    IsBuiltIn = false,
                    BasedOn = source.IsBuiltIn ? source.Id : source.BasedOn ?? source.Id
                };
                custom.Add(copy);
                Persist(custom);
                return copy;
            }
        }

        /// <summary>
        /// Adds a custom preset or replaces the custom preset with the same id. Built-in ids, empty
        /// or unknown-prefix ids get a fresh custom id (so saving an edited built-in forks it). The
        /// name must be 1–<see cref="MaxNameLength"/> characters and unique (case-insensitive); the
        /// font stack is sanitised. The preset is kept for this session even if the write fails.
        /// </summary>
        public ThemePresetSaveResult SaveCustom(ThemePreset preset)
        {
            if (preset == null) throw new ArgumentNullException(nameof(preset));

            lock (_gate)
            {
                var custom = EnsureLoaded();
                var existingIndex = CustomIdPattern.IsMatch(preset.Id ?? string.Empty)
                    ? custom.FindIndex(p => string.Equals(p.Id, preset.Id, StringComparison.Ordinal))
                    : -1;
                var id = existingIndex >= 0 ? preset.Id! : null;

                var nameError = ValidateName(preset.Name, custom, id);
                if (nameError != null) return new ThemePresetSaveResult(null, nameError, false);
                if (existingIndex < 0 && custom.Count >= MaxCustomPresets)
                {
                    return new ThemePresetSaveResult(null, "Preset limit reached", false);
                }

                var stored = Normalize(preset with
                {
                    Id = id ?? UniqueId(custom),
                    Name = preset.Name.Trim(),
                    IsBuiltIn = false,
                    BasedOn = preset.IsBuiltIn ? preset.Id : preset.BasedOn
                });

                if (existingIndex >= 0) custom[existingIndex] = stored;
                else custom.Add(stored);

                var persisted = Persist(custom);
                return new ThemePresetSaveResult(stored, null, persisted);
            }
        }

        /// <summary>Removes a custom preset. False for built-ins and unknown ids.</summary>
        public bool Delete(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.StartsWith(BuiltInIdPrefix, StringComparison.OrdinalIgnoreCase)) return false;

            lock (_gate)
            {
                var custom = EnsureLoaded();
                var index = custom.FindIndex(p => string.Equals(p.Id, id, StringComparison.Ordinal));
                if (index < 0) return false;

                custom.RemoveAt(index);
                Persist(custom);
                return true;
            }
        }

        /// <summary>Re-reads <c>themes.json</c>.</summary>
        public void Reload()
        {
            lock (_gate)
            {
                _custom = null;
                EnsureLoaded();
            }
            PresetsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Null when <paramref name="name"/> is usable for a custom preset, otherwise the inline
        /// validation message. <paramref name="excludingId"/> is the preset being renamed.
        /// </summary>
        public string? ValidateName(string? name, string? excludingId = null)
        {
            lock (_gate)
            {
                return ValidateName(name, EnsureLoaded(), excludingId);
            }
        }

        private static string? ValidateName(string? name, IReadOnlyList<ThemePreset> custom, string? excludingId)
        {
            var trimmed = name?.Trim() ?? string.Empty;
            if (trimmed.Length == 0) return "Enter a name";
            if (trimmed.Length > MaxNameLength) return $"Use at most {MaxNameLength} characters";
            var taken = BuiltIns.Concat(custom).Any(p =>
                !string.Equals(p.Id, excludingId, StringComparison.Ordinal)
                && string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            return taken ? "A preset with this name already exists" : null;
        }

        /// <summary>
        /// Keeps letters, digits, spaces, quotes, commas and hyphens of a CSS font stack, collapses
        /// whitespace and caps it at <see cref="MaxFontFamilyLength"/> characters. Null when nothing is left.
        /// </summary>
        public static string? SanitizeFontFamily(string? fontFamily)
        {
            if (string.IsNullOrWhiteSpace(fontFamily)) return null;

            var builder = new StringBuilder(fontFamily.Length);
            foreach (var c in fontFamily)
            {
                if (char.IsLetterOrDigit(c) || c is ' ' or '\'' or '"' or ',' or '-') builder.Append(c);
                else if (char.IsWhiteSpace(c)) builder.Append(' ');
            }
            var text = Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
            if (text.Length > MaxFontFamilyLength) text = text.Substring(0, MaxFontFamilyLength).TrimEnd();
            return text.Trim(',', ' ').Length == 0 ? null : text;
        }

        private static ThemePreset Normalize(ThemePreset preset)
        {
            var fallback = DefaultPreset;
            return preset with
            {
                FontFamily = SanitizeFontFamily(preset.FontFamily),
                Light = preset.Light ?? preset.Dark ?? fallback.Light,
                Dark = preset.Dark ?? preset.Light ?? fallback.Dark
            };
        }

        private string UniqueId(IReadOnlyList<ThemePreset> custom)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var id = (_newId() ?? string.Empty).Trim().ToLowerInvariant();
                if (!id.StartsWith(CustomIdPrefix, StringComparison.Ordinal)) id = CustomIdPrefix + id;
                id = CustomIdPrefix + Regex.Replace(id.Substring(CustomIdPrefix.Length), "[^a-z0-9-]", string.Empty);
                if (id.Length - CustomIdPrefix.Length > 32) id = id.Substring(0, CustomIdPrefix.Length + 32);
                if (CustomIdPattern.IsMatch(id) && custom.All(p => !string.Equals(p.Id, id, StringComparison.Ordinal)))
                {
                    return id;
                }
            }

            // The injected generator keeps colliding: fall back to a random id
            string fallback;
            do
            {
                fallback = CustomIdPrefix + Guid.NewGuid().ToString("N").Substring(0, 12);
            }
            while (custom.Any(p => p.Id == fallback));
            return fallback;
        }

        private static string UniqueName(string baseName, IReadOnlyList<ThemePreset> custom)
        {
            var trimmedBase = baseName.Length > MaxNameLength ? baseName.Substring(0, MaxNameLength).TrimEnd() : baseName;
            var all = BuiltIns.Concat(custom).Select(p => p.Name).ToList();
            bool Taken(string name) => all.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

            if (!Taken(trimmedBase)) return trimmedBase;
            for (var n = 2; ; n++)
            {
                var suffix = $" ({n})";
                var stem = trimmedBase.Length + suffix.Length > MaxNameLength
                    ? trimmedBase.Substring(0, MaxNameLength - suffix.Length).TrimEnd()
                    : trimmedBase;
                if (!Taken(stem + suffix)) return stem + suffix;
            }
        }

        #endregion

        #region JSON

        /// <summary>Serializes custom presets (<c>{"version":1,"presets":[...]}</c>, indented).</summary>
        public static string Serialize(IEnumerable<ThemePreset> customPresets)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", FileFormatVersion);
                writer.WriteStartArray("presets");
                foreach (var preset in customPresets ?? Array.Empty<ThemePreset>())
                {
                    if (preset == null || preset.IsBuiltIn) continue;
                    writer.WriteStartObject();
                    writer.WriteString("id", preset.Id);
                    writer.WriteString("name", preset.Name);
                    if (!string.IsNullOrEmpty(preset.BasedOn)) writer.WriteString("basedOn", preset.BasedOn);
                    writer.WriteString("mode", preset.Mode switch
                    {
                        ThemePresetMode.Light => "light",
                        ThemePresetMode.Dark => "dark",
                        _ => "paired"
                    });
                    writer.WriteString("look", preset.Look == DiagramLook.HandDrawn ? "handDrawn" : "classic");
                    if (!string.IsNullOrEmpty(preset.FontFamily)) writer.WriteString("fontFamily", preset.FontFamily);
                    WritePalette(writer, "light", preset.Light);
                    WritePalette(writer, "dark", preset.Dark);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void WritePalette(Utf8JsonWriter writer, string name, ThemePalette? palette)
        {
            if (palette == null) return;
            writer.WriteStartObject(name);
            var colors = palette.ToArray();
            for (var i = 0; i < ThemePalette.SlotNames.Length; i++)
            {
                writer.WriteString(ThemePalette.SlotNames[i], colors[i].Hex);
            }
            writer.WriteEndObject();
        }

        /// <summary>
        /// Parses <c>themes.json</c> leniently (§4.3): bad presets are dropped, bad fields fall back
        /// to defaults, at most <see cref="MaxCustomPresets"/> presets are read. False only for text
        /// that isn't a JSON object.
        /// </summary>
        public static bool TryParse(string? json, out List<ThemePreset> presets)
        {
            presets = new List<ThemePreset>();
            if (string.IsNullOrWhiteSpace(json)) return false;

            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!ThemePresetJson.TryGetProperty(root, "presets", out var list) || list.ValueKind != JsonValueKind.Array) return true;

                var ids = new HashSet<string>(StringComparer.Ordinal);
                var names = new HashSet<string>(BuiltIns.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var item in list.EnumerateArray())
                {
                    if (presets.Count >= MaxCustomPresets)
                    {
                        System.Diagnostics.Debug.WriteLine($"themes.json: more than {MaxCustomPresets} presets; the rest are ignored.");
                        break;
                    }
                    var preset = ParsePreset(item);
                    if (preset == null || !ids.Add(preset.Id) || !names.Add(preset.Name)) continue;
                    presets.Add(preset);
                }
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static ThemePreset? ParsePreset(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object) return null;

            var id = ThemePresetJson.ReadString(item, "id")?.Trim();
            if (id == null || id.StartsWith(BuiltInIdPrefix, StringComparison.OrdinalIgnoreCase) || !CustomIdPattern.IsMatch(id)) return null;

            var name = ThemePresetJson.ReadString(item, "name")?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength) return null;

            if (!ThemePresetJson.TryRead(item, out var preset, out _)) return null;
            return preset with { Id = id, Name = name, BasedOn = ThemePresetJson.ReadString(item, "basedOn") };
        }

        #endregion

        #region Disk

        private List<ThemePreset> EnsureLoaded() => _custom ??= LoadFromDisk();

        private List<ThemePreset> LoadFromDisk()
        {
            LastLoadWasCorrupt = false;
            string json;
            try
            {
                if (!File.Exists(FilePath)) return new List<ThemePreset>();
                json = File.ReadAllText(FilePath, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine($"Themes file unreadable: {ex.Message}");
                return new List<ThemePreset>();
            }

            if (TryParse(json, out var presets)) return presets;

            LastLoadWasCorrupt = true;
            BackUpCorruptFile();
            return new List<ThemePreset>();
        }

        private bool Persist(IReadOnlyList<ThemePreset> custom)
        {
            var tempPath = FilePath + ".tmp";
            try
            {
                var directory = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                File.WriteAllText(tempPath, Serialize(custom), new UTF8Encoding(false));
                File.Move(tempPath, FilePath, overwrite: true);
                LastSaveSucceeded = true;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save themes: {ex.Message}");
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
                LastSaveSucceeded = false;
                return false;
            }
            finally
            {
                PresetsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void BackUpCorruptFile()
        {
            try
            {
                File.Move(FilePath, FilePath + ".corrupt", overwrite: true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not back up corrupt themes file: {ex.Message}");
            }
        }

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Theme settings unavailable: {ex.Message}");
                return null;
            }
        }

        #endregion
    }

    /// <summary>
    /// JSON readers for one theme preset object (the <c>themes.json</c> preset shape: <c>mode</c>, <c>look</c>,
    /// <c>fontFamily</c>, <c>light{primary,secondary,tertiary,line,background}</c>, <c>dark{…}</c>), shared by
    /// <see cref="ThemePresetService"/> and plugin theme contributions (v1.9). Lenient like v1.8: bad fields fall back to
    /// defaults. Property names are case-insensitive. Never throws.
    /// </summary>
    internal static class ThemePresetJson
    {
        public const int MaxPluginThemeBytes = 64 * 1024;

        /// <summary>
        /// Reads mode, look, font stack and palettes of a preset object. Id and name are copied as found (callers
        /// validate them). False (with <paramref name="error"/>) only when <paramref name="item"/> isn't an object.
        /// </summary>
        public static bool TryRead(JsonElement item, out ThemePreset preset, out string error)
        {
            preset = ThemePresetService.DefaultPreset;
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = "A theme must be a JSON object.";
                return false;
            }

            var mode = ReadString(item, "mode")?.Trim().ToLowerInvariant() switch
            {
                "light" => ThemePresetMode.Light,
                "dark" => ThemePresetMode.Dark,
                _ => ThemePresetMode.Paired
            };
            var look = string.Equals(ReadString(item, "look")?.Trim(), "handDrawn", StringComparison.OrdinalIgnoreCase)
                ? DiagramLook.HandDrawn
                : DiagramLook.Classic;

            var light = ReadPalette(item, "light", ThemePresetService.DefaultPreset.Light);
            var dark = ReadPalette(item, "dark", ThemePresetService.DefaultPreset.Dark);
            switch (mode)
            {
                case ThemePresetMode.Paired:
                    // A paired preset missing one palette copies the other
                    if (light == null && dark != null) light = dark;
                    if (dark == null && light != null) dark = light;
                    break;
                case ThemePresetMode.Light:
                    light ??= dark;
                    dark = light;
                    break;
                case ThemePresetMode.Dark:
                    dark ??= light;
                    light = dark;
                    break;
            }

            preset = new ThemePreset
            {
                Id = ReadString(item, "id")?.Trim() ?? string.Empty,
                Name = ReadString(item, "name")?.Trim() ?? string.Empty,
                IsBuiltIn = false,
                Mode = mode,
                Look = look,
                FontFamily = ThemePresetService.SanitizeFontFamily(ReadString(item, "fontFamily")),
                Light = light ?? ThemePresetService.DefaultPreset.Light,
                Dark = dark ?? ThemePresetService.DefaultPreset.Dark
            };
            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Reads a plugin theme file (one preset object, ≤ 64 KB) as a read-only preset with id
        /// <c>plugin:&lt;pluginId&gt;:&lt;themeId&gt;</c> and the contribution label as its name. Needs a
        /// <c>light</c> or <c>dark</c> palette.
        /// </summary>
        public static bool TryReadPluginTheme(string? json, string presetId, string name, out ThemePreset preset, out string error)
        {
            preset = ThemePresetService.DefaultPreset;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "The theme file is empty.";
                return false;
            }
            if (json.Length > MaxPluginThemeBytes || Encoding.UTF8.GetByteCount(json) > MaxPluginThemeBytes)
            {
                error = "The theme file is larger than 64 KB.";
                return false;
            }
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                    MaxDepth = 16
                });
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && !TryGetProperty(root, "light", out _) && !TryGetProperty(root, "dark", out _))
                {
                    error = "The theme needs a 'light' or 'dark' palette.";
                    return false;
                }
                if (!TryRead(root, out var read, out error)) return false;
                var trimmedName = (name ?? string.Empty).Trim();
                if (trimmedName.Length == 0) trimmedName = presetId;
                if (trimmedName.Length > ThemePresetService.MaxNameLength) trimmedName = trimmedName.Substring(0, ThemePresetService.MaxNameLength).TrimEnd();
                preset = read with { Id = presetId, Name = trimmedName, IsBuiltIn = false, BasedOn = null };
                return true;
            }
            catch (JsonException)
            {
                error = "The theme file isn't valid JSON.";
                return false;
            }
        }

        /// <summary>A palette object; invalid slots fall back to <paramref name="fallback"/>. Null when absent.</summary>
        public static ThemePalette? ReadPalette(JsonElement item, string name, ThemePalette fallback)
        {
            if (!TryGetProperty(item, name, out var element) || element.ValueKind != JsonValueKind.Object) return null;

            var fallbackColors = fallback.ToArray();
            var colors = new ThemeColor[ThemePalette.SlotNames.Length];
            for (var i = 0; i < colors.Length; i++)
            {
                colors[i] = ThemeColor.TryParse(ReadString(element, ThemePalette.SlotNames[i]), out var parsed)
                    ? parsed
                    : fallbackColors[i];
            }
            return new ThemePalette(colors[0], colors[1], colors[2], colors[3], colors[4]);
        }

        public static string? ReadString(JsonElement element, string name) =>
            TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        public static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = property.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }
    }
}
