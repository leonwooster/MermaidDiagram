using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Publish target profiles and per-file sync state in <c>Data\publish-targets.json</c> (spec §3.4.5).
    /// Lenient load (missing → empty; malformed → renamed <c>.bad-&lt;yyyyMMddHHmmss&gt;</c>, empty, warning;
    /// a newer <c>schemaVersion</c> → read-only mode, nothing is overwritten); atomic UTF-8 (no BOM)
    /// indented writes; caps of 50 profiles and 5,000 file states (oldest attempt pruned). The file
    /// never contains tokens. Not thread-safe: use from the UI thread. Never throws.
    /// </summary>
    public sealed class PublishMetadataService
    {
        /// <summary>File name inside the app data folder.</summary>
        public const string DefaultFileName = "publish-targets.json";

        public const int SchemaVersion = 1;
        public const int MaxProfiles = 50;
        public const int MaxFileStates = 5000;
        public const int MaxFileBytes = 16 * 1024 * 1024;
        public const int MaxErrorLength = 500;
        public const int MaxUrlLength = 2048;

        public const string BadSuffixPrefix = ".bad-";
        public const string MalformedWarning = "The publish targets file was damaged and has been set aside; targets start empty.";
        public const string NewerVersionWarning = "The publish targets file was created by a newer version of MermaidDiagram; it is read-only here.";
        public const string ReadOnlyError = "Publish targets were created by a newer version of MermaidDiagram and can't be changed here.";
        public const string SaveFailedError = "The publish targets couldn't be saved. Check that the app's data folder is writable.";

        private static readonly JsonWriterOptions WriterOptions = new() { Indented = true };

        private readonly string _filePath;
        private readonly Func<DateTimeOffset> _clock;
        private readonly List<PublishTargetProfile> _profiles = new();
        private readonly List<PublishFileState> _states = new();
        private bool _loaded;
        private bool _isReadOnly;
        private string? _lastLoadWarning;

        /// <summary>Uses <paramref name="filePath"/> (nothing is read until first use). <paramref name="clock"/> defaults to UTC now.</summary>
        public PublishMetadataService(string filePath, Func<DateTimeOffset>? clock = null)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A file path is required.", nameof(filePath));
            _filePath = filePath;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>The service over <c>{LocalDataPath}\publish-targets.json</c>.</summary>
        public static PublishMetadataService CreateDefault() =>
            new(Path.Combine(AppEnvironment.LocalDataPath, DefaultFileName));

        public string FilePath => _filePath;

        /// <summary>True when the file has a newer schema: reads work, every write is refused.</summary>
        public bool IsReadOnly
        {
            get
            {
                EnsureLoaded();
                return _isReadOnly;
            }
        }

        /// <summary>Set when the last load found a damaged or newer file (shown in the Publish panel).</summary>
        public string? LastLoadWarning
        {
            get
            {
                EnsureLoaded();
                return _lastLoadWarning;
            }
        }

        /// <summary>The profiles, in insertion order.</summary>
        public IReadOnlyList<PublishTargetProfile> Profiles
        {
            get
            {
                EnsureLoaded();
                return _profiles.ToList();
            }
        }

        /// <summary>All file states (copy).</summary>
        public IReadOnlyList<PublishFileState> FileStates
        {
            get
            {
                EnsureLoaded();
                return _states.ToList();
            }
        }

        #region File keys

        /// <summary>
        /// The sync key of a file: <see cref="Path.GetFullPath(string)"/> with <c>\</c> → <c>/</c>,
        /// lower-cased on Windows. Null for untitled files (null/blank path) or invalid paths.
        /// </summary>
        public static string? GetFileKey(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var full = Path.GetFullPath(path.Trim());
                var key = full.Replace('\\', '/');
                return OperatingSystem.IsWindows() ? key.ToLowerInvariant() : key;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static StringComparison KeyComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private static bool SameKey(string a, string b) => string.Equals(a, b, KeyComparison);

        #endregion

        #region Load

        /// <summary>(Re)reads the file. Missing → empty; malformed → set aside + warning; newer schema → read-only.</summary>
        public void Load()
        {
            _loaded = true;
            _profiles.Clear();
            _states.Clear();
            _isReadOnly = false;
            _lastLoadWarning = null;
            try
            {
                if (!File.Exists(_filePath)) return;
                var info = new FileInfo(_filePath);
                if (info.Length > MaxFileBytes)
                {
                    SetAside();
                    return;
                }

                var bytes = File.ReadAllBytes(_filePath);
                var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                using var document = JsonDocument.Parse(bytes.AsMemory(start), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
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

                if (root.TryGetProperty("profiles", out var profiles) && profiles.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in profiles.EnumerateArray())
                    {
                        var profile = ReadProfile(item);
                        if (profile == null || _profiles.Any(p => p.Id == profile.Id)) continue;
                        if (_profiles.Count >= MaxProfiles) break;
                        _profiles.Add(profile);
                    }
                }
                if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in files.EnumerateArray())
                    {
                        var state = ReadState(item);
                        if (state == null || FindIndex(state.ProfileId, state.FileKey, state.DiagramIndex) >= 0) continue;
                        _states.Add(state);
                    }
                    EnforceStateCap();
                }
            }
            catch (JsonException)
            {
                _profiles.Clear();
                _states.Clear();
                SetAside();
            }
            catch (Exception ex)
            {
                // I/O failure: keep the file untouched, start empty, and don't overwrite it this session.
                _profiles.Clear();
                _states.Clear();
                _isReadOnly = true;
                _lastLoadWarning = "The publish targets file couldn't be read.";
                System.Diagnostics.Debug.WriteLine($"Publish targets couldn't be loaded ({ex.GetType().Name}).");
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
                System.Diagnostics.Debug.WriteLine($"Damaged publish targets file couldn't be renamed ({ex.GetType().Name}).");
            }
        }

        private static PublishTargetProfile? ReadProfile(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object) return null;
            var id = Str(item, "id");
            var name = Str(item, "name");
            var providerText = Str(item, "provider");
            if (!PublishTargetValidator.IsValidProfileId(id) || string.IsNullOrWhiteSpace(name) || name.Length > PublishTargetValidator.MaxNameLength) return null;
            if (providerText == null || !char.IsLetter(providerText[0]) || !Enum.TryParse<PublishProviderKind>(providerText, true, out var provider) || !Enum.IsDefined(provider)) return null;

            var format = PublishAttachmentFormat.Svg;
            var formatText = Str(item, "attachmentFormat");
            if (formatText != null && formatText.Length > 0 && char.IsLetter(formatText[0]) && Enum.TryParse<PublishAttachmentFormat>(formatText, true, out var parsed) && Enum.IsDefined(parsed)) format = parsed;

            var jiraTarget = JiraPublishTarget.Comment;
            var jiraTargetText = Str(item, "jiraTarget");
            if (jiraTargetText != null && jiraTargetText.Length > 0 && char.IsLetter(jiraTargetText[0]) && Enum.TryParse<JiraPublishTarget>(jiraTargetText, true, out var parsedTarget) && Enum.IsDefined(parsedTarget)) jiraTarget = parsedTarget;

            int? pr = null;
            if (item.TryGetProperty("pullRequestNumber", out var prElement) && prElement.ValueKind == JsonValueKind.Number && prElement.TryGetInt32(out var prValue) && prValue > 0) pr = prValue;

            return new PublishTargetProfile(id!, name.Trim(), provider)
            {
                BaseUrl = Limit(Str(item, "baseUrl"), MaxUrlLength),
                PageId = Limit(Str(item, "pageId"), MaxUrlLength),
                Email = Limit(Str(item, "email"), 320),
                Repository = Limit(Str(item, "repository"), 200),
                PullRequestNumber = pr,
                ImageUrlTemplate = Limit(Str(item, "imageUrlTemplate"), MaxUrlLength),
                AttachmentFormat = format,
                IncludeSource = Bool(item, "includeSource") ?? true,
                IncludeMetadata = Bool(item, "includeMetadata") ?? true,
                IssueKey = Limit(Str(item, "issueKey"), 32),
                JiraTarget = jiraTarget,
                RoundTripMetadata = Bool(item, "roundTripMetadata") ?? false,
            };
        }

        private static PublishFileState? ReadState(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object) return null;
            var profileId = Str(item, "profileId");
            var fileKey = Str(item, "fileKey");
            var markerId = Str(item, "markerId");
            if (!PublishTargetValidator.IsValidProfileId(profileId) || string.IsNullOrWhiteSpace(fileKey) || fileKey.Length > 4096) return null;
            if (!PublishTargetValidator.IsValidMarkerId(markerId)) return null;
            if (!item.TryGetProperty("diagramIndex", out var indexElement) || indexElement.ValueKind != JsonValueKind.Number
                || !indexElement.TryGetInt32(out var index) || index < 0) return null;

            int? version = null;
            if (item.TryGetProperty("remoteVersion", out var versionElement) && versionElement.ValueKind == JsonValueKind.Number && versionElement.TryGetInt32(out var v)) version = v;

            var hash = Str(item, "lastPublishedHash");
            if (hash != null && (hash.Length != 64 || !hash.All(Uri.IsHexDigit))) hash = null;

            return new PublishFileState(profileId!, fileKey, index, markerId!,
                SafeUrl(Str(item, "remoteUrl")), Limit(Str(item, "remoteObjectId"), 200), version,
                hash?.ToLowerInvariant(), Date(item, "lastPublishedUtc"), Limit(Str(item, "lastError"), MaxErrorLength), Date(item, "lastAttemptUtc"));
        }

        private static string? Str(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static bool? Bool(JsonElement item, string name)
        {
            if (!item.TryGetProperty(name, out var value)) return null;
            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
        }

        private static DateTimeOffset? Date(JsonElement item, string name)
        {
            var text = Str(item, name);
            return text != null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
                ? value
                : null;
        }

        private static string? Limit(string? text, int max)
        {
            if (string.IsNullOrEmpty(text)) return null;
            return text.Length <= max ? text : text.Substring(0, max);
        }

        // Only https links are kept (the UI opens them).
        private static string? SafeUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || url.Length > MaxUrlLength) return null;
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? url : null;
        }

        #endregion

        #region Profiles

        /// <summary>The profile with <paramref name="id"/>, or null.</summary>
        public PublishTargetProfile? GetProfile(string? id)
        {
            EnsureLoaded();
            return id == null ? null : _profiles.FirstOrDefault(p => p.Id == id);
        }

        /// <summary>
        /// Adds or replaces a profile after validation (normalized values are stored). Refused in
        /// read-only mode, above 50 profiles, or when invalid; <paramref name="error"/> is user-facing.
        /// </summary>
        public bool SaveProfile(PublishTargetProfile profile, out string? error)
        {
            EnsureLoaded();
            if (_isReadOnly)
            {
                error = ReadOnlyError;
                return false;
            }
            var validation = PublishTargetValidator.ValidateProfile(profile, _profiles);
            if (!validation.IsValid)
            {
                error = validation.Error;
                return false;
            }
            var normalized = validation.Normalized!;
            var index = _profiles.FindIndex(p => p.Id == normalized.Id);
            if (index < 0 && _profiles.Count >= MaxProfiles)
            {
                error = $"You can keep up to {MaxProfiles} publish targets.";
                return false;
            }

            var previous = index >= 0 ? _profiles[index] : null;
            if (index >= 0) _profiles[index] = normalized;
            else _profiles.Add(normalized);
            if (!TrySave())
            {
                if (previous != null) _profiles[index] = previous;
                else _profiles.Remove(normalized);
                error = SaveFailedError;
                return false;
            }
            error = null;
            return true;
        }

        /// <summary>
        /// Deletes a profile and all its file states. The caller must also remove the profile's token
        /// from <c>IPublishSecretStore</c>. True when something was deleted and saved.
        /// </summary>
        public bool DeleteProfile(string profileId)
        {
            EnsureLoaded();
            if (_isReadOnly) return false;
            var profile = _profiles.FirstOrDefault(p => p.Id == profileId);
            if (profile == null) return false;
            var removedStates = _states.Where(s => s.ProfileId == profileId).ToList();
            _profiles.Remove(profile);
            _states.RemoveAll(s => s.ProfileId == profileId);
            if (TrySave()) return true;
            _profiles.Add(profile);
            _states.AddRange(removedStates);
            return false;
        }

        #endregion

        #region File states

        private int FindIndex(string profileId, string fileKey, int diagramIndex) =>
            _states.FindIndex(s => s.ProfileId == profileId && s.DiagramIndex == diagramIndex && SameKey(s.FileKey, fileKey));

        /// <summary>The state for a profile + file + diagram, or null.</summary>
        public PublishFileState? GetState(string profileId, string fileKey, int diagramIndex)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(profileId) || string.IsNullOrEmpty(fileKey)) return null;
            var index = FindIndex(profileId, fileKey, diagramIndex);
            return index >= 0 ? _states[index] : null;
        }

        /// <summary>
        /// The marker id of a profile + file + diagram. Reuses this profile's id, else the id another
        /// profile uses for the same diagram (one marker across providers), else a new random id. The
        /// new state is persisted (in read-only mode the id is returned but not stored).
        /// </summary>
        public string GetOrCreateMarkerId(string profileId, string fileKey, int diagramIndex)
        {
            EnsureLoaded();
            var existing = GetState(profileId, fileKey, diagramIndex);
            if (existing != null) return existing.MarkerId;

            var shared = _states.FirstOrDefault(s => s.DiagramIndex == diagramIndex && SameKey(s.FileKey, fileKey));
            var marker = shared?.MarkerId ?? PublishTargetValidator.NewMarkerId();
            if (_isReadOnly || !PublishTargetValidator.IsValidProfileId(profileId) || diagramIndex < 0) return marker;

            _states.Add(new PublishFileState(profileId, fileKey, diagramIndex, marker, null, null, null, null, null, null, null));
            EnforceStateCap();
            TrySave();
            return marker;
        }

        /// <summary>Records a successful publish (hash, remote ids, time; clears the last error).</summary>
        public bool RecordSuccess(string profileId, string fileKey, int diagramIndex, string markerId, string contentHash, PublishResult result, DateTimeOffset nowUtc)
        {
            EnsureLoaded();
            if (_isReadOnly || result == null || !PublishTargetValidator.IsValidMarkerId(markerId)) return false;
            var existing = GetState(profileId, fileKey, diagramIndex);
            var state = new PublishFileState(profileId, fileKey, diagramIndex, markerId,
                SafeUrl(result.RemoteUrl) ?? existing?.RemoteUrl, Limit(result.RemoteObjectId, 200) ?? existing?.RemoteObjectId,
                result.RemoteVersion ?? existing?.RemoteVersion, contentHash, nowUtc, null, nowUtc);
            return Upsert(state);
        }

        /// <summary>Records a failed attempt (keeps the last published hash). <paramref name="redactedMessage"/> must already be redacted.</summary>
        public bool RecordFailure(string profileId, string fileKey, int diagramIndex, string markerId, string redactedMessage, DateTimeOffset nowUtc)
        {
            EnsureLoaded();
            if (_isReadOnly || !PublishTargetValidator.IsValidMarkerId(markerId)) return false;
            var existing = GetState(profileId, fileKey, diagramIndex);
            var message = Limit(AiSecretRedactor.RedactPatterns(string.IsNullOrWhiteSpace(redactedMessage) ? "Publish failed." : redactedMessage), MaxErrorLength);
            var state = existing != null
                ? existing with { MarkerId = markerId, LastError = message, LastAttemptUtc = nowUtc }
                : new PublishFileState(profileId, fileKey, diagramIndex, markerId, null, null, null, null, null, message, nowUtc);
            return Upsert(state);
        }

        private bool Upsert(PublishFileState state)
        {
            if (!PublishTargetValidator.IsValidProfileId(state.ProfileId) || string.IsNullOrEmpty(state.FileKey) || state.DiagramIndex < 0) return false;
            var index = FindIndex(state.ProfileId, state.FileKey, state.DiagramIndex);
            var previous = index >= 0 ? _states[index] : null;
            if (index >= 0) _states[index] = state;
            else _states.Add(state);
            EnforceStateCap();
            if (TrySave()) return true;
            if (previous != null)
            {
                var again = FindIndex(state.ProfileId, state.FileKey, state.DiagramIndex);
                if (again >= 0) _states[again] = previous;
            }
            else
            {
                _states.Remove(state);
            }
            return false;
        }

        /// <summary>
        /// Never published (no state or no hash and no error), Failed (the last attempt errored),
        /// Up to date (hash matches) or Out of sync.
        /// </summary>
        public PublishSyncState GetSyncState(string profileId, string fileKey, int diagramIndex, string currentHash)
        {
            var state = GetState(profileId, fileKey, diagramIndex);
            if (state == null) return PublishSyncState.NeverPublished;
            if (state.LastError != null) return PublishSyncState.Failed;
            if (state.LastPublishedHash == null) return PublishSyncState.NeverPublished;
            return string.Equals(state.LastPublishedHash, currentHash, StringComparison.OrdinalIgnoreCase)
                ? PublishSyncState.UpToDate
                : PublishSyncState.OutOfSync;
        }

        /// <summary>Moves every state of <paramref name="oldKey"/> to <paramref name="newKey"/> (Save As / rename). Returns the number moved.</summary>
        public int RenameFile(string oldKey, string newKey)
        {
            EnsureLoaded();
            if (_isReadOnly || string.IsNullOrEmpty(oldKey) || string.IsNullOrEmpty(newKey) || SameKey(oldKey, newKey)) return 0;
            var moved = 0;
            for (var i = _states.Count - 1; i >= 0; i--)
            {
                var s = _states[i];
                if (!SameKey(s.FileKey, oldKey)) continue;
                // A state already present for the new key wins over the moved one.
                if (FindIndex(s.ProfileId, newKey, s.DiagramIndex) >= 0)
                {
                    _states.RemoveAt(i);
                }
                else
                {
                    _states[i] = s with { FileKey = newKey };
                }
                moved++;
            }
            if (moved > 0) TrySave();
            return moved;
        }

        /// <summary>Removes states whose file no longer exists (<paramref name="exists"/> gets the file key). Returns the number removed.</summary>
        public int PruneMissingFiles(Func<string, bool> exists)
        {
            EnsureLoaded();
            if (_isReadOnly || exists == null) return 0;
            var removed = _states.RemoveAll(s =>
            {
                try
                {
                    return !exists(s.FileKey);
                }
                catch (Exception)
                {
                    return false;
                }
            });
            if (removed > 0) TrySave();
            return removed;
        }

        private void EnforceStateCap()
        {
            if (_states.Count <= MaxFileStates) return;
            var excess = _states.Count - MaxFileStates;
            var oldest = _states
                .Select((s, i) => (State: s, Index: i))
                .OrderBy(x => x.State.LastAttemptUtc ?? DateTimeOffset.MinValue)
                .ThenBy(x => x.Index)
                .Take(excess)
                .Select(x => x.State)
                .ToHashSet();
            _states.RemoveAll(oldest.Contains);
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
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Publish targets couldn't be saved ({ex.GetType().Name}).");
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
                writer.WriteStartArray("profiles");
                foreach (var p in _profiles)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", p.Id);
                    writer.WriteString("name", p.Name);
                    writer.WriteString("provider", p.Provider.ToString());
                    WriteOptional(writer, "baseUrl", p.BaseUrl);
                    WriteOptional(writer, "pageId", p.PageId);
                    WriteOptional(writer, "email", p.Email);
                    WriteOptional(writer, "repository", p.Repository);
                    if (p.PullRequestNumber is int pr) writer.WriteNumber("pullRequestNumber", pr);
                    WriteOptional(writer, "imageUrlTemplate", p.ImageUrlTemplate);
                    writer.WriteString("attachmentFormat", p.AttachmentFormat.ToString());
                    writer.WriteBoolean("includeSource", p.IncludeSource);
                    writer.WriteBoolean("includeMetadata", p.IncludeMetadata);
                    // v2.1: written only when used, so existing files stay byte-identical
                    WriteOptional(writer, "issueKey", p.IssueKey);
                    if (p.Provider == PublishProviderKind.JiraCloud) writer.WriteString("jiraTarget", p.JiraTarget.ToString());
                    if (p.RoundTripMetadata) writer.WriteBoolean("roundTripMetadata", true);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteStartArray("files");
                foreach (var s in _states)
                {
                    writer.WriteStartObject();
                    writer.WriteString("profileId", s.ProfileId);
                    writer.WriteString("fileKey", s.FileKey.Replace('\\', '/'));
                    writer.WriteNumber("diagramIndex", s.DiagramIndex);
                    writer.WriteString("markerId", s.MarkerId);
                    WriteNullable(writer, "remoteUrl", s.RemoteUrl);
                    WriteNullable(writer, "remoteObjectId", s.RemoteObjectId);
                    if (s.RemoteVersion is int v) writer.WriteNumber("remoteVersion", v);
                    else writer.WriteNull("remoteVersion");
                    WriteNullable(writer, "lastPublishedHash", s.LastPublishedHash);
                    WriteNullable(writer, "lastPublishedUtc", FormatDate(s.LastPublishedUtc));
                    WriteNullable(writer, "lastError", s.LastError);
                    WriteNullable(writer, "lastAttemptUtc", FormatDate(s.LastAttemptUtc));
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return buffer.ToArray();
        }

        private static void WriteOptional(Utf8JsonWriter writer, string name, string? value)
        {
            if (value != null) writer.WriteString(name, value);
        }

        private static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
        {
            if (value != null) writer.WriteString(name, value);
            else writer.WriteNull(name);
        }

        private static string? FormatDate(DateTimeOffset? value) =>
            value?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        #endregion
    }
}
