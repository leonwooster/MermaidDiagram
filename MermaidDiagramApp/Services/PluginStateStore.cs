using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>What discovery decides from the persisted record (spec §3.4 state resolution, §3.5 consent).</summary>
public sealed record PluginConsentDecision(PluginState State, IReadOnlyList<string> AddedPermissions, bool HashChanged, string? Reason);

/// <summary>
/// <c>plugins-state.json</c> (spec §7): per plugin id <c>enabled</c>, <c>source</c>, <c>grantedPermissions</c>,
/// <c>grantedHash</c>, <c>installedUtc</c>, <c>updatedUtc</c>, <c>faults</c> (last 3, code only). Same pattern as
/// <see cref="PublishMetadataService"/>: <c>schemaVersion</c>, malformed → <c>.bad-&lt;timestamp&gt;</c> + defaults,
/// newer schema → read-only (nothing is ever overwritten), atomic temp-file write. Loading never writes.
/// Never stores secrets. Never throws.
/// </summary>
public sealed class PluginStateStore
{
    public const string DefaultFileName = "plugins-state.json";
    public const int SchemaVersion = 1;
    public const int MaxFileBytes = 1024 * 1024;
    public const int MaxRecords = 500;
    public const int MaxFaults = 3;
    public static readonly TimeSpan PruneMissingAfter = TimeSpan.FromDays(30);

    public const string BadSuffixPrefix = ".bad-";
    public const string MalformedWarning = "The plugin state file was damaged and has been set aside; plugins start with default settings.";
    public const string NewerVersionWarning = "The plugin state file was created by a newer version of MermaidDiagram; it is read-only here.";
    public const string ReadOnlyError = "Plugin settings were created by a newer version of MermaidDiagram and can't be changed here.";
    public const string SaveFailedError = "Plugin settings couldn't be saved. Check that the app's data folder is writable.";

    private static readonly Regex FaultCodeRegex = new("^[a-z0-9][a-z0-9-]{0,31}$", RegexOptions.CultureInvariant);
    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true };

    private readonly string _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, PluginStateRecord> _records = new(StringComparer.Ordinal);
    private bool _loaded;
    private bool _isReadOnly;
    private string? _lastLoadWarning;

    public PluginStateStore(string filePath, Func<DateTimeOffset>? clock = null)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A file path is required.", nameof(filePath));
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public static PluginStateStore CreateDefault() => new(Path.Combine(AppEnvironment.LocalDataPath, DefaultFileName));

    public string FilePath => _filePath;

    /// <summary>Raised after a successful save.</summary>
    public event EventHandler? Changed;

    public bool IsReadOnly
    {
        get
        {
            EnsureLoaded();
            return _isReadOnly;
        }
    }

    public string? LastLoadWarning
    {
        get
        {
            EnsureLoaded();
            return _lastLoadWarning;
        }
    }

    public IReadOnlyDictionary<string, PluginStateRecord> Records
    {
        get
        {
            EnsureLoaded();
            return new Dictionary<string, PluginStateRecord>(_records, StringComparer.Ordinal);
        }
    }

    public PluginStateSnapshot Snapshot()
    {
        EnsureLoaded();
        return new PluginStateSnapshot(new Dictionary<string, PluginStateRecord>(_records, StringComparer.Ordinal), _isReadOnly);
    }

    public PluginStateRecord? Get(string id)
    {
        EnsureLoaded();
        return _records.TryGetValue(id, out var record) ? record : null;
    }

    #region Consent rules

    /// <summary>
    /// State from the record alone (after Invalid/Conflict/Incompatible/BlockedByStorePolicy were ruled out):
    /// bundled without a record → Enabled (manifest permissions pre-granted); user without a record → NeedsReview;
    /// requested ⊄ granted → NeedsReview (bundled plugins ship with the app and are never put back in review);
    /// otherwise the record's enabled flag. A changed hash with requested ⊆ granted keeps the state (HashChanged = true
    /// so the caller can update the stored hash silently).
    /// </summary>
    public static PluginConsentDecision Evaluate(PluginStateRecord? record, PluginSource source, IReadOnlyList<string> requested, string? currentHash)
    {
        if (record == null)
        {
            return source == PluginSource.Bundled
                ? new PluginConsentDecision(PluginState.Enabled, Array.Empty<string>(), false, null)
                : new PluginConsentDecision(PluginState.NeedsReview, PluginPermissionCatalog.Order(requested), false, "Review this plugin's permissions to enable it.");
        }

        var hashChanged = currentHash != null && record.GrantedHash != null && !string.Equals(record.GrantedHash, currentHash, StringComparison.Ordinal);
        if (source == PluginSource.Bundled)
        {
            return new PluginConsentDecision(record.Enabled ? PluginState.Enabled : PluginState.Disabled, Array.Empty<string>(), hashChanged, null);
        }

        var added = PluginPermissionCatalog.Added(record.GrantedPermissions, requested);
        if (added.Count > 0)
        {
            var reason = record.GrantedPermissions.Count == 0 && !record.Enabled
                ? "Review this plugin's permissions to enable it."
                : "New: " + string.Join(", ", added);
            return new PluginConsentDecision(PluginState.NeedsReview, added, hashChanged, reason);
        }
        return new PluginConsentDecision(record.Enabled ? PluginState.Enabled : PluginState.Disabled, Array.Empty<string>(), hashChanged, null);
    }

    #endregion

    #region Mutations

    /// <summary>"Approve &amp; Enable": granted = requested, grantedHash = current hash, enabled.</summary>
    public bool Approve(string id, PluginSource source, IEnumerable<string> requestedPermissions, string? contentHash, out string? error)
    {
        var now = _clock();
        var existing = Get(id);
        var record = new PluginStateRecord(
            true, source, PluginPermissionCatalog.Order(requestedPermissions.Where(PluginPermissionCatalog.IsKnown).Distinct(StringComparer.Ordinal)),
            NormalizeHash(contentHash), existing?.InstalledUtc ?? (source == PluginSource.User ? now : null), now,
            existing?.Faults ?? Array.Empty<PluginFaultRecord>());
        return Put(id, record, out error);
    }

    /// <summary>
    /// Turns a plugin on or off. Enabling never grants permissions (use <see cref="Approve"/>); a new record created here
    /// has no grants, so a user plugin with permissions stays NeedsReview.
    /// </summary>
    public bool SetEnabled(string id, PluginSource source, bool enabled, out string? error)
    {
        var now = _clock();
        var existing = Get(id);
        var record = existing != null
            ? existing with { Enabled = enabled, UpdatedUtc = now, MissingSinceUtc = null }
            : new PluginStateRecord(enabled, source, Array.Empty<string>(), null, source == PluginSource.User ? now : null, now, Array.Empty<PluginFaultRecord>());
        return Put(id, record, out error);
    }

    /// <summary>Records an install/upgrade (spec §4.3 step 6): granted = requested only when enabled.</summary>
    public bool RecordInstall(string id, IEnumerable<string> requestedPermissions, string? contentHash, bool enable, out string? error)
    {
        var now = _clock();
        var existing = Get(id);
        var granted = enable
            ? PluginPermissionCatalog.Order(requestedPermissions.Where(PluginPermissionCatalog.IsKnown).Distinct(StringComparer.Ordinal))
            : Array.Empty<string>();
        var record = new PluginStateRecord(enable, PluginSource.User, granted, enable ? NormalizeHash(contentHash) : null,
            existing?.InstalledUtc ?? now, now, Array.Empty<PluginFaultRecord>());
        return Put(id, record, out error);
    }

    /// <summary>Silently updates the granted hash (requested ⊆ granted, files changed).</summary>
    public bool UpdateHash(string id, string? contentHash, out string? error)
    {
        var existing = Get(id);
        if (existing == null)
        {
            error = null;
            return false;
        }
        var hash = NormalizeHash(contentHash);
        if (string.Equals(existing.GrantedHash, hash, StringComparison.Ordinal))
        {
            error = null;
            return true;
        }
        return Put(id, existing with { GrantedHash = hash, UpdatedUtc = _clock() }, out error);
    }

    /// <summary>Appends a fault (UTC + code only), keeping the last 3. Unknown/invalid codes are stored as "error".</summary>
    public bool RecordFault(string id, string code, out string? error)
    {
        var existing = Get(id);
        if (existing == null)
        {
            error = null;
            return false;
        }
        var safe = code != null && FaultCodeRegex.IsMatch(code) ? code : "error";
        var faults = existing.Faults.Append(new PluginFaultRecord(_clock(), safe)).ToList();
        if (faults.Count > MaxFaults) faults = faults.Skip(faults.Count - MaxFaults).ToList();
        return Put(id, existing with { Faults = faults }, out error);
    }

    public bool ClearFaults(string id, out string? error)
    {
        var existing = Get(id);
        if (existing == null || existing.Faults.Count == 0)
        {
            error = null;
            return existing != null;
        }
        return Put(id, existing with { Faults = Array.Empty<PluginFaultRecord>() }, out error);
    }

    /// <summary>Removes a record (uninstall). Returns false when read-only or the save failed.</summary>
    public bool Remove(string id, out string? error)
    {
        EnsureLoaded();
        if (_isReadOnly)
        {
            error = ReadOnlyError;
            return false;
        }
        if (!_records.Remove(id, out var previous))
        {
            error = null;
            return true;
        }
        if (TrySave())
        {
            error = null;
            return true;
        }
        _records[id] = previous;
        error = SaveFailedError;
        return false;
    }

    /// <summary>
    /// Housekeeping after discovery: records of ids not in <paramref name="presentIds"/> get <c>missingSinceUtc</c>;
    /// present ones lose it; records missing for more than 30 days are pruned. Saves only when something changed.
    /// Returns the number of pruned records.
    /// </summary>
    public int Reconcile(IEnumerable<string> presentIds)
    {
        EnsureLoaded();
        if (_isReadOnly) return 0;
        var present = new HashSet<string>(presentIds, StringComparer.Ordinal);
        var now = _clock();
        var changed = false;
        var pruned = 0;
        foreach (var id in _records.Keys.ToList())
        {
            var record = _records[id];
            if (present.Contains(id))
            {
                if (record.MissingSinceUtc != null)
                {
                    _records[id] = record with { MissingSinceUtc = null };
                    changed = true;
                }
                continue;
            }
            if (record.MissingSinceUtc == null)
            {
                _records[id] = record with { MissingSinceUtc = now };
                changed = true;
            }
            else if (now - record.MissingSinceUtc.Value > PruneMissingAfter)
            {
                _records.Remove(id);
                pruned++;
                changed = true;
            }
        }
        if (changed) TrySave();
        return pruned;
    }

    private bool Put(string id, PluginStateRecord record, out string? error)
    {
        EnsureLoaded();
        if (_isReadOnly)
        {
            error = ReadOnlyError;
            return false;
        }
        if (!PluginIdRules.IsValidIdFormat(id))
        {
            error = "Invalid plugin id.";
            return false;
        }
        if (!_records.ContainsKey(id) && _records.Count >= MaxRecords)
        {
            error = "Too many plugins.";
            return false;
        }
        _records.TryGetValue(id, out var previous);
        _records[id] = record;
        if (TrySave())
        {
            error = null;
            return true;
        }
        if (previous != null) _records[id] = previous;
        else _records.Remove(id);
        error = SaveFailedError;
        return false;
    }

    private static string? NormalizeHash(string? hash)
    {
        var lower = hash?.Trim().ToLowerInvariant();
        return PluginContentHasher.IsValidHash(lower) ? lower : null;
    }

    #endregion

    #region Load

    public void Load()
    {
        _loaded = true;
        _records.Clear();
        _isReadOnly = false;
        _lastLoadWarning = null;
        try
        {
            if (!File.Exists(_filePath)) return;
            if (new FileInfo(_filePath).Length > MaxFileBytes)
            {
                SetAside();
                return;
            }

            var bytes = File.ReadAllBytes(_filePath);
            var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            using var document = JsonDocument.Parse(bytes.AsMemory(start), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var versionElement)
                || versionElement.ValueKind != JsonValueKind.Number || !versionElement.TryGetInt32(out var version) || version < 1)
            {
                SetAside();
                return;
            }
            if (version > SchemaVersion)
            {
                _isReadOnly = true;
                _lastLoadWarning = NewerVersionWarning;
            }

            if (root.TryGetProperty("plugins", out var plugins) && plugins.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in plugins.EnumerateObject())
                {
                    if (_records.Count >= MaxRecords) break;
                    if (!PluginIdRules.IsValidIdFormat(property.Name) || _records.ContainsKey(property.Name)) continue;
                    var record = ReadRecord(property.Value);
                    if (record != null) _records[property.Name] = record;
                }
            }
        }
        catch (JsonException)
        {
            _records.Clear();
            SetAside();
        }
        catch (Exception ex)
        {
            // I/O failure: keep the file untouched, start with defaults, don't overwrite it this session.
            _records.Clear();
            _isReadOnly = true;
            _lastLoadWarning = "The plugin state file couldn't be read.";
            System.Diagnostics.Debug.WriteLine($"Plugin state couldn't be loaded ({ex.GetType().Name}).");
        }
    }

    private void EnsureLoaded()
    {
        if (!_loaded) Load();
    }

    private void SetAside()
    {
        _lastLoadWarning = MalformedWarning;
        try
        {
            var stamp = _clock().ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            File.Move(_filePath, _filePath + BadSuffixPrefix + stamp, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Damaged plugin state file couldn't be renamed ({ex.GetType().Name}).");
        }
    }

    private PluginStateRecord? ReadRecord(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        var enabled = item.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
        var source = string.Equals(Str(item, "source"), "bundled", StringComparison.Ordinal) ? PluginSource.Bundled : PluginSource.User;

        var granted = new List<string>();
        if (item.TryGetProperty("grantedPermissions", out var perms) && perms.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in perms.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.String) continue;
                var name = p.GetString();
                if (PluginPermissionCatalog.IsKnown(name) && !granted.Contains(name!, StringComparer.Ordinal)) granted.Add(name!);
            }
        }

        var faults = new List<PluginFaultRecord>();
        if (item.TryGetProperty("faults", out var faultArray) && faultArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in faultArray.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object) continue;
                var utc = Date(f, "utc");
                var code = Str(f, "code");
                if (utc == null || code == null || !FaultCodeRegex.IsMatch(code)) continue;
                faults.Add(new PluginFaultRecord(utc.Value, code));
            }
            if (faults.Count > MaxFaults) faults = faults.Skip(faults.Count - MaxFaults).ToList();
        }

        return new PluginStateRecord(enabled, source, PluginPermissionCatalog.Order(granted), NormalizeHash(Str(item, "grantedHash")),
            Date(item, "installedUtc"), Date(item, "updatedUtc") ?? _clock(), faults)
        {
            MissingSinceUtc = Date(item, "missingSinceUtc"),
        };
    }

    private static string? Str(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Date(JsonElement item, string name)
    {
        var text = Str(item, name);
        return text != null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value
            : null;
    }

    #endregion

    #region Save

    private bool TrySave()
    {
        if (_isReadOnly) return false;
        var tmp = _filePath + ".tmp";
        try
        {
            var bytes = Serialize();
            var directory = Path.GetDirectoryName(Path.GetFullPath(_filePath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, _filePath, overwrite: true);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Plugin state couldn't be saved ({ex.GetType().Name}).");
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch (Exception)
            {
                // best effort
            }
            return false;
        }
    }

    private byte[] Serialize()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteStartObject("plugins");
            foreach (var pair in _records.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var r = pair.Value;
                writer.WriteStartObject(pair.Key);
                writer.WriteBoolean("enabled", r.Enabled);
                writer.WriteString("source", r.Source == PluginSource.Bundled ? "bundled" : "user");
                writer.WriteStartArray("grantedPermissions");
                foreach (var p in r.GrantedPermissions) writer.WriteStringValue(p);
                writer.WriteEndArray();
                if (r.GrantedHash != null) writer.WriteString("grantedHash", r.GrantedHash);
                else writer.WriteNull("grantedHash");
                if (r.InstalledUtc != null) writer.WriteString("installedUtc", FormatDate(r.InstalledUtc.Value));
                else writer.WriteNull("installedUtc");
                writer.WriteString("updatedUtc", FormatDate(r.UpdatedUtc));
                writer.WriteStartArray("faults");
                foreach (var f in r.Faults)
                {
                    writer.WriteStartObject();
                    writer.WriteString("utc", FormatDate(f.Utc));
                    writer.WriteString("code", f.Code);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                if (r.MissingSinceUtc != null) writer.WriteString("missingSinceUtc", FormatDate(r.MissingSinceUtc.Value));
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private static string FormatDate(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    #endregion
}
