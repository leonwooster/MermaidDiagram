using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    /// v2.1 Jira Cloud publisher and wiki pull client (spec §5.6, REST v3). Basic <c>email:token</c> auth.
    /// Target <see cref="JiraPublishTarget.Comment"/> POSTs an ADF comment and later PUTs it by its stored id;
    /// <see cref="JiraPublishTarget.DescriptionSection"/> reads the description, replaces or appends the diagram
    /// section by diagram id (<see cref="JiraAdfRoundTripAdapter"/>) and PUTs the issue. The rendered PNG is
    /// attached as <c>mdd-{id}.png</c> (multipart, <c>X-Atlassian-Token: no-check</c>), replacing the previous
    /// attachment with that name. A 409/412 is retried once. Never throws from the async methods.
    /// </summary>
    internal sealed class JiraPublishClient : PublishHttpClientBase, IWikiPullClient
    {
        public const string AtlassianTokenHeader = "X-Atlassian-Token";

        private static readonly JiraAdfRoundTripAdapter Adapter = new();

        public JiraPublishClient(HttpMessageHandler handler, TimeSpan? timeout = null)
            : base(handler, timeout)
        {
        }

        public override PublishProviderKind Kind => PublishProviderKind.JiraCloud;

        protected override string ProviderName => "Jira";

        #region URLs and headers

        internal static string IssueUrl(string baseUrl, string key, string fields) =>
            $"{baseUrl}/rest/api/3/issue/{Uri.EscapeDataString(key)}?fields={fields}";

        internal static string IssuePutUrl(string baseUrl, string key) => $"{baseUrl}/rest/api/3/issue/{Uri.EscapeDataString(key)}";

        internal static string CommentsUrl(string baseUrl, string key) => $"{baseUrl}/rest/api/3/issue/{Uri.EscapeDataString(key)}/comment";

        internal static string CommentUrl(string baseUrl, string key, string commentId) =>
            $"{baseUrl}/rest/api/3/issue/{Uri.EscapeDataString(key)}/comment/{Uri.EscapeDataString(commentId)}";

        internal static string AttachmentsUrl(string baseUrl, string key) => $"{baseUrl}/rest/api/3/issue/{Uri.EscapeDataString(key)}/attachments";

        internal static string AttachmentUrl(string baseUrl, string attachmentId) => $"{baseUrl}/rest/api/3/attachment/{Uri.EscapeDataString(attachmentId)}";

        internal static string BrowseUrl(string baseUrl, string key, string? commentId = null) =>
            $"{baseUrl}/browse/{Uri.EscapeDataString(key)}" + (commentId == null ? string.Empty : "?focusedCommentId=" + Uri.EscapeDataString(commentId));

        private static string BasicCredential(string? email, string token) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes((email ?? string.Empty).Trim() + ":" + token));

        private static List<KeyValuePair<string, string>> Headers(PublishTargetProfile profile, string? token, bool attachment = false)
        {
            var headers = new List<KeyValuePair<string, string>>
            {
                new("Accept", "application/json"),
                new("Authorization", token == null ? RedactedHeaderValue : "Basic " + BasicCredential(profile.Email, token)),
                new("User-Agent", UserAgent),
            };
            if (attachment) headers.Add(new(AtlassianTokenHeader, "no-check"));
            return headers;
        }

        private static string[] KnownSecrets(PublishTargetProfile profile, string token)
        {
            var email = (profile.Email ?? string.Empty).Trim();
            return Secrets(token, BasicCredential(email, token), email + ":" + token);
        }

        private static bool IsNumericId(string? id) => !string.IsNullOrEmpty(id) && id.Length <= 20 && id.All(char.IsAsciiDigit);

        #endregion

        #region Payload

        private sealed record Prepared(PublishTargetProfile Profile, WikiDiagramPayload Payload, WikiSerializeOptions Options, string? FileName);

        private static Prepared? Prepare(PublishRequest? request, out string? error)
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
            if (profile.Provider != PublishProviderKind.JiraCloud)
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
            if (request.RenderedPng is { Length: > PublishTargetValidator.MaxSvgBytes })
            {
                error = "The diagram image is larger than 5 MB.";
                return null;
            }

            var payload = WikiPublishRoundTrip.PayloadFor(request) with { Svg = null };
            var hasPng = request.RenderedPng is { Length: > 0 };
            var fileName = hasPng ? "mdd-" + payload.DiagramId + ".png" : null;
            var options = new WikiSerializeOptions(IncludeImageReference: hasPng, ImageFileName: fileName) { IncludeHeader = profile.RoundTripMetadata };
            return new Prepared(profile, payload, options, fileName);
        }

        /// <summary>The ADF document for a comment target (round-trip header only when the profile opts in).</summary>
        internal static string BuildCommentAdf(PublishRequest request)
        {
            var prepared = Prepare(request, out var error) ?? throw new InvalidOperationException(error);
            return Adapter.Serialize(prepared.Payload, prepared.Options);
        }

        private static string CommentBody(string adf) => new JsonObject { ["body"] = JsonNode.Parse(adf) }.ToJsonString(BodyOptions);

        private static string DescriptionBody(string adf) =>
            new JsonObject { ["fields"] = new JsonObject { ["description"] = JsonNode.Parse(adf) } }.ToJsonString(BodyOptions);

        #endregion

        #region Dry run

        /// <inheritdoc />
        public override PublishDryRun BuildDryRun(PublishRequest request, PublishFileState? state)
        {
            try
            {
                var prepared = Prepare(request, out var error);
                if (prepared == null) return InvalidDryRun(error!);
                var (profile, payload, options, fileName) = prepared;
                var baseUrl = profile.BaseUrl!;
                var key = profile.IssueKey!;
                var adf = Adapter.Serialize(payload, options);
                var calls = new List<PublishPlannedCall>();
                if (fileName != null)
                {
                    calls.Add(Planned("GET", IssueUrl(baseUrl, key, "attachment"), Headers(profile, null), null, $"Look for the attachment {fileName}"));
                    calls.Add(new PublishPlannedCall("POST", AttachmentsUrl(baseUrl, key), RedactHeaders(Headers(profile, null, attachment: true)),
                        $"multipart/form-data: file={fileName} (image/png, {FormatSize(request.RenderedPng!.Length)})", request.RenderedPng!.Length,
                        $"Attach {fileName}, replacing the previous copy"));
                }

                string summary;
                if (profile.JiraTarget == JiraPublishTarget.DescriptionSection)
                {
                    calls.Add(Planned("GET", IssueUrl(baseUrl, key, "description"), Headers(profile, null), null, "Read the issue description"));
                    calls.Add(Planned("PUT", IssuePutUrl(baseUrl, key), Headers(profile, null), DescriptionBody(adf), $"Replace or append the diagram section {payload.DiagramId}"));
                    summary = $"Will update the diagram section in the description of {key}.";
                }
                else if (IsNumericId(state?.RemoteObjectId))
                {
                    calls.Add(Planned("PUT", CommentUrl(baseUrl, key, state!.RemoteObjectId!), Headers(profile, null), CommentBody(adf), $"Update comment {state.RemoteObjectId}"));
                    summary = $"Will update the existing comment on {key}.";
                }
                else
                {
                    calls.Add(Planned("POST", CommentsUrl(baseUrl, key), Headers(profile, null), CommentBody(adf), "Add a comment with the diagram"));
                    summary = $"Will add a new comment to {key}.";
                }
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

                using var message = CreateRequest(HttpMethod.Get, IssueUrl(p.BaseUrl!, p.IssueKey!, "summary"), Headers(p, token));
                var response = await SendAsync(message, known, ct).ConfigureAwait(false);
                if (!response.Success) return TestFail(response.Kind, Describe(response, p), known);

                using var document = JsonDocument.Parse(response.Body);
                var summary = TryGet(document.RootElement, "fields", JsonValueKind.Object, out var fields) ? GetString(fields, "summary") : null;
                return new PublishConnectionTestResult(true, PublishErrorKind.None, Clean($"Connected to Jira. Issue {p.IssueKey} \"{summary ?? "(no summary)"}\".", known));
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return TestFail(PublishErrorKind.UnexpectedResponse, "Jira returned an unexpected response.", known);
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
                var (profile, payload, options, fileName) = prepared;
                if (string.IsNullOrWhiteSpace(token)) return Fail(PublishErrorKind.MissingToken, $"Add a token for {profile.Name} first.", known);
                token = token.Trim();
                known = KnownSecrets(profile, token);
                var baseUrl = profile.BaseUrl!;
                var key = profile.IssueKey!;

                // 1. Attachment (optional): replace the previous mdd-{id}.png
                if (fileName != null)
                {
                    var attached = await ReplaceAttachmentAsync(profile, token, fileName, request.RenderedPng!, known, ct).ConfigureAwait(false);
                    if (attached != null) return attached;
                }

                // 2. The diagram itself
                return profile.JiraTarget == JiraPublishTarget.DescriptionSection
                    ? await PublishDescriptionAsync(profile, token, payload, options, known, ct).ConfigureAwait(false)
                    : await PublishCommentAsync(profile, token, Adapter.Serialize(payload, options), state, known, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return Fail(PublishErrorKind.UnexpectedResponse, "Jira returned an unexpected response.", known);
            }
            catch (Exception ex)
            {
                return Fail(PublishErrorKind.UnexpectedResponse, $"The publish failed: {ex.Message}", known);
            }
        }

        private static bool IsRetryable(PublishHttpResponse response) => response.Kind == PublishErrorKind.Conflict || response.Status == 412;

        private async Task<PublishResult> PublishCommentAsync(PublishTargetProfile profile, string token, string adf, PublishFileState? state,
            IReadOnlyList<string> known, CancellationToken ct)
        {
            var baseUrl = profile.BaseUrl!;
            var key = profile.IssueKey!;
            var stored = IsNumericId(state?.RemoteObjectId) ? state!.RemoteObjectId : null;
            for (var attempt = 0; ; attempt++)
            {
                var update = stored != null;
                using var message = update
                    ? CreateRequest(HttpMethod.Put, CommentUrl(baseUrl, key, stored!), Headers(profile, token), JsonContent(CommentBody(adf)))
                    : CreateRequest(HttpMethod.Post, CommentsUrl(baseUrl, key), Headers(profile, token), JsonContent(CommentBody(adf)));
                var response = await SendAsync(message, known, ct).ConfigureAwait(false);
                if (response.Success)
                {
                    string? id = null;
                    if (!string.IsNullOrWhiteSpace(response.Body))
                    {
                        using var document = JsonDocument.Parse(response.Body);
                        id = GetIdString(document.RootElement, "id");
                    }
                    id ??= stored;
                    return new PublishResult(true, PublishErrorKind.None,
                        Clean(update ? $"Updated the comment on {key}." : $"Added a comment to {key}.", known),
                        BrowseUrl(baseUrl, key, id), id, null, !update, null);
                }
                if (update && response.Kind == PublishErrorKind.NotFound && attempt == 0)
                {
                    stored = null; // the comment was deleted: add a new one
                    continue;
                }
                if (IsRetryable(response) && attempt == 0) continue;
                if (IsRetryable(response)) return Fail(PublishErrorKind.Conflict, "The issue changed while publishing. Retried once; try again.", known);
                return Fail(response.Kind, Describe(response, profile), known, response.RetryAfter);
            }
        }

        private async Task<PublishResult> PublishDescriptionAsync(PublishTargetProfile profile, string token, WikiDiagramPayload payload, WikiSerializeOptions options,
            IReadOnlyList<string> known, CancellationToken ct)
        {
            var baseUrl = profile.BaseUrl!;
            var key = profile.IssueKey!;
            for (var attempt = 0; ; attempt++)
            {
                var read = await ReadDescriptionAsync(profile, token, known, ct).ConfigureAwait(false);
                if (read.Failure != null) return read.Failure;

                string merged;
                bool replaced;
                try
                {
                    var before = Adapter.Extract(read.Adf ?? string.Empty);
                    replaced = before.Any(b => b.Header != null && string.Equals(b.Header.DiagramId, payload.DiagramId, StringComparison.Ordinal));
                    merged = Adapter.ReplaceOrAppend(read.Adf ?? string.Empty, payload, options);
                }
                catch (WikiRoundTripException ex)
                {
                    return Fail(PublishErrorKind.UnexpectedResponse, ex.Message, known);
                }

                using var put = CreateRequest(HttpMethod.Put, IssuePutUrl(baseUrl, key), Headers(profile, token), JsonContent(DescriptionBody(merged)));
                var response = await SendAsync(put, known, ct).ConfigureAwait(false);
                if (response.Success)
                {
                    return new PublishResult(true, PublishErrorKind.None,
                        Clean(replaced ? $"Updated the diagram section in {key}." : $"Added the diagram section to {key}.", known),
                        BrowseUrl(baseUrl, key), null, null, !replaced, null);
                }
                if (IsRetryable(response) && attempt == 0) continue;
                if (IsRetryable(response)) return Fail(PublishErrorKind.Conflict, "The issue changed while publishing. Retried once; try again.", known);
                return Fail(response.Kind, Describe(response, profile), known, response.RetryAfter);
            }
        }

        private sealed record DescriptionRead(string? Adf, DateTimeOffset? Updated, PublishResult? Failure);

        private async Task<DescriptionRead> ReadDescriptionAsync(PublishTargetProfile profile, string token, IReadOnlyList<string> known, CancellationToken ct)
        {
            using var message = CreateRequest(HttpMethod.Get, IssueUrl(profile.BaseUrl!, profile.IssueKey!, "description,updated"), Headers(profile, token));
            var response = await SendAsync(message, known, ct).ConfigureAwait(false);
            if (!response.Success) return new DescriptionRead(null, null, Fail(response.Kind, Describe(response, profile), known, response.RetryAfter));
            using var document = JsonDocument.Parse(response.Body);
            if (!TryGet(document.RootElement, "fields", JsonValueKind.Object, out var fields))
                return new DescriptionRead(null, null, Fail(PublishErrorKind.UnexpectedResponse, "Jira returned an issue without fields.", known));
            var adf = fields.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.Object ? description.GetRawText() : null;
            DateTimeOffset? updated = DateTimeOffset.TryParse(GetString(fields, "updated"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var u)
                ? u.ToUniversalTime()
                : null;
            return new DescriptionRead(adf, updated, null);
        }

        private async Task<PublishResult?> ReplaceAttachmentAsync(PublishTargetProfile profile, string token, string fileName, byte[] png,
            IReadOnlyList<string> known, CancellationToken ct)
        {
            var baseUrl = profile.BaseUrl!;
            var key = profile.IssueKey!;
            using (var lookup = CreateRequest(HttpMethod.Get, IssueUrl(baseUrl, key, "attachment"), Headers(profile, token)))
            {
                var response = await SendAsync(lookup, known, ct).ConfigureAwait(false);
                if (!response.Success) return Fail(response.Kind, Describe(response, profile), known, response.RetryAfter);
                using var document = JsonDocument.Parse(response.Body);
                if (TryGet(document.RootElement, "fields", JsonValueKind.Object, out var fields) && TryGet(fields, "attachment", JsonValueKind.Array, out var attachments))
                {
                    foreach (var item in attachments.EnumerateArray())
                    {
                        if (!string.Equals(GetString(item, "filename"), fileName, StringComparison.Ordinal)) continue;
                        var id = GetIdString(item, "id");
                        if (!IsNumericId(id)) continue;
                        using var delete = CreateRequest(HttpMethod.Delete, AttachmentUrl(baseUrl, id!), Headers(profile, token));
                        var deleted = await SendAsync(delete, known, ct).ConfigureAwait(false);
                        if (!deleted.Success && deleted.Kind != PublishErrorKind.NotFound)
                            return Fail(deleted.Kind, Describe(deleted, profile), known, deleted.RetryAfter);
                    }
                }
            }

            var content = new MultipartFormDataContent();
            var file = new ByteArrayContent(png);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            content.Add(file, "file", fileName);
            using var upload = CreateRequest(HttpMethod.Post, AttachmentsUrl(baseUrl, key), Headers(profile, token, attachment: true), content);
            var uploaded = await SendAsync(upload, known, ct).ConfigureAwait(false);
            return uploaded.Success ? null : Fail(uploaded.Kind, Describe(uploaded, profile), known, uploaded.RetryAfter);
        }

        #endregion

        #region Pull

        /// <inheritdoc />
        public async Task<WikiPullResult> PullAsync(PublishTargetProfile profile, string secret, PublishFileState? state, CancellationToken ct)
        {
            var known = Secrets(secret);
            WikiPullResult PullFail(PublishErrorKind kind, string message) =>
                new(false, kind, Clean(message, known), null, WikiFormat.JiraAdf, null, null, null, null);
            try
            {
                var validation = PublishTargetValidator.ValidateProfile(profile);
                if (!validation.IsValid) return PullFail(PublishErrorKind.InvalidConfig, validation.Error!);
                var p = validation.Normalized!;
                if (p.Provider != PublishProviderKind.JiraCloud) return PullFail(PublishErrorKind.InvalidConfig, "The target doesn't match this publisher.");
                if (string.IsNullOrWhiteSpace(secret)) return PullFail(PublishErrorKind.MissingToken, $"Add a token for {p.Name} first.");
                secret = secret.Trim();
                known = KnownSecrets(p, secret);

                if (p.JiraTarget == JiraPublishTarget.DescriptionSection)
                {
                    var read = await ReadDescriptionAsync(p, secret, known, ct).ConfigureAwait(false);
                    if (read.Failure != null) return PullFail(read.Failure.ErrorKind, read.Failure.Message);
                    return new WikiPullResult(true, PublishErrorKind.None, $"Read the description of {p.IssueKey}.", read.Adf, WikiFormat.JiraAdf,
                        null, null, read.Updated, null);
                }

                var commentId = IsNumericId(state?.RemoteObjectId) ? state!.RemoteObjectId : null;
                if (commentId == null)
                {
                    return new WikiPullResult(true, PublishErrorKind.None, $"Nothing has been published to {p.IssueKey} yet.", null, WikiFormat.JiraAdf,
                        null, null, null, null);
                }
                using var message = CreateRequest(HttpMethod.Get, CommentUrl(p.BaseUrl!, p.IssueKey!, commentId), Headers(p, secret));
                var response = await SendAsync(message, known, ct).ConfigureAwait(false);
                if (response.Kind == PublishErrorKind.NotFound)
                {
                    return new WikiPullResult(true, PublishErrorKind.None, $"The comment on {p.IssueKey} was deleted.", null, WikiFormat.JiraAdf,
                        null, null, null, null);
                }
                if (!response.Success) return PullFail(response.Kind, Describe(response, p));

                using var document = JsonDocument.Parse(response.Body);
                var root = document.RootElement;
                var adf = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object ? body.GetRawText() : null;
                DateTimeOffset? updated = DateTimeOffset.TryParse(GetString(root, "updated"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var u)
                    ? u.ToUniversalTime()
                    : null;
                var by = TryGet(root, "updateAuthor", JsonValueKind.Object, out var author) ? GetString(author, "displayName") : null;
                return new WikiPullResult(true, PublishErrorKind.None, $"Read the comment on {p.IssueKey}.", adf, WikiFormat.JiraAdf,
                    null, commentId, updated, by == null ? null : Clean(by, known));
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return PullFail(PublishErrorKind.UnexpectedResponse, "Jira returned an unexpected response.");
            }
            catch (Exception ex)
            {
                return PullFail(PublishErrorKind.UnexpectedResponse, $"The pull failed: {ex.Message}");
            }
        }

        #endregion

        private static string Describe(PublishHttpResponse response, PublishTargetProfile profile) => response.Kind switch
        {
            PublishErrorKind.Unauthorized => "Jira rejected the token (401). Check the e-mail and API token.",
            PublishErrorKind.Forbidden => $"Jira denied access to {profile.IssueKey} (403). Check the project permissions.",
            PublishErrorKind.NotFound => $"Jira: issue {profile.IssueKey} not found, or the token can't see it (404).",
            PublishErrorKind.PayloadTooLarge => "The diagram is too large for Jira (413).",
            _ => response.Message,
        };
    }
}
