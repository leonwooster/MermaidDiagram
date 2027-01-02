using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Notion publisher (spec §3.4.4, API <c>2022-06-28</c>, base fixed to <c>https://api.notion.com/v1</c>).
    /// Each diagram is a marker block (a <c>callout</c> with metadata, or a small <c>paragraph</c> when
    /// metadata is off) whose plain text contains <c>mermaid-diagram-sync:{id}</c>, followed by a
    /// <c>code</c> block (language <c>mermaid</c>) with the source in ≤ 2,000-character rich-text chunks
    /// (over 100 chunks is refused, C17). The page children are read (≤ 10 pages of 100); found → both
    /// blocks are PATCHed, otherwise the pair is appended in one request. Never throws from the async methods.
    /// </summary>
    internal sealed class NotionPublishClient : PublishHttpClientBase, IWikiPullClient
    {
        public const string ApiBase = "https://api.notion.com/v1";
        public const string VersionHeader = "Notion-Version";
        public const string ApiVersion = "2022-06-28";
        public const int MaxChunkChars = 2000;
        public const int MaxChunks = 100;
        public const int PageSize = 100;
        public const int MaxPages = 10;
        public const string Emoji = "🧜";
        public const string MarkerPrefix = "mermaid-diagram-sync:";

        public NotionPublishClient(HttpMessageHandler handler, TimeSpan? timeout = null)
            : base(handler, timeout)
        {
        }

        public override PublishProviderKind Kind => PublishProviderKind.Notion;

        protected override string ProviderName => "Notion";

        #region URLs, headers and payloads

        internal static string ChildrenUrl(string pageId, string? cursor = null) =>
            $"{ApiBase}/blocks/{pageId}/children?page_size={PageSize}" + (string.IsNullOrEmpty(cursor) ? string.Empty : "&start_cursor=" + Uri.EscapeDataString(cursor));

        internal static string AppendUrl(string pageId) => $"{ApiBase}/blocks/{pageId}/children";

        internal static string BlockUrl(string blockId) => $"{ApiBase}/blocks/{Uri.EscapeDataString(blockId)}";

        internal static string PageUrl(string pageId) => $"{ApiBase}/pages/{pageId}";

        /// <summary>The public page URL (<c>https://www.notion.so/{32 hex}</c>).</summary>
        internal static string PublicPageUrl(string pageId) => "https://www.notion.so/" + pageId.Replace("-", string.Empty, StringComparison.Ordinal);

        private static List<KeyValuePair<string, string>> Headers(string? token) => new()
        {
            new("Accept", "application/json"),
            new("Authorization", token == null ? RedactedHeaderValue : "Bearer " + token),
            new(VersionHeader, ApiVersion),
            new("User-Agent", UserAgent),
        };

        /// <summary>Splits <paramref name="source"/> into ≤ 2,000-character chunks without splitting surrogate pairs.</summary>
        internal static List<string> Chunk(string? source, int size = MaxChunkChars)
        {
            var chunks = new List<string>();
            var text = source ?? string.Empty;
            var index = 0;
            while (index < text.Length)
            {
                var length = System.Math.Min(size, text.Length - index);
                if (length < text.Length - index && length > 1 && char.IsHighSurrogate(text[index + length - 1])) length--;
                chunks.Add(text.Substring(index, length));
                index += length;
            }
            if (chunks.Count == 0) chunks.Add(string.Empty);
            return chunks;
        }

        private static JsonArray RichText(IEnumerable<string> chunks, string? color = null)
        {
            var array = new JsonArray();
            foreach (var chunk in chunks)
            {
                var item = new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = new JsonObject { ["content"] = chunk },
                };
                if (color != null) item["annotations"] = new JsonObject { ["color"] = color };
                array.Add(item);
            }
            return array;
        }

        /// <summary>The callout text (title shortened so the text stays within one chunk).</summary>
        internal static string CalloutText(PublishRequest request)
        {
            var title = (request.DiagramTitle ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (title.Length == 0) title = "Diagram";
            if (title.Length > 200) title = title.Substring(0, 200) + "…";
            return $"{Emoji} {title} — synced from MermaidDiagram {request.AppVersion} · {FormatUtc(request.NowUtc)} UTC · sha256:{PublishContentHasher.Short(request.ContentHash)} · {MarkerPrefix}{request.MarkerId}";
        }

        private static JsonObject MarkerContent(PublishRequest request, bool callout) => callout
            ? new JsonObject
            {
                ["rich_text"] = RichText(Chunk(CalloutText(request))),
                ["icon"] = new JsonObject { ["type"] = "emoji", ["emoji"] = Emoji },
            }
            : new JsonObject { ["rich_text"] = RichText(new[] { MarkerPrefix + request.MarkerId }, "gray") };

        private static JsonObject CodeContent(IReadOnlyList<string> chunks) =>
            new() { ["language"] = "mermaid", ["rich_text"] = RichText(chunks) };

        internal static string AppendBody(PublishRequest request, IReadOnlyList<string> chunks, bool callout)
        {
            var type = callout ? "callout" : "paragraph";
            var body = new JsonObject
            {
                ["children"] = new JsonArray
                {
                    new JsonObject { ["object"] = "block", ["type"] = type, [type] = MarkerContent(request, callout) },
                    new JsonObject { ["object"] = "block", ["type"] = "code", ["code"] = CodeContent(chunks) },
                },
            };
            return body.ToJsonString(BodyOptions);
        }

        internal static string CodePatchBody(IReadOnlyList<string> chunks) =>
            new JsonObject { ["code"] = CodeContent(chunks) }.ToJsonString(BodyOptions);

        internal static string MarkerPatchBody(PublishRequest request, string blockType) =>
            new JsonObject { [blockType] = MarkerContent(request, blockType == "callout") }.ToJsonString(BodyOptions);

        #endregion

        /// <inheritdoc />
        public override PublishDryRun BuildDryRun(PublishRequest request, PublishFileState? state)
        {
            try
            {
                var prepared = Prepare(request, out _, out var error);
                if (prepared == null) return InvalidDryRun(error!);
                var (profile, chunks) = prepared.Value;
                var pageId = profile.PageId!;
                var headers = Headers(null);
                var calls = new List<PublishPlannedCall>
                {
                    Planned("GET", ChildrenUrl(pageId), headers, null, $"Read the page blocks (up to {MaxPages} pages of {PageSize}) to find marker {request.MarkerId}"),
                };
                string summary;
                var stored = state?.LastPublishedHash != null && !string.IsNullOrWhiteSpace(state.RemoteObjectId) ? state.RemoteObjectId!.Trim() : null;
                if (stored != null)
                {
                    calls.Add(Planned("PATCH", BlockUrl(stored), headers, CodePatchBody(chunks), $"Update the code block {stored} (stored) with {chunks.Count} chunk(s)"));
                    var markerType = profile.IncludeMetadata ? "callout" : "paragraph";
                    calls.Add(Planned("PATCH", BlockUrl("{marker block}"), headers, MarkerPatchBody(request, markerType), $"Update the {markerType} with the new time and hash"));
                    summary = $"Will update the synced code block on Notion page {pageId} (appending a new one if it was removed).";
                }
                else
                {
                    calls.Add(Planned("PATCH", AppendUrl(pageId), headers, AppendBody(request, chunks, profile.IncludeMetadata),
                        $"Append a {(profile.IncludeMetadata ? "callout" : "marker paragraph")} and a code block ({chunks.Count} chunk(s)), or update them if the marker is found"));
                    summary = $"Will add the diagram to the end of Notion page {pageId}.";
                }
                return new PublishDryRun(true, null, calls, summary);
            }
            catch (Exception ex)
            {
                return InvalidDryRun($"The dry run failed: {ex.GetType().Name}");
            }
        }

        /// <inheritdoc />
        public override async Task<PublishConnectionTestResult> TestConnectionAsync(PublishTargetProfile profile, string token, CancellationToken ct)
        {
            var known = Secrets(token);
            try
            {
                var validation = PublishTargetValidator.ValidateProfile(profile);
                if (!validation.IsValid) return TestFail(PublishErrorKind.InvalidConfig, validation.Error!, known);
                var p = validation.Normalized!;
                if (p.Provider != PublishProviderKind.Notion) return TestFail(PublishErrorKind.InvalidConfig, "The target doesn't match this publisher.", known);
                if (string.IsNullOrWhiteSpace(token)) return TestFail(PublishErrorKind.MissingToken, $"Add a token for {p.Name} first.", known);
                token = token.Trim();
                known = Secrets(token);

                using var message = CreateRequest(HttpMethod.Get, PageUrl(p.PageId!), Headers(token));
                var response = await SendAsync(message, known, ct).ConfigureAwait(false);
                if (!response.Success) return TestFail(response.Kind, Describe(response), known);

                using var document = JsonDocument.Parse(response.Body);
                var title = PageTitle(document.RootElement) ?? "(untitled)";
                return new PublishConnectionTestResult(true, PublishErrorKind.None, Clean($"Connected to Notion. Page \"{title}\".", known));
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return TestFail(PublishErrorKind.UnexpectedResponse, "Notion returned an unexpected response.", known);
            }
            catch (Exception ex)
            {
                return TestFail(PublishErrorKind.UnexpectedResponse, $"The connection test failed: {ex.Message}", known);
            }
        }

        /// <inheritdoc />
        public override async Task<PublishResult> PublishAsync(PublishRequest request, PublishFileState? state, string token, CancellationToken ct)
        {
            var known = Secrets(token);
            try
            {
                var prepared = Prepare(request, out var errorKind, out var error);
                if (prepared == null) return Fail(errorKind, error!, known);
                var (profile, chunks) = prepared.Value;
                if (string.IsNullOrWhiteSpace(token)) return Fail(PublishErrorKind.MissingToken, $"Add a token for {profile.Name} first.", known);
                token = token.Trim();
                known = Secrets(token);
                var pageId = profile.PageId!;
                var marker = MarkerPrefix + request.MarkerId;

                // 1. Read the children (≤ 10 pages) and find the marker block followed by a code block.
                var blocks = new List<(string Id, string Type, string Text)>();
                string? cursor = null;
                for (var page = 0; page < MaxPages; page++)
                {
                    using var list = CreateRequest(HttpMethod.Get, ChildrenUrl(pageId, cursor), Headers(token));
                    var response = await SendAsync(list, known, ct).ConfigureAwait(false);
                    if (!response.Success) return Fail(response.Kind, Describe(response), known, response.RetryAfter);

                    using var document = JsonDocument.Parse(response.Body);
                    var root = document.RootElement;
                    if (!TryGet(root, "results", JsonValueKind.Array, out var results))
                        return Fail(PublishErrorKind.UnexpectedResponse, "Notion returned an unexpected block list.", known);
                    foreach (var block in results.EnumerateArray())
                    {
                        var id = GetString(block, "id");
                        var type = GetString(block, "type");
                        if (id == null || type == null) continue;
                        blocks.Add((id, type, PlainText(block, type)));
                    }
                    var hasMore = TryGet(root, "has_more", JsonValueKind.True, out _);
                    cursor = GetString(root, "next_cursor");
                    if (!hasMore || string.IsNullOrEmpty(cursor)) break;
                }

                int markerIndex = -1;
                for (var i = 0; i < blocks.Count - 1; i++)
                {
                    var b = blocks[i];
                    if ((b.Type == "callout" || b.Type == "paragraph") && b.Text.Contains(marker, StringComparison.Ordinal) && blocks[i + 1].Type == "code")
                    {
                        markerIndex = i;
                        break;
                    }
                }

                var pageUrl = PublicPageUrl(pageId);
                if (markerIndex >= 0)
                {
                    // 2a. Update the code block, then the marker block.
                    var codeId = blocks[markerIndex + 1].Id;
                    using (var patchCode = CreateRequest(HttpMethod.Patch, BlockUrl(codeId), Headers(token), JsonContent(CodePatchBody(chunks))))
                    {
                        var response = await SendAsync(patchCode, known, ct).ConfigureAwait(false);
                        if (!response.Success) return Fail(response.Kind, Describe(response), known, response.RetryAfter);
                    }
                    var markerBlock = blocks[markerIndex];
                    using (var patchMarker = CreateRequest(HttpMethod.Patch, BlockUrl(markerBlock.Id), Headers(token), JsonContent(MarkerPatchBody(request, markerBlock.Type))))
                    {
                        var response = await SendAsync(patchMarker, known, ct).ConfigureAwait(false);
                        if (!response.Success) return Fail(response.Kind, Describe(response), known, response.RetryAfter);
                    }
                    return new PublishResult(true, PublishErrorKind.None, Clean("Updated the diagram on the Notion page.", known), pageUrl, codeId, null, false, null);
                }

                // 2b. Append the marker + code pair at the end (one request).
                using var append = CreateRequest(HttpMethod.Patch, AppendUrl(pageId), Headers(token), JsonContent(AppendBody(request, chunks, profile.IncludeMetadata)));
                var appended = await SendAsync(append, known, ct).ConfigureAwait(false);
                if (!appended.Success) return Fail(appended.Kind, Describe(appended), known, appended.RetryAfter);

                string? newCodeId = null;
                if (!string.IsNullOrWhiteSpace(appended.Body))
                {
                    using var document = JsonDocument.Parse(appended.Body);
                    if (TryGet(document.RootElement, "results", JsonValueKind.Array, out var results))
                    {
                        newCodeId = results.EnumerateArray().Where(r => GetString(r, "type") == "code").Select(r => GetString(r, "id")).LastOrDefault(id => id != null);
                    }
                }
                return new PublishResult(true, PublishErrorKind.None, Clean("Added the diagram to the Notion page.", known), pageUrl, newCodeId, null, true, null);
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return Fail(PublishErrorKind.UnexpectedResponse, "Notion returned an unexpected response.", known);
            }
            catch (Exception ex)
            {
                return Fail(PublishErrorKind.UnexpectedResponse, $"The publish failed: {ex.Message}", known);
            }
        }

        #region Shared

        private static (PublishTargetProfile Profile, List<string> Chunks)? Prepare(PublishRequest? request, out PublishErrorKind kind, out string? error)
        {
            kind = PublishErrorKind.InvalidConfig;
            error = null;
            if (request == null)
            {
                error = "Nothing to publish.";
                return null;
            }
            var validation = PublishTargetValidator.ValidateProfile(request.Profile);
            if (!validation.IsValid)
            {
                error = validation.Error;
                return null;
            }
            var profile = validation.Normalized!;
            if (profile.Provider != PublishProviderKind.Notion)
            {
                error = "The target doesn't match this publisher.";
                return null;
            }
            if (!PublishTargetValidator.IsValidMarkerId(request.MarkerId))
            {
                error = "The sync marker id is invalid.";
                return null;
            }
            if (string.IsNullOrWhiteSpace(request.MermaidSource))
            {
                error = "The diagram is empty.";
                return null;
            }
            var source = request.MermaidSource.Replace("\r\n", "\n", StringComparison.Ordinal);
            // v2.1: opt-in round-trip header as the first line of the code block
            if (profile.RoundTripMetadata) source = WikiPublishRoundTrip.ComposeSource(request);
            var chunks = Chunk(source);
            if (chunks.Count > MaxChunks)
            {
                kind = PublishErrorKind.PayloadTooLarge;
                error = $"The diagram source is too long for Notion (max {MaxChunks} blocks of 2,000 characters).";
                return null;
            }
            error = PublishTargetValidator.ValidateSource(request.MermaidSource);
            return error == null ? (profile, chunks) : null;
        }

        #region Pull (v2.1)

        /// <inheritdoc />
        public async Task<WikiPullResult> PullAsync(PublishTargetProfile profile, string secret, PublishFileState? state, CancellationToken ct)
        {
            var known = Secrets(secret);
            WikiPullResult PullFail(PublishErrorKind kind, string message) =>
                new(false, kind, Clean(message, known), null, WikiFormat.NotionBlocks, null, null, null, null);
            try
            {
                var validation = PublishTargetValidator.ValidateProfile(profile);
                if (!validation.IsValid) return PullFail(PublishErrorKind.InvalidConfig, validation.Error!);
                var p = validation.Normalized!;
                if (p.Provider != PublishProviderKind.Notion) return PullFail(PublishErrorKind.InvalidConfig, "The target doesn't match this publisher.");
                if (string.IsNullOrWhiteSpace(secret)) return PullFail(PublishErrorKind.MissingToken, $"Add a token for {p.Name} first.");
                secret = secret.Trim();
                known = Secrets(secret);
                var pageId = p.PageId!;

                // ≤ 10 pages of 100 children, concatenated into one {"results":[…]} document for the adapter
                var all = new JsonArray();
                DateTimeOffset? lastEdited = null;
                string? cursor = null;
                for (var page = 0; page < MaxPages; page++)
                {
                    using var list = CreateRequest(HttpMethod.Get, ChildrenUrl(pageId, cursor), Headers(secret));
                    var response = await SendAsync(list, known, ct).ConfigureAwait(false);
                    if (!response.Success) return PullFail(response.Kind, Describe(response));

                    using var document = JsonDocument.Parse(response.Body);
                    var root = document.RootElement;
                    if (!TryGet(root, "results", JsonValueKind.Array, out var results))
                        return PullFail(PublishErrorKind.UnexpectedResponse, "Notion returned an unexpected block list.");
                    foreach (var block in results.EnumerateArray())
                    {
                        all.Add(JsonNode.Parse(block.GetRawText()));
                        if (GetString(block, "type") == "code"
                            && DateTimeOffset.TryParse(GetString(block, "last_edited_time"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var edited)
                            && (lastEdited == null || edited > lastEdited))
                        {
                            lastEdited = edited.ToUniversalTime();
                        }
                    }
                    var hasMore = TryGet(root, "has_more", JsonValueKind.True, out _);
                    cursor = GetString(root, "next_cursor");
                    if (!hasMore || string.IsNullOrEmpty(cursor)) break;
                }

                var raw = new JsonObject { ["results"] = all }.ToJsonString(BodyOptions);
                return new WikiPullResult(true, PublishErrorKind.None, $"Read {all.Count} blocks from the Notion page.", raw, WikiFormat.NotionBlocks,
                    null, pageId, lastEdited, null);
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return PullFail(PublishErrorKind.UnexpectedResponse, "Notion returned an unexpected response.");
            }
            catch (Exception ex)
            {
                return PullFail(PublishErrorKind.UnexpectedResponse, $"The pull failed: {ex.Message}");
            }
        }

        #endregion

        // Concatenated plain text of a block's rich_text.
        private static string PlainText(JsonElement block, string type)
        {
            if (!TryGet(block, type, JsonValueKind.Object, out var content) || !TryGet(content, "rich_text", JsonValueKind.Array, out var rich)) return string.Empty;
            var builder = new StringBuilder();
            foreach (var item in rich.EnumerateArray())
            {
                var text = GetString(item, "plain_text");
                if (text == null && TryGet(item, "text", JsonValueKind.Object, out var t)) text = GetString(t, "content");
                builder.Append(text);
            }
            return builder.ToString();
        }

        private static string? PageTitle(JsonElement page)
        {
            if (!TryGet(page, "properties", JsonValueKind.Object, out var properties)) return null;
            foreach (var property in properties.EnumerateObject())
            {
                if (GetString(property.Value, "type") != "title") continue;
                if (!TryGet(property.Value, "title", JsonValueKind.Array, out var parts)) return null;
                var builder = new StringBuilder();
                foreach (var part in parts.EnumerateArray()) builder.Append(GetString(part, "plain_text"));
                return builder.ToString();
            }
            return null;
        }

        private static string Describe(PublishHttpResponse response) => response.Kind switch
        {
            PublishErrorKind.Unauthorized => "Notion rejected the token (401). Check the integration secret.",
            PublishErrorKind.Forbidden => "Notion denied access (403). Check the integration's capabilities (read and update content).",
            PublishErrorKind.NotFound => "Notion: the integration isn't shared with this page (404). Share it in Notion → ••• → Connections.",
            PublishErrorKind.PayloadTooLarge => "The diagram is too large for Notion (413).",
            _ => response.Message,
        };

        #endregion
    }
}
