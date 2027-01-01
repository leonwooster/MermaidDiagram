using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// GitHub pull-request comment publisher (spec §3.4.4, REST <c>2022-11-28</c>). Upserts one issue
    /// comment per diagram, found by its hidden <c>&lt;!-- mermaid-diagram-sync:{id} --&gt;</c> marker: the
    /// stored comment id is tried first (verified by marker and PR), otherwise up to 10 pages of 100
    /// comments are searched; found → PATCH, else POST. Never throws from the async methods.
    /// </summary>
    internal sealed class GitHubPrPublishClient : PublishHttpClientBase
    {
        public const string ApiVersionHeader = "X-GitHub-Api-Version";
        public const string ApiVersion = "2022-11-28";
        public const string MarkerText = "mermaid-diagram-sync:";
        public const int PageSize = 100;
        public const int MaxPages = 10;

        public GitHubPrPublishClient(HttpMessageHandler handler, TimeSpan? timeout = null)
            : base(handler, timeout)
        {
        }

        public override PublishProviderKind Kind => PublishProviderKind.GitHubPullRequest;

        protected override string ProviderName => "GitHub";

        #region URLs and headers

        internal static string ListUrl(string api, string repository, int pr, int page) =>
            $"{api}/repos/{repository}/issues/{pr.ToString(CultureInfo.InvariantCulture)}/comments?per_page={PageSize}&page={page.ToString(CultureInfo.InvariantCulture)}";

        internal static string CommentUrl(string api, string repository, string commentId) =>
            $"{api}/repos/{repository}/issues/comments/{Uri.EscapeDataString(commentId)}";

        internal static string CreateUrl(string api, string repository, int pr) =>
            $"{api}/repos/{repository}/issues/{pr.ToString(CultureInfo.InvariantCulture)}/comments";

        internal static string PullUrl(string api, string repository, int pr) =>
            $"{api}/repos/{repository}/pulls/{pr.ToString(CultureInfo.InvariantCulture)}";

        private static List<KeyValuePair<string, string>> Headers(string? token) => new()
        {
            new("Accept", "application/vnd.github+json"),
            new(ApiVersionHeader, ApiVersion),
            new("Authorization", token == null ? RedactedHeaderValue : "Bearer " + token),
            new("User-Agent", UserAgent),
        };

        #endregion

        /// <inheritdoc />
        public override PublishDryRun BuildDryRun(PublishRequest request, PublishFileState? state)
        {
            try
            {
                var prepared = Prepare(request, out var error);
                if (prepared == null) return InvalidDryRun(error!);
                var (profile, body) = prepared.Value;
                var api = profile.BaseUrl!;
                var repo = profile.Repository!;
                var pr = profile.PullRequestNumber!.Value;
                var headers = Headers(null);
                var json = BodyJson(body);

                var calls = new List<PublishPlannedCall>();
                string summary;
                var stored = StoredCommentId(state);
                if (stored != null)
                {
                    calls.Add(Planned("GET", CommentUrl(api, repo, stored), headers, null, $"Read comment {stored} (stored) and verify its marker"));
                    calls.Add(Planned("PATCH", CommentUrl(api, repo, stored), headers, json, $"PATCH comment {stored} (stored)"));
                    summary = $"Will update comment {stored} on PR #{pr} in {repo}.";
                }
                else
                {
                    calls.Add(Planned("GET", ListUrl(api, repo, pr, 1), headers, null,
                        $"List comments (up to {MaxPages} pages of {PageSize}) to find marker {request.MarkerId}"));
                    calls.Add(Planned("POST", CreateUrl(api, repo, pr), headers, json, "Create the comment (or PATCH the existing comment if the marker is found)"));
                    summary = $"Will post a comment on PR #{pr} in {repo} (or update the one carrying marker {request.MarkerId}).";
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
                if (p.Provider != PublishProviderKind.GitHubPullRequest) return TestFail(PublishErrorKind.InvalidConfig, "The target doesn't match this publisher.", known);
                if (string.IsNullOrWhiteSpace(token)) return TestFail(PublishErrorKind.MissingToken, $"Add a token for {p.Name} first.", known);
                token = token.Trim();
                known = Secrets(token);

                var pr = p.PullRequestNumber!.Value;
                using var message = CreateRequest(HttpMethod.Get, PullUrl(p.BaseUrl!, p.Repository!, pr), Headers(token));
                var response = await SendAsync(message, known, ct).ConfigureAwait(false);
                if (!response.Success) return TestFail(response.Kind, Describe(response, p), known);

                using var document = JsonDocument.Parse(response.Body);
                var title = GetString(document.RootElement, "title") ?? "(untitled)";
                var stateText = GetString(document.RootElement, "state") ?? "unknown";
                return new PublishConnectionTestResult(true, PublishErrorKind.None,
                    Clean($"Connected to GitHub. PR #{pr} \"{title}\" ({stateText}).", known));
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return TestFail(PublishErrorKind.UnexpectedResponse, "GitHub returned an unexpected response.", known);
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
                var prepared = Prepare(request, out var error);
                if (prepared == null) return Fail(PublishErrorKind.InvalidConfig, error!, known);
                var (profile, body) = prepared.Value;
                if (string.IsNullOrWhiteSpace(token)) return Fail(PublishErrorKind.MissingToken, $"Add a token for {profile.Name} first.", known);
                token = token.Trim();
                known = Secrets(token);
                var api = profile.BaseUrl!;
                var repo = profile.Repository!;
                var pr = profile.PullRequestNumber!.Value;
                var marker = GitHubCommentBuilder.Marker(request.MarkerId);

                // 1. Find the existing comment: the stored id first (verified), then the paged list.
                string? commentId = null;
                var stored = StoredCommentId(state);
                if (stored != null)
                {
                    using var get = CreateRequest(HttpMethod.Get, CommentUrl(api, repo, stored), Headers(token));
                    var response = await SendAsync(get, known, ct).ConfigureAwait(false);
                    if (response.Success)
                    {
                        using var document = JsonDocument.Parse(response.Body);
                        if (IsOurComment(document.RootElement, marker, pr)) commentId = stored;
                    }
                    else if (response.Kind != PublishErrorKind.NotFound)
                    {
                        return Fail(response.Kind, Describe(response, profile), known, response.RetryAfter);
                    }
                }

                if (commentId == null)
                {
                    for (var page = 1; page <= MaxPages && commentId == null; page++)
                    {
                        using var list = CreateRequest(HttpMethod.Get, ListUrl(api, repo, pr, page), Headers(token));
                        var response = await SendAsync(list, known, ct).ConfigureAwait(false);
                        if (!response.Success) return Fail(response.Kind, Describe(response, profile), known, response.RetryAfter);

                        using var document = JsonDocument.Parse(response.Body);
                        var root = document.RootElement;
                        if (root.ValueKind != JsonValueKind.Array)
                            return Fail(PublishErrorKind.UnexpectedResponse, "GitHub returned an unexpected comment list.", known);
                        foreach (var item in root.EnumerateArray())
                        {
                            var text = GetString(item, "body");
                            var id = GetIdString(item, "id");
                            if (text != null && id != null && text.Contains(marker, StringComparison.Ordinal))
                            {
                                commentId = id;
                                break;
                            }
                        }
                        if (root.GetArrayLength() < PageSize) break;
                    }
                }

                // 2. PATCH or POST.
                var created = commentId == null;
                var url = created ? CreateUrl(api, repo, pr) : CommentUrl(api, repo, commentId!);
                using var send = CreateRequest(created ? HttpMethod.Post : HttpMethod.Patch, url, Headers(token), JsonContent(BodyJson(body)));
                var result = await SendAsync(send, known, ct).ConfigureAwait(false);
                if (!result.Success) return Fail(result.Kind, Describe(result, profile), known, result.RetryAfter);

                using var saved = JsonDocument.Parse(result.Body);
                var savedId = GetIdString(saved.RootElement, "id") ?? commentId;
                var htmlUrl = GetString(saved.RootElement, "html_url");
                if (htmlUrl != null && !(Uri.TryCreate(htmlUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)) htmlUrl = null;
                var verb = created ? "Posted a comment on" : "Updated the comment on";
                return new PublishResult(true, PublishErrorKind.None, Clean($"{verb} PR #{pr} in {repo}.", known), htmlUrl, savedId, null, created, null);
            }
            catch (Exception ex) when (IsShapeException(ex))
            {
                return Fail(PublishErrorKind.UnexpectedResponse, "GitHub returned an unexpected response.", known);
            }
            catch (Exception ex)
            {
                return Fail(PublishErrorKind.UnexpectedResponse, $"The publish failed: {ex.Message}", known);
            }
        }

        #region Shared

        private static string BodyJson(string body) => new JsonObject { ["body"] = body }.ToJsonString(BodyOptions);

        // The stored comment id when it looks like a GitHub id (digits).
        private static string? StoredCommentId(PublishFileState? state)
        {
            var id = state?.RemoteObjectId?.Trim();
            return !string.IsNullOrEmpty(id) && id.Length <= 20 && id.All(char.IsAsciiDigit) ? id : null;
        }

        // The comment carries our marker and (when GitHub says so) belongs to the configured PR.
        private static bool IsOurComment(JsonElement comment, string marker, int pr)
        {
            var text = GetString(comment, "body");
            if (text == null || !text.Contains(marker, StringComparison.Ordinal)) return false;
            var issueUrl = GetString(comment, "issue_url");
            return issueUrl == null || issueUrl.EndsWith("/issues/" + pr.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        private static (PublishTargetProfile Profile, string Body)? Prepare(PublishRequest? request, out string? error)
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
            if (profile.Provider != PublishProviderKind.GitHubPullRequest)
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

            var body = GitHubCommentBuilder.Build(request with { Profile = profile });
            if (body.Length > GitHubCommentBuilder.MaxBodyChars)
            {
                error = "The comment would be longer than GitHub's 65,536-character limit.";
                return null;
            }
            return (profile, body);
        }

        private static string Describe(PublishHttpResponse response, PublishTargetProfile profile) => response.Kind switch
        {
            PublishErrorKind.Unauthorized => "GitHub rejected the token (401). Check that it is valid and hasn't expired.",
            PublishErrorKind.Forbidden => $"GitHub denied access to {profile.Repository} (403). The token needs write access to pull requests/issues."
                                          + (string.IsNullOrWhiteSpace(response.Detail) ? string.Empty : " " + response.Detail),
            PublishErrorKind.NotFound => $"GitHub: PR #{profile.PullRequestNumber} not found in {profile.Repository} (404).",
            PublishErrorKind.PayloadTooLarge => "The comment is too large for GitHub (413).",
            _ => response.Message,
        };

        #endregion
    }
}
