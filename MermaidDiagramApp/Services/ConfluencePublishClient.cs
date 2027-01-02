using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Confluence Cloud / Server-DC publisher (spec §3.4.4, REST v1 <c>/rest/api/content</c>). Cloud uses
    /// <c>Authorization: Basic base64(email:token)</c>, Server/DC a Personal Access Token as Bearer.
    /// A publish reads the page (version, title, storage body), uploads or updates the attachment
    /// <c>mdd-{id}.svg</c>/<c>.png</c> (multipart, <c>X-Atlassian-Token: no-check</c>), replaces or appends
    /// the anchored sync section (<see cref="ConfluenceStorageBuilder"/>) and PUTs version n+1. A 409 on
    /// the PUT re-reads the page and retries once. Never throws from the async methods.
    /// </summary>
    internal sealed class ConfluencePublishClient : PublishHttpClientBase, IWikiPullClient
    {
        public const string AtlassianTokenHeader = "X-Atlassian-Token";
        public const string VersionMessage = "Diagram synced from MermaidDiagram";

        private readonly PublishProviderKind _kind;

        public ConfluencePublishClient(PublishProviderKind kind, HttpMessageHandler handler, TimeSpan? timeout = null)
            : base(handler, timeout)
        {
            if (kind != PublishProviderKind.ConfluenceCloud && kind != PublishProviderKind.ConfluenceServer)
                throw new ArgumentOutOfRangeException(nameof(kind), "Not a Confluence provider.");
            _kind = kind;
        }

        public override PublishProviderKind Kind => _kind;

        protected override string ProviderName => "Confluence";

        #region URLs and headers

        internal static string PageUrl(string baseUrl, string pageId) =>
            $"{baseUrl}/rest/api/content/{pageId}?expand=body.storage,version,title";

        internal static string PageInfoUrl(string baseUrl, string pageId) =>
            $"{baseUrl}/rest/api/content/{pageId}?expand=version";

        internal static string AttachmentLookupUrl(string baseUrl, string pageId, string fileName) =>
            $"{baseUrl}/rest/api/content/{pageId}/child/attachment?filename={Uri.EscapeDataString(fileName)}";

        internal static string AttachmentCreateUrl(string baseUrl, string pageId) =>
            $"{baseUrl}/rest/api/content/{pageId}/child/attachment";

        internal static string AttachmentDataUrl(string baseUrl, string pageId, string attachmentId) =>
            $"{baseUrl}/rest/api/content/{pageId}/child/attachment/{Uri.EscapeDataString(attachmentId)}/data";

        internal static string PutUrl(string baseUrl, string pageId) => $"{baseUrl}/rest/api/content/{pageId}";

        internal static string ViewPageUrl(string baseUrl, string pageId) => $"{baseUrl}/pages/viewpage.action?pageId={pageId}";

        /// <summary>The Authorization value: Basic for Cloud, Bearer for Server/DC. Null token → placeholder (dry run).</summary>
        private string AuthorizationValue(PublishTargetProfile profile, string? token)
        {
            if (token == null) return RedactedHeaderValue;
            return _kind == PublishProviderKind.ConfluenceCloud
                ? "Basic " + BasicCredential(profile.Email, token)
                : "Bearer " + token;
        }

        private static string BasicCredential(string? email, string token) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes((email ?? string.Empty).Trim() + ":" + token));

        private List<KeyValuePair<string, string>> Headers(PublishTargetProfile profile, string? token, bool attachment = false)
        {
            var headers = new List<KeyValuePair<string, string>>
            {
                new("Accept", "application/json"),
                new("Authorization", AuthorizationValue(profile, token)),
                new("User-Agent", UserAgent),
            };
            if (attachment) headers.Add(new(AtlassianTokenHeader, "no-check"));
            return headers;
        }

        private string[] KnownSecrets(PublishTargetProfile profile, string token)
        {
            if (_kind != PublishProviderKind.ConfluenceCloud) return Secrets(token);
            var email = (profile.Email ?? string.Empty).Trim();
            return Secrets(token, BasicCredential(email, token), email + ":" + token);
        }

        #endregion

        #region Dry run

        /// <inheritdoc />
        public override PublishDryRun BuildDryRun(PublishRequest request, PublishFileState? state)
        {
            try
            {
                var prepared = Prepare(request, out var error);
                if (prepared == null) return InvalidDryRun(error!);
                var (profile, image, fileName, mediaType) = prepared.Value;
                var baseUrl = profile.BaseUrl!;
                var pageId = profile.PageId!;
                var section = BuildSection(request, profile, fileName);

                var calls = new List<PublishPlannedCall>
                {
                    Planned("GET", PageUrl(baseUrl, pageId), Headers(profile, null), null, "Read the page version, title and body"),
                    Planned("GET", AttachmentLookupUrl(baseUrl, pageId, fileName), Headers(profile, null), null, $"Look for the attachment {fileName}"),
                };
                var attachmentSummary = $"multipart/form-data: file={fileName} ({mediaType}, {FormatSize(image.Length)}); minorEdit=true";
                var storedAttachment = state?.RemoteObjectId;
                if (!string.IsNullOrWhiteSpace(storedAttachment))
                {
                    calls.Add(new PublishPlannedCall("POST", AttachmentDataUrl(baseUrl, pageId, storedAttachment), RedactHeaders(Headers(profile, null, attachment: true)),
                        attachmentSummary, image.Length, $"Update the attachment {fileName} ({FormatSize(image.Length)}) (stored id {storedAttachment})"));
                }
                else
                {
                    calls.Add(new PublishPlannedCall("POST", AttachmentCreateUrl(baseUrl, pageId), RedactHeaders(Headers(profile, null, attachment: true)),
                        attachmentSummary, image.Length, $"Upload the attachment {fileName} ({FormatSize(image.Length)}), or update it if it already exists"));
                }

                var version = state?.RemoteVersion is int stored ? (stored + 1).ToString(CultureInfo.InvariantCulture) : "n+1";
                var hasSection = state?.LastPublishedHash != null;
                var markerShort = request.MarkerId;
                calls.Add(Planned("PUT", PutUrl(baseUrl, pageId), Headers(profile, null), section,
                    hasSection
                        ? $"Save the page as version {version}, replacing section {markerShort}"
                        : $"Save the page as version {version}, appending section {markerShort}"));

                var summary = hasSection
                    ? $"Will update the existing section on page {pageId} (version {version})."
                    : $"Will add a new section to page {pageId} (version {version}).";
                return new PublishDryRun(true, null, calls, summary);
            }
            catch (Exception ex)
            {
                return InvalidDryRun($"The dry run failed: {ex.GetType().Name}");
            }
        }

        #endregion

        #region Test connection

        /// <inheritdoc />
        public override async Task<PublishConnectionTestResult> TestConnectionAsync(PublishTargetProfile profile, string token, CancellationToken ct)
        {
            var known = Secrets(token);
            try
            {
                var validation = PublishTargetValidator.ValidateProfile(profile);
                if (!validation.IsValid) return TestFail(PublishErrorKind.InvalidConfig, validation.Error!, known);
                var p = validation.Normalized!;
                if (string.IsNullOrWhiteSpace(token)) return TestFail(PublishErrorKind.MissingToken, $"Add a token for {p.Name} first.", known);
                token = token.Trim();
                known = KnownSecrets(p, token);

                using var message = CreateRequest(HttpMethod.Get, PageInfoUrl(p.BaseUrl!, p.PageId!), Headers(p, token));
                var response = await SendAsync(message, known, ct).ConfigureAwait(false);
                if (!response.Success) return TestFail(response.Kind, Describe(response, p), known);

                using var document = JsonDocument.Parse(response.Body);
                var title = GetString(document.RootElement, "title") ?? "(untitled)";
                var version = TryGet(document.RootElement, "version", JsonValueKind.Object, out var v) ? GetInt64(v, "number") : null;
                var versionText = version is long n ? $" (version {n.ToString(CultureInfo.InvariantCulture)})" : string.Empty;
                return new PublishConnectionTestResult(true, PublishErrorKind.None, Clean($"Connected to Confluence. Page \"{title}\"{versionText}.", known));
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return TestFail(PublishErrorKind.UnexpectedResponse, "Confluence returned an unexpected response.", known);
            }
            catch (Exception ex)
            {
                return TestFail(PublishErrorKind.UnexpectedResponse, $"The connection test failed: {ex.Message}", known);
            }
        }

        #endregion

        #region Publish

        /// <inheritdoc />
        public override async Task<PublishResult> PublishAsync(PublishRequest request, PublishFileState? state, string token, CancellationToken ct)
        {
            var known = Secrets(token);
            try
            {
                var prepared = Prepare(request, out var error);
                if (prepared == null) return Fail(PublishErrorKind.InvalidConfig, error!, known);
                var (profile, image, fileName, mediaType) = prepared.Value;
                if (string.IsNullOrWhiteSpace(token)) return Fail(PublishErrorKind.MissingToken, $"Add a token for {profile.Name} first.", known);
                token = token.Trim();
                known = KnownSecrets(profile, token);
                var baseUrl = profile.BaseUrl!;
                var pageId = profile.PageId!;

                // 1. Read the page.
                var page = await ReadPageAsync(profile, token, known, ct).ConfigureAwait(false);
                if (page.Failure != null) return page.Failure;

                // 2. Find the attachment, 3. upload (create or update data).
                var attachmentId = await FindAttachmentAsync(profile, token, fileName, known, ct).ConfigureAwait(false);
                if (attachmentId.Failure != null) return attachmentId.Failure;
                var uploaded = await UploadAsync(profile, token, fileName, mediaType, image, attachmentId.Id, known, ct).ConfigureAwait(false);
                if (uploaded.Failure != null) return uploaded.Failure;

                // 4. Replace/append the section and save version n+1 (a 409 re-reads and retries once).
                var section = BuildSection(request, profile, fileName);
                for (var attempt = 0; ; attempt++)
                {
                    var merged = ConfluenceStorageBuilder.ReplaceOrAppendSection(page.Storage, request.MarkerId, section);
                    if (!merged.Success) return Fail(PublishErrorKind.UnexpectedResponse, merged.Error!, known);

                    var newVersion = page.Version + 1;
                    var body = new JsonObject
                    {
                        ["id"] = pageId,
                        ["type"] = page.Type,
                        ["title"] = page.Title,
                        ["version"] = new JsonObject { ["number"] = newVersion, ["message"] = VersionMessage },
                        ["body"] = new JsonObject
                        {
                            ["storage"] = new JsonObject { ["value"] = merged.Storage, ["representation"] = "storage" },
                        },
                    };
                    using var put = CreateRequest(HttpMethod.Put, PutUrl(baseUrl, pageId), Headers(profile, token), JsonContent(body.ToJsonString(BodyOptions)));
                    var response = await SendAsync(put, known, ct).ConfigureAwait(false);
                    if (response.Success)
                    {
                        var remoteUrl = RemoteUrlFrom(response.Body, baseUrl, pageId) ?? page.RemoteUrl ?? ViewPageUrl(baseUrl, pageId);
                        return new PublishResult(true, PublishErrorKind.None,
                            Clean($"Published to page \"{page.Title}\" · v{newVersion.ToString(CultureInfo.InvariantCulture)}", known),
                            remoteUrl, uploaded.Id, newVersion, !merged.Replaced, null);
                    }
                    if (response.Kind == PublishErrorKind.Conflict && attempt == 0)
                    {
                        page = await ReadPageAsync(profile, token, known, ct).ConfigureAwait(false);
                        if (page.Failure != null) return page.Failure;
                        continue;
                    }
                    if (response.Kind == PublishErrorKind.Conflict)
                        return Fail(PublishErrorKind.Conflict, "The page changed while publishing (409). Retried once; try again.", known);
                    return Fail(response.Kind, Describe(response, profile), known, response.RetryAfter);
                }
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return Fail(PublishErrorKind.UnexpectedResponse, "Confluence returned an unexpected response.", known);
            }
            catch (Exception ex)
            {
                return Fail(PublishErrorKind.UnexpectedResponse, $"The publish failed: {ex.Message}", known);
            }
        }

        private sealed record PageInfo(int Version, string Title, string Type, string Storage, string? RemoteUrl, PublishResult? Failure);

        private async Task<PageInfo> ReadPageAsync(PublishTargetProfile profile, string token, IReadOnlyList<string> known, CancellationToken ct)
        {
            using var message = CreateRequest(HttpMethod.Get, PageUrl(profile.BaseUrl!, profile.PageId!), Headers(profile, token));
            var response = await SendAsync(message, known, ct).ConfigureAwait(false);
            if (!response.Success) return new PageInfo(0, string.Empty, "page", string.Empty, null, Fail(response.Kind, Describe(response, profile), known, response.RetryAfter));

            using var document = JsonDocument.Parse(response.Body);
            var root = document.RootElement;
            var version = TryGet(root, "version", JsonValueKind.Object, out var v) ? GetInt64(v, "number") : null;
            var title = GetString(root, "title");
            if (version is not long n || n < 0 || n >= int.MaxValue || title == null)
                return new PageInfo(0, string.Empty, "page", string.Empty, null, Fail(PublishErrorKind.UnexpectedResponse, "Confluence returned a page without a version or title.", known));
            var type = GetString(root, "type") is "blogpost" ? "blogpost" : "page";
            var storage = TryGet(root, "body", JsonValueKind.Object, out var body) && TryGet(body, "storage", JsonValueKind.Object, out var s)
                ? GetString(s, "value") ?? string.Empty
                : string.Empty;
            return new PageInfo((int)n, title, type, storage, RemoteUrlFrom(response.Body, profile.BaseUrl!, profile.PageId!), null);
        }

        private sealed record IdOutcome(string? Id, PublishResult? Failure);

        private async Task<IdOutcome> FindAttachmentAsync(PublishTargetProfile profile, string token, string fileName, IReadOnlyList<string> known, CancellationToken ct)
        {
            using var message = CreateRequest(HttpMethod.Get, AttachmentLookupUrl(profile.BaseUrl!, profile.PageId!, fileName), Headers(profile, token));
            var response = await SendAsync(message, known, ct).ConfigureAwait(false);
            if (!response.Success) return new IdOutcome(null, Fail(response.Kind, Describe(response, profile), known, response.RetryAfter));

            using var document = JsonDocument.Parse(response.Body);
            if (!TryGet(document.RootElement, "results", JsonValueKind.Array, out var results)) return new IdOutcome(null, null);
            foreach (var item in results.EnumerateArray())
            {
                var title = GetString(item, "title");
                if (title != null && !string.Equals(title, fileName, StringComparison.Ordinal)) continue;
                var id = GetIdString(item, "id");
                if (!string.IsNullOrWhiteSpace(id)) return new IdOutcome(id, null);
            }
            return new IdOutcome(null, null);
        }

        private async Task<IdOutcome> UploadAsync(PublishTargetProfile profile, string token, string fileName, string mediaType, byte[] image,
            string? existingId, IReadOnlyList<string> known, CancellationToken ct)
        {
            var url = existingId == null
                ? AttachmentCreateUrl(profile.BaseUrl!, profile.PageId!)
                : AttachmentDataUrl(profile.BaseUrl!, profile.PageId!, existingId);

            var content = new MultipartFormDataContent();
            var file = new ByteArrayContent(image);
            file.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            content.Add(file, "file", fileName);
            content.Add(new StringContent("true", Encoding.UTF8), "minorEdit");

            using var message = CreateRequest(HttpMethod.Post, url, Headers(profile, token, attachment: true), content);
            var response = await SendAsync(message, known, ct).ConfigureAwait(false);
            if (!response.Success) return new IdOutcome(null, Fail(response.Kind, Describe(response, profile), known, response.RetryAfter));

            string? id = null;
            if (!string.IsNullOrWhiteSpace(response.Body))
            {
                using var document = JsonDocument.Parse(response.Body);
                var root = document.RootElement;
                if (TryGet(root, "results", JsonValueKind.Array, out var results) && results.GetArrayLength() > 0) id = GetIdString(results[0], "id");
                id ??= GetIdString(root, "id");
            }
            return new IdOutcome(id ?? existingId, null);
        }

        #endregion

        #region Pull (v2.1)

        internal static string PullUrl(string baseUrl, string pageId) => $"{baseUrl}/rest/api/content/{pageId}?expand=body.storage,version";

        /// <inheritdoc />
        public async Task<WikiPullResult> PullAsync(PublishTargetProfile profile, string secret, PublishFileState? state, CancellationToken ct)
        {
            var known = Secrets(secret);
            WikiPullResult PullFail(PublishErrorKind kind, string message) =>
                new(false, kind, Clean(message, known), null, WikiFormat.ConfluenceStorage, null, null, null, null);
            try
            {
                var validation = PublishTargetValidator.ValidateProfile(profile);
                if (!validation.IsValid) return PullFail(PublishErrorKind.InvalidConfig, validation.Error!);
                var p = validation.Normalized!;
                if (p.Provider != _kind) return PullFail(PublishErrorKind.InvalidConfig, "The target doesn't match this publisher.");
                if (string.IsNullOrWhiteSpace(secret)) return PullFail(PublishErrorKind.MissingToken, $"Add a token for {p.Name} first.");
                secret = secret.Trim();
                known = KnownSecrets(p, secret);

                using var message = CreateRequest(HttpMethod.Get, PullUrl(p.BaseUrl!, p.PageId!), Headers(p, secret));
                var response = await SendAsync(message, known, ct).ConfigureAwait(false);
                if (!response.Success) return PullFail(response.Kind, Describe(response, p));

                using var document = JsonDocument.Parse(response.Body);
                var root = document.RootElement;
                var storage = TryGet(root, "body", JsonValueKind.Object, out var body) && TryGet(body, "storage", JsonValueKind.Object, out var s)
                    ? GetString(s, "value") ?? string.Empty
                    : string.Empty;
                int? version = null;
                DateTimeOffset? when = null;
                string? by = null;
                if (TryGet(root, "version", JsonValueKind.Object, out var v))
                {
                    if (GetInt64(v, "number") is long n && n >= 0 && n < int.MaxValue) version = (int)n;
                    if (DateTimeOffset.TryParse(GetString(v, "when"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)) when = parsed.ToUniversalTime();
                    if (TryGet(v, "by", JsonValueKind.Object, out var author)) by = GetString(author, "displayName");
                }
                return new WikiPullResult(true, PublishErrorKind.None, Clean($"Read page {p.PageId}" + (version is int vv ? $" (version {vv.ToString(CultureInfo.InvariantCulture)})" : string.Empty) + ".", known),
                    storage, WikiFormat.ConfluenceStorage, version, p.PageId, when, by == null ? null : Clean(by, known));
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return PullFail(PublishErrorKind.UnexpectedResponse, "Confluence returned an unexpected response.");
            }
            catch (Exception ex)
            {
                return PullFail(PublishErrorKind.UnexpectedResponse, $"The pull failed: {ex.Message}");
            }
        }

        #endregion

        #region Shared

        // Validates the request and picks the image bytes. Null + error when the request can't be published.
        private (PublishTargetProfile Profile, byte[] Image, string FileName, string MediaType)? Prepare(PublishRequest? request, out string? error)
        {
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
            if (profile.Provider != _kind)
            {
                error = "The target doesn't match this publisher.";
                return null;
            }
            if (!PublishTargetValidator.IsValidMarkerId(request.MarkerId))
            {
                error = "The sync marker id is invalid.";
                return null;
            }
            error = PublishTargetValidator.ValidateSource(request.MermaidSource);
            if (error != null) return null;

            var png = profile.AttachmentFormat == PublishAttachmentFormat.Png;
            var image = png
                ? request.RenderedPng
                : (string.IsNullOrWhiteSpace(request.RenderedSvg) ? null : Encoding.UTF8.GetBytes(request.RenderedSvg));
            if (image == null || image.Length == 0)
            {
                error = png
                    ? "The PNG image isn't available yet; wait for the preview to render and try again."
                    : "The SVG image isn't available yet; wait for the preview to render and try again.";
                return null;
            }
            if (image.Length > PublishTargetValidator.MaxSvgBytes)
            {
                error = "The diagram image is larger than 5 MB.";
                return null;
            }
            return (profile, image, ConfluenceStorageBuilder.AttachmentFileName(request.MarkerId, png), png ? "image/png" : "image/svg+xml");
        }

        private static string BuildSection(PublishRequest request, PublishTargetProfile profile, string fileName) =>
            profile.RoundTripMetadata
                // v2.1: the round-trip header is the first line of the code macro (the source is always included)
                ? ConfluenceStorageBuilder.BuildSection(request.MarkerId, request.DiagramTitle, fileName, WikiPublishRoundTrip.ComposeSource(request), true,
                    request.AppVersion, request.NowUtc, request.ContentHash)
                : ConfluenceStorageBuilder.BuildSection(request.MarkerId, request.DiagramTitle, fileName, request.MermaidSource, profile.IncludeSource,
                    request.AppVersion, request.NowUtc, request.ContentHash);

        private string Describe(PublishHttpResponse response, PublishTargetProfile profile) => response.Kind switch
        {
            PublishErrorKind.Unauthorized => _kind == PublishProviderKind.ConfluenceCloud
                ? "Confluence rejected the token (401). Check the e-mail and API token."
                : "Confluence rejected the token (401). Check the personal access token.",
            PublishErrorKind.Forbidden => $"Confluence denied access to page {profile.PageId} (403). Check the page permissions.",
            PublishErrorKind.NotFound => $"Confluence: page {profile.PageId} not found, or the token can't see it (404).",
            PublishErrorKind.PayloadTooLarge => "The diagram is too large for Confluence (413).",
            _ => response.Message,
        };

        // _links.base + _links.webui (https only), Server/DC → viewpage.action.
        private string? RemoteUrlFrom(string? body, string baseUrl, string pageId)
        {
            if (_kind == PublishProviderKind.ConfluenceServer) return ViewPageUrl(baseUrl, pageId);
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                using var document = JsonDocument.Parse(body);
                if (!TryGet(document.RootElement, "_links", JsonValueKind.Object, out var links)) return null;
                var linkBase = GetString(links, "base") ?? baseUrl;
                var webui = GetString(links, "webui");
                if (string.IsNullOrWhiteSpace(webui) || !webui.StartsWith("/", StringComparison.Ordinal)) return null;
                var combined = linkBase.TrimEnd('/') + webui;
                return Uri.TryCreate(combined, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? combined : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        #endregion
    }
}
