using System;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 result of a wiki pull: the raw remote document (Confluence storage XHTML, Notion block list JSON
    /// <c>{"results":[…]}</c>, Jira ADF JSON) for the offline adapters, plus version info. <see cref="RawDocument"/>
    /// is null when nothing has been published there yet.
    /// </summary>
    public sealed record WikiPullResult(bool Success, PublishErrorKind ErrorKind, string Message, string? RawDocument, WikiFormat Format,
        int? RemoteVersion, string? RemoteObjectId, DateTimeOffset? LastModifiedUtc, string? LastModifiedBy)
    {
        public override string ToString() => $"WikiPullResult {{ Success = {Success}, Kind = {ErrorKind}, Format = {Format}, Version = {RemoteVersion} }}";
    }

    /// <summary>
    /// v2.1 read-only wiki pull (§5.6), implemented by the Confluence, Notion and Jira clients. Never throws,
    /// never writes remotely, never puts the secret in a URL, message or log.
    /// </summary>
    public interface IWikiPullClient
    {
        Task<WikiPullResult> PullAsync(PublishTargetProfile profile, string secret, PublishFileState? state, CancellationToken ct);
    }

    /// <summary>
    /// v2.1 gates for wiki REST sync (§5.6): a stored secret, <see cref="DistributionPolicy.AllowsWikiRestSync"/>,
    /// a provider with a round-trip adapter, and a valid profile (https + SSRF host rules). Null = allowed.
    /// </summary>
    public static class WikiRestSyncGate
    {
        public static string? Check(DistributionPolicy policy, PublishTargetProfile? profile, string? secret)
        {
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            if (!policy.AllowsWikiRestSync) return "Wiki sync is turned off by policy.";
            if (profile == null) return "No publish target is selected.";
            if (WikiAdapterRegistry.FormatFor(profile.Provider) == null) return "This target doesn't support wiki round-trip.";
            if (string.IsNullOrWhiteSpace(secret)) return $"Add a token for {profile.Name} first.";
            var validation = PublishTargetValidator.ValidateProfile(profile);
            return validation.IsValid ? null : validation.Error;
        }
    }

    /// <summary>
    /// v2.1 host helper: the round-trip payload of a publish request. The diagram id is the source's
    /// <c>%% @id</c>, else <c>d-</c> + the request's marker id (stable per file, diagram and target).
    /// </summary>
    public static class WikiPublishRoundTrip
    {
        public static WikiDiagramPayload PayloadFor(PublishRequest request, int diagramIndex = 1) =>
            new(WikiRoundTripHeader.FindExplicitId(request.MermaidSource) ?? "d-" + request.MarkerId,
                diagramIndex, request.DiagramTitle, request.MermaidSource, request.AppVersion, request.NowUtc,
                request.FileDisplayName, request.RenderedPng, request.RenderedSvg);

        /// <summary>Header line + source, as written into the wiki code block.</summary>
        public static string ComposeSource(PublishRequest request) => WikiRoundTripHeader.Compose(PayloadFor(request));
    }
}
