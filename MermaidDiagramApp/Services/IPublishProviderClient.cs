using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One publish provider (Confluence, GitHub PR comments, Notion; spec §3.4.4). Implementations never
    /// throw from the async methods, never put the token in a URL, message or log, and
    /// <see cref="BuildDryRun"/> is pure (no network, no token).
    /// </summary>
    public interface IPublishProviderClient
    {
        PublishProviderKind Kind { get; }

        /// <summary>The ordered calls a publish would make given the stored state. Pure: no network, no token.</summary>
        PublishDryRun BuildDryRun(PublishRequest request, PublishFileState? state);

        /// <summary>A read-only call that checks the target and token (reports the page / PR title).</summary>
        Task<PublishConnectionTestResult> TestConnectionAsync(PublishTargetProfile profile, string token, CancellationToken ct);

        /// <summary>Creates or updates the synced diagram on the target.</summary>
        Task<PublishResult> PublishAsync(PublishRequest request, PublishFileState? state, string token, CancellationToken ct);
    }

    /// <summary>Creates provider clients over an injectable <see cref="HttpMessageHandler"/>.</summary>
    public static class PublishProviderClientFactory
    {
        /// <summary>
        /// A client for <paramref name="kind"/> (both Confluence kinds share one client class). The handler
        /// is never disposed by the client. <paramref name="timeout"/> is clamped to 5–120 s (default 30 s).
        /// </summary>
        public static IPublishProviderClient Create(PublishProviderKind kind, HttpMessageHandler handler, TimeSpan? timeout = null)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return kind switch
            {
                PublishProviderKind.ConfluenceCloud or PublishProviderKind.ConfluenceServer => new ConfluencePublishClient(kind, handler, timeout),
                PublishProviderKind.GitHubPullRequest => new GitHubPrPublishClient(handler, timeout),
                PublishProviderKind.Notion => new NotionPublishClient(handler, timeout),
                PublishProviderKind.JiraCloud => new JiraPublishClient(handler, timeout),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), "Unknown publish provider."),
            };
        }

        /// <summary>
        /// The production handler: automatic redirects are off so a token is never re-sent to a
        /// redirected host (a 3xx answer becomes <see cref="PublishErrorKind.UnexpectedResponse"/>).
        /// </summary>
        public static HttpMessageHandler CreateDefaultHandler() => new HttpClientHandler { AllowAutoRedirect = false };

        /// <summary>
        /// v2.1: the wiki pull client for <paramref name="kind"/> (Confluence, Notion, Jira Cloud); null for GitHub.
        /// Pull never writes remotely.
        /// </summary>
        public static IWikiPullClient? CreatePullClient(PublishProviderKind kind, HttpMessageHandler handler, TimeSpan? timeout = null)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return kind == PublishProviderKind.GitHubPullRequest ? null : Create(kind, handler, timeout) as IWikiPullClient;
        }
    }
}
