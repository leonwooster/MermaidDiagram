using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One review comment pinned to a snapshot diagram. <see cref="X"/>/<see cref="Y"/> are normalized
    /// SVG viewBox coordinates in [0,1]. Id is 8–32 characters of <c>[A-Za-z0-9-]</c>, author ≤ 80, text ≤ 4,000.
    /// </summary>
    public sealed record SnapshotComment(string Id, int Number, double X, double Y,
        string Author, string Text, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc,
        bool Resolved, DateTimeOffset? ResolvedUtc);

    /// <summary>
    /// Everything a commentable snapshot carries. <see cref="ThemeMode"/> is <c>light</c>, <c>dark</c> or
    /// <c>system</c>; <see cref="SnapshotId"/> is 16 hex characters (see <see cref="CommentableHtmlSnapshotService.NewSnapshotId"/>).
    /// </summary>
    public sealed record SnapshotContent(string Title, string Svg, string? Source, string? DiagramType,
        string ThemeMode, string? ReviewerNote, IReadOnlyList<SnapshotComment> Comments,
        string AppVersion, DateTimeOffset CreatedUtc, string SnapshotId);

    /// <summary>Build options: a passphrase (≥ 8 characters) seals the payload with <see cref="SnapshotCrypto"/>.</summary>
    public sealed record SnapshotBuildOptions(string? Passphrase = null, int Iterations = SnapshotCrypto.DefaultIterations);

    /// <summary>Build outcome; <see cref="Bytes"/> is the UTF-8 size of <see cref="Html"/>.</summary>
    public sealed record SnapshotBuildResult(bool Success, string? Html, string? Error, long Bytes);

    /// <summary>
    /// Builds the single-file commentable HTML snapshot (spec §3.5.6): a strict CSP whose only script
    /// source is the SHA-256 hash of the embedded viewer, the re-sanitized rendered SVG (no Mermaid
    /// runtime, C20), and a JSON data block that is either the plain payload or an AES-GCM envelope.
    /// Pure and never throws; every failure is reported through the result/out parameters.
    /// </summary>
    public sealed class CommentableHtmlSnapshotService
    {
        public const int PayloadSchema = 1;
        public const int CommentsSchema = 1;
        public const int MaxTitleLength = 200;
        public const int MaxNoteLength = 2_000;
        public const int MaxSvgBytes = 8 * 1024 * 1024;
        public const int MaxSourceBytes = 1024 * 1024;
        public const int MaxComments = 2_000;
        public const int MaxCommentTextLength = 4_000;
        public const int MaxAuthorLength = 80;
        public const int MinPassphraseLength = 8;

        /// <summary>Largest comments JSON accepted by <see cref="TryParseCommentsJson"/>.</summary>
        public const int MaxCommentsJsonChars = 16 * 1024 * 1024;

        /// <summary>Id of the plain payload block.</summary>
        public const string PlainDataElementId = "mdd-snapshot-data";

        /// <summary>Id of the sealed envelope block.</summary>
        public const string SealedDataElementId = "mdd-snapshot-sealed";

        /// <summary>Document title of sealed snapshots (the real title is encrypted).</summary>
        public const string SealedDocumentTitle = "Protected review snapshot";

        private const string DefaultAppVersion = "2.0.2";
        private const string DataBlockOpenPrefix = "<script type=\"application/json\" id=\"";
        private const string ScriptClose = "</script>";

        private static readonly Regex CommentIdPattern = new("^[A-Za-z0-9-]{8,32}$", RegexOptions.CultureInvariant);
        private static readonly Regex SnapshotIdPattern = new("^[0-9a-f]{16}$", RegexOptions.CultureInvariant);
        private static readonly Regex AppVersionPattern = new("^[0-9A-Za-z.+-]{1,20}$", RegexOptions.CultureInvariant);
        private static readonly Regex DiagramTypePattern = new("^[A-Za-z0-9_-]{1,40}$", RegexOptions.CultureInvariant);

        private static readonly string ScriptDigest = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(SnapshotViewerAssets.ViewerScript)));

        /// <summary>The embedded viewer script (LF line endings; byte-identical in every snapshot).</summary>
        public static string ViewerScript => SnapshotViewerAssets.ViewerScript;

        /// <summary>The embedded viewer stylesheet.</summary>
        public static string ViewerCss => SnapshotViewerAssets.ViewerCss;

        /// <summary><c>"sha256-" + Base64(SHA256(UTF8(ViewerScript)))</c>, computed once.</summary>
        public static string ScriptHash { get; } = "sha256-" + ScriptDigest;

        /// <summary>The snapshot CSP: no network, no plugins, no frames, only the hashed viewer script.</summary>
        public static string ContentSecurityPolicy { get; } =
            "default-src 'none'; script-src 'sha256-" + ScriptDigest + "'; style-src 'unsafe-inline'; img-src data: blob:; " +
            "connect-src 'none'; font-src 'none'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'";

        /// <summary>A fresh random 16-hex-character snapshot id.</summary>
        public static string NewSnapshotId()
        {
            Span<byte> bytes = stackalloc byte[8];
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        /// <summary>Suggested save name: <c>&lt;file-stem&gt;-review.html</c> (<c>diagram-review.html</c> without a file).</summary>
        public static string SuggestFileName(string? sourceFilePath)
        {
            var name = string.IsNullOrWhiteSpace(sourceFilePath) ? string.Empty : sourceFilePath.Replace('\\', '/');
            var slash = name.LastIndexOf('/');
            if (slash >= 0) name = name[(slash + 1)..];
            var stem = Path.GetFileNameWithoutExtension(name);
            var invalid = Path.GetInvalidFileNameChars();
            stem = new string(stem.Where(c => !invalid.Contains(c) && c != '/' && c != '\\').ToArray()).Trim();
            return (string.IsNullOrEmpty(stem) ? "diagram" : stem) + "-review.html";
        }

        /// <summary>
        /// Validates <paramref name="content"/> and builds the snapshot HTML. Never throws.
        /// </summary>
        public SnapshotBuildResult Build(SnapshotContent content, SnapshotBuildOptions options)
        {
            try
            {
                return BuildCore(content, options);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Never surface exception text: it could in theory echo user data.
                return Fail("The snapshot couldn't be built.");
            }
        }

        private static SnapshotBuildResult BuildCore(SnapshotContent? content, SnapshotBuildOptions? options)
        {
            if (content == null) return Fail("Nothing to export.");
            options ??= new SnapshotBuildOptions();

            var title = NormalizeSingleLine(content.Title);
            if (title.Length == 0) return Fail("Add a title.");
            if (title.Length > MaxTitleLength) return Fail($"The title can be up to {MaxTitleLength} characters.");

            var snapshotId = (content.SnapshotId ?? string.Empty).Trim().ToLowerInvariant();
            if (!SnapshotIdPattern.IsMatch(snapshotId)) return Fail("The snapshot id must be 16 hex characters.");

            var theme = NormalizeTheme(content.ThemeMode);
            var appVersion = content.AppVersion != null && AppVersionPattern.IsMatch(content.AppVersion) ? content.AppVersion : DefaultAppVersion;
            var diagramType = content.DiagramType != null && DiagramTypePattern.IsMatch(content.DiagramType) ? content.DiagramType : null;

            string? note = null;
            if (!string.IsNullOrWhiteSpace(content.ReviewerNote))
            {
                note = content.ReviewerNote.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
                if (note.Length > MaxNoteLength) return Fail($"The reviewer note can be up to {MaxNoteLength:N0} characters.");
            }

            var source = content.Source;
            if (source != null && Encoding.UTF8.GetByteCount(source) > MaxSourceBytes) return Fail("The diagram source is larger than 1 MB.");

            if (string.IsNullOrWhiteSpace(content.Svg)) return Fail("The diagram hasn't been rendered.");
            if (Encoding.UTF8.GetByteCount(content.Svg) > MaxSvgBytes) return Fail("The diagram SVG is larger than 8 MB.");
            var sanitized = SvgSanitizer.Sanitize(content.Svg, SvgSanitizeProfile.Snapshot);
            if (!sanitized.Success || string.IsNullOrWhiteSpace(sanitized.Svg)) return Fail("The diagram SVG couldn't be sanitized.");
            if (Encoding.UTF8.GetByteCount(sanitized.Svg) > MaxSvgBytes) return Fail("The diagram SVG is larger than 8 MB.");

            var inputComments = content.Comments ?? Array.Empty<SnapshotComment>();
            if (inputComments.Count > MaxComments) return Fail($"A snapshot can hold up to {MaxComments:N0} comments.");
            var comments = new List<SnapshotComment>(inputComments.Count);
            for (var i = 0; i < inputComments.Count; i++)
            {
                if (!TryNormalizeComment(inputComments[i], out var normalized, out var reason)) return Fail($"Comment {i + 1} {reason}.");
                comments.Add(normalized!);
            }
            var finalComments = NormalizeList(comments);

            var sealedMode = options.Passphrase != null;
            if (sealedMode)
            {
                if (options.Passphrase!.Length < MinPassphraseLength) return Fail($"Use a passphrase of at least {MinPassphraseLength} characters.");
                if (options.Iterations < SnapshotCrypto.MinIterations || options.Iterations > SnapshotCrypto.MaxIterations)
                {
                    return Fail($"Iterations must be between {SnapshotCrypto.MinIterations:N0} and {SnapshotCrypto.MaxIterations:N0}.");
                }
            }

            var payload = WritePayloadJson(new SnapshotContent(title, sanitized.Svg, source, diagramType, theme, note, finalComments,
                appVersion, content.CreatedUtc, snapshotId));

            string dataId;
            string dataText;
            if (sealedMode)
            {
                dataId = SealedDataElementId;
                dataText = SnapshotCrypto.Seal(payload, options.Passphrase!, options.Iterations);
            }
            else
            {
                dataId = PlainDataElementId;
                dataText = payload;
            }

            // Defence in depth: both JSON writers escape '<', so this can't trigger.
            if (dataText.Contains("</", StringComparison.Ordinal)) return Fail("The snapshot couldn't be built.");

            var html = ComposeHtml(theme, appVersion, sealedMode ? SealedDocumentTitle : title, dataId, dataText);
            return new SnapshotBuildResult(true, html, null, Encoding.UTF8.GetByteCount(html));
        }

        /// <summary>
        /// The exact document layout. The viewer's "Save copy with comments" rebuilds this same
        /// template in JavaScript, so any change here must be mirrored in <c>buildDocument</c>.
        /// </summary>
        private static string ComposeHtml(string theme, string appVersion, string documentTitle, string dataId, string dataText)
        {
            var sb = new StringBuilder(dataText.Length + ViewerScript.Length + ViewerCss.Length + 2048);
            sb.Append("<!DOCTYPE html>\n");
            sb.Append("<html lang=\"en\" data-theme=\"").Append(EncodeAttribute(theme)).Append("\">\n");
            sb.Append("<head>\n");
            sb.Append("<meta charset=\"utf-8\">\n");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(EncodeAttribute(ContentSecurityPolicy)).Append("\">\n");
            sb.Append("<meta name=\"generator\" content=\"").Append(EncodeAttribute("MermaidDiagram " + appVersion)).Append("\">\n");
            sb.Append("<meta name=\"referrer\" content=\"no-referrer\">\n");
            sb.Append("<title>").Append(EncodeText(documentTitle)).Append("</title>\n");
            sb.Append("<style>").Append(ViewerCss).Append("</style>\n");
            sb.Append("</head>\n");
            sb.Append("<body>\n");
            sb.Append("<noscript>This review snapshot needs JavaScript.</noscript>\n");
            sb.Append("<div id=\"mdd-app\" hidden></div>\n");
            sb.Append(DataBlockOpenPrefix).Append(dataId).Append("\">").Append(dataText).Append(ScriptClose).Append('\n');
            sb.Append("<script>").Append(ViewerScript).Append(ScriptClose).Append('\n');
            sb.Append("</body>\n");
            sb.Append("</html>\n");
            return sb.ToString();
        }

        /// <summary>
        /// Parses an exported comments file (<c>{"schema":1,"snapshotId":…,"title":…,"comments":[…]}</c>) for
        /// seeding. Same rules as the viewer: schema 1, ≤ 2,000 comments, valid ids, text 1–4,000, author ≤ 80,
        /// coordinates clamped to [0,1]; duplicate ids keep the newer <c>updatedUtc</c>; duplicate numbers are
        /// renumbered after the highest. Any invalid comment rejects the file. Never throws.
        /// </summary>
        public bool TryParseCommentsJson(string json, out IReadOnlyList<SnapshotComment> comments, out string? error)
        {
            comments = Array.Empty<SnapshotComment>();
            error = null;
            if (string.IsNullOrWhiteSpace(json)) { error = "The file is empty."; return false; }
            if (json.Length > MaxCommentsJsonChars) { error = "The file is too large."; return false; }
            try
            {
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) { error = "The file isn't a comments export."; return false; }
                if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number
                    || !schema.TryGetInt32(out var schemaValue) || schemaValue != CommentsSchema)
                {
                    error = "Unsupported comments schema.";
                    return false;
                }
                if (!root.TryGetProperty("comments", out var list) || list.ValueKind != JsonValueKind.Array)
                {
                    error = "The file has no comments list.";
                    return false;
                }
                if (!TryReadCommentArray(list, out var parsed, out error)) return false;
                comments = parsed;
                return true;
            }
            catch (JsonException)
            {
                error = "The file isn't valid JSON.";
                return false;
            }
        }

        /// <summary>
        /// Serializes comments in the exported-file shape the viewer produces (indented, schema 1),
        /// suitable for <see cref="TryParseCommentsJson"/> and the viewer's Import.
        /// </summary>
        public static string BuildCommentsJson(string snapshotId, string title, IReadOnlyList<SnapshotComment> comments)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schema", CommentsSchema);
                writer.WriteString("snapshotId", snapshotId ?? string.Empty);
                writer.WriteString("title", title ?? string.Empty);
                writer.WritePropertyName("comments");
                WriteComments(writer, comments ?? Array.Empty<SnapshotComment>());
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>
        /// Finds the data block of a snapshot produced by <see cref="Build"/> (or a viewer "Save copy"),
        /// decrypts it when sealed, and returns the content. Never throws.
        /// </summary>
        public bool TryExtractPayload(string html, string? passphrase, out SnapshotContent? content, out string? error)
        {
            content = null;
            error = null;
            try
            {
                if (string.IsNullOrEmpty(html)) { error = "This isn't a review snapshot."; return false; }
                string? json = null;
                if (TryFindDataBlock(html, PlainDataElementId, out var plain))
                {
                    json = plain;
                }
                else if (TryFindDataBlock(html, SealedDataElementId, out var envelope))
                {
                    if (string.IsNullOrEmpty(passphrase)) { error = "This snapshot is protected with a passphrase."; return false; }
                    if (!SnapshotCrypto.TryOpen(envelope, passphrase, out json, out error)) return false;
                }
                else
                {
                    error = "This isn't a review snapshot.";
                    return false;
                }

                if (!TryReadPayload(json!, out content))
                {
                    content = null;
                    error = SnapshotCrypto.DamagedMessage;
                    return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                content = null;
                error = SnapshotCrypto.DamagedMessage;
                return false;
            }
        }

        // ---------------------------------------------------------------- payload JSON

        private static string WritePayloadJson(SnapshotContent c)
        {
            using var stream = new MemoryStream();
            // Default options => JavaScriptEncoder.Default: escapes < > & ' " + and all non-ASCII as \uXXXX,
            // so the data block can never contain "</script>".
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schema", PayloadSchema);
                writer.WriteString("snapshotId", c.SnapshotId);
                writer.WriteString("title", c.Title);
                writer.WriteString("createdUtc", FormatUtc(c.CreatedUtc));
                writer.WriteString("appVersion", c.AppVersion);
                WriteNullableString(writer, "diagramType", c.DiagramType);
                writer.WriteString("theme", c.ThemeMode);
                WriteNullableString(writer, "note", c.ReviewerNote);
                writer.WriteString("svg", c.Svg);
                WriteNullableString(writer, "source", c.Source);
                writer.WritePropertyName("comments");
                WriteComments(writer, c.Comments);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void WriteComments(Utf8JsonWriter writer, IReadOnlyList<SnapshotComment> comments)
        {
            writer.WriteStartArray();
            foreach (var c in comments.OrderBy(c => c.Number))
            {
                writer.WriteStartObject();
                writer.WriteString("id", c.Id);
                writer.WriteNumber("number", c.Number);
                writer.WriteNumber("x", c.X);
                writer.WriteNumber("y", c.Y);
                writer.WriteString("author", c.Author ?? string.Empty);
                writer.WriteString("text", c.Text);
                writer.WriteString("createdUtc", FormatUtc(c.CreatedUtc));
                writer.WriteString("updatedUtc", FormatUtc(c.UpdatedUtc));
                writer.WriteBoolean("resolved", c.Resolved);
                if (c.Resolved && c.ResolvedUtc.HasValue) writer.WriteString("resolvedUtc", FormatUtc(c.ResolvedUtc.Value));
                else writer.WriteNull("resolvedUtc");
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
        {
            if (value == null) writer.WriteNull(name);
            else writer.WriteString(name, value);
        }

        private static bool TryReadPayload(string json, out SnapshotContent? content)
        {
            content = null;
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number
                || !schema.TryGetInt32(out var schemaValue) || schemaValue != PayloadSchema) return false;
            var svg = GetString(root, "svg");
            var title = GetString(root, "title");
            var snapshotId = GetString(root, "snapshotId");
            if (string.IsNullOrEmpty(svg) || title == null || snapshotId == null) return false;
            if (!TryParseUtc(GetString(root, "createdUtc"), out var created)) return false;

            IReadOnlyList<SnapshotComment> comments = Array.Empty<SnapshotComment>();
            if (root.TryGetProperty("comments", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                if (!TryReadCommentArray(list, out comments, out _)) return false;
            }

            content = new SnapshotContent(title, svg, GetString(root, "source"), GetString(root, "diagramType"),
                NormalizeTheme(GetString(root, "theme")), GetString(root, "note"), comments,
                GetString(root, "appVersion") ?? string.Empty, created, snapshotId);
            return true;
        }

        private static string? GetString(JsonElement root, string name)
            => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

        private static bool TryFindDataBlock(string html, string id, out string text)
        {
            text = string.Empty;
            var open = DataBlockOpenPrefix + id + "\">";
            var start = html.IndexOf(open, StringComparison.Ordinal);
            if (start < 0) return false;
            start += open.Length;
            var end = html.IndexOf(ScriptClose, start, StringComparison.OrdinalIgnoreCase);
            if (end < 0) return false;
            text = html[start..end];
            return true;
        }

        // ---------------------------------------------------------------- comments

        private static bool TryReadCommentArray(JsonElement list, out IReadOnlyList<SnapshotComment> comments, out string? error)
        {
            comments = Array.Empty<SnapshotComment>();
            error = null;
            var count = list.GetArrayLength();
            if (count > MaxComments) { error = $"Too many comments (the limit is {MaxComments:N0})."; return false; }
            var parsed = new List<SnapshotComment>(count);
            var index = 0;
            foreach (var item in list.EnumerateArray())
            {
                index++;
                if (!TryReadComment(item, out var comment, out var reason))
                {
                    error = $"Comment {index} {reason}.";
                    return false;
                }
                parsed.Add(comment!);
            }
            comments = NormalizeList(parsed);
            return true;
        }

        private static bool TryReadComment(JsonElement c, out SnapshotComment? comment, out string reason)
        {
            comment = null;
            reason = "is not an object";
            if (c.ValueKind != JsonValueKind.Object) return false;

            reason = "has an invalid id";
            var id = GetString(c, "id");
            if (id == null || !CommentIdPattern.IsMatch(id)) return false;

            reason = "has an invalid number";
            if (!c.TryGetProperty("number", out var numberEl) || numberEl.ValueKind != JsonValueKind.Number
                || !numberEl.TryGetInt32(out var number) || number < 1 || number > 1_000_000) return false;

            reason = "has invalid coordinates";
            if (!TryGetFinite(c, "x", out var x) || !TryGetFinite(c, "y", out var y)) return false;

            reason = "has an invalid author";
            var author = string.Empty;
            if (c.TryGetProperty("author", out var authorEl) && authorEl.ValueKind != JsonValueKind.Null)
            {
                if (authorEl.ValueKind != JsonValueKind.String) return false;
                author = authorEl.GetString() ?? string.Empty;
                if (author.Length > MaxAuthorLength) return false;
            }

            reason = "has invalid text";
            var text = GetString(c, "text");
            if (text == null || string.IsNullOrWhiteSpace(text) || text.Length > MaxCommentTextLength) return false;

            reason = "has an invalid createdUtc";
            if (!TryParseUtc(GetString(c, "createdUtc"), out var created)) return false;

            reason = "has an invalid updatedUtc";
            var updated = created;
            if (c.TryGetProperty("updatedUtc", out var updatedEl) && updatedEl.ValueKind != JsonValueKind.Null)
            {
                if (updatedEl.ValueKind != JsonValueKind.String || !TryParseUtc(updatedEl.GetString(), out updated)) return false;
            }

            reason = "has an invalid resolved flag";
            var resolved = false;
            if (c.TryGetProperty("resolved", out var resolvedEl) && resolvedEl.ValueKind != JsonValueKind.Null)
            {
                if (resolvedEl.ValueKind == JsonValueKind.True) resolved = true;
                else if (resolvedEl.ValueKind != JsonValueKind.False) return false;
            }

            reason = "has an invalid resolvedUtc";
            DateTimeOffset? resolvedAt = null;
            if (c.TryGetProperty("resolvedUtc", out var resolvedAtEl) && resolvedAtEl.ValueKind != JsonValueKind.Null)
            {
                if (resolvedAtEl.ValueKind != JsonValueKind.String || !TryParseUtc(resolvedAtEl.GetString(), out var ra)) return false;
                resolvedAt = ra;
            }

            comment = new SnapshotComment(id, number, System.Math.Clamp(x, 0, 1), System.Math.Clamp(y, 0, 1), author, text,
                created, updated, resolved, resolved ? resolvedAt : null);
            reason = string.Empty;
            return true;
        }

        private static bool TryNormalizeComment(SnapshotComment? c, out SnapshotComment? normalized, out string reason)
        {
            normalized = null;
            reason = "is missing";
            if (c == null) return false;
            reason = "has an invalid id";
            if (c.Id == null || !CommentIdPattern.IsMatch(c.Id)) return false;
            reason = "has an invalid number";
            if (c.Number < 1 || c.Number > 1_000_000) return false;
            reason = "has invalid coordinates";
            if (!double.IsFinite(c.X) || !double.IsFinite(c.Y)) return false;
            reason = "has an invalid author";
            var author = c.Author ?? string.Empty;
            if (author.Length > MaxAuthorLength) return false;
            reason = "has invalid text";
            if (string.IsNullOrWhiteSpace(c.Text) || c.Text.Length > MaxCommentTextLength) return false;
            normalized = c with
            {
                X = System.Math.Clamp(c.X, 0, 1),
                Y = System.Math.Clamp(c.Y, 0, 1),
                Author = author,
                ResolvedUtc = c.Resolved ? c.ResolvedUtc : null,
            };
            reason = string.Empty;
            return true;
        }

        /// <summary>Duplicate ids: newer <c>UpdatedUtc</c> wins (first position kept). Duplicate numbers: renumbered after the max.</summary>
        internal static IReadOnlyList<SnapshotComment> NormalizeList(IReadOnlyList<SnapshotComment> comments)
        {
            var byId = new Dictionary<string, int>(StringComparer.Ordinal);
            var list = new List<SnapshotComment>(comments.Count);
            foreach (var c in comments)
            {
                if (byId.TryGetValue(c.Id, out var at))
                {
                    if (c.UpdatedUtc > list[at].UpdatedUtc) list[at] = c;
                }
                else
                {
                    byId[c.Id] = list.Count;
                    list.Add(c);
                }
            }
            var max = list.Count == 0 ? 0 : list.Max(c => c.Number);
            var used = new HashSet<int>();
            for (var i = 0; i < list.Count; i++)
            {
                if (!used.Add(list[i].Number))
                {
                    max++;
                    list[i] = list[i] with { Number = max };
                    used.Add(max);
                }
            }
            return list;
        }

        // ---------------------------------------------------------------- helpers

        private static bool TryGetFinite(JsonElement obj, string name, out double value)
        {
            value = 0;
            return obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number
                && el.TryGetDouble(out value) && double.IsFinite(value);
        }

        private static bool TryParseUtc(string? text, out DateTimeOffset value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(text) || text.Length > 40) return false;
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)) return false;
            value = parsed.ToUniversalTime();
            return true;
        }

        /// <summary>ISO 8601 UTC with milliseconds, the same shape as JavaScript's <c>toISOString()</c>.</summary>
        internal static string FormatUtc(DateTimeOffset value)
            => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        private static string NormalizeTheme(string? theme)
        {
            var t = (theme ?? string.Empty).Trim().ToLowerInvariant();
            return t == "light" || t == "dark" ? t : "system";
        }

        private static string NormalizeSingleLine(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            foreach (var ch in text) sb.Append(char.IsControl(ch) ? ' ' : ch);
            return sb.ToString().Trim();
        }

        /// <summary>Text content: the five characters the viewer's <c>escapeHtml</c> also encodes.</summary>
        internal static string EncodeText(string text)
        {
            var sb = new StringBuilder(text.Length + 16);
            foreach (var ch in text)
            {
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&#39;"); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>Attribute values: the four characters the viewer's <c>escapeAttr</c> also encodes.</summary>
        internal static string EncodeAttribute(string text)
            => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
                   .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

        private static SnapshotBuildResult Fail(string error) => new(false, null, error, 0);
    }
}
