using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Publish orchestrator (spec §3.4.8), pure apart from its seams: validates the profile, looks up the
    /// token, assigns the marker id, sanitizes the SVG (<see cref="SvgSanitizeProfile.Snapshot"/>), calls the
    /// provider client and records success/failure in <see cref="PublishMetadataService"/>. Exceptions never
    /// escape; every message is redacted. Pre-check failures (no target, unsaved file, invalid config,
    /// missing token) and cancellations are not recorded as failed attempts.
    /// </summary>
    public sealed class PublishSyncService
    {
        private readonly PublishMetadataService _metadata;
        private readonly IPublishSecretStore _secrets;
        private readonly Func<PublishProviderKind, IPublishProviderClient> _clientFactory;
        private readonly Func<DateTimeOffset> _clock;

        public PublishSyncService(PublishMetadataService metadata, IPublishSecretStore secrets,
            Func<PublishProviderKind, IPublishProviderClient> clientFactory, Func<DateTimeOffset> clock)
        {
            _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
            _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
            _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        /// <summary>App version written into published metadata (default: the installed version).</summary>
        public string AppVersion { get; init; } = AppUpdateService.GetInstalledVersion();

        /// <summary>Display name of a file in published text (default: the file name).</summary>
        public Func<string, string> DisplayNameResolver { get; init; } = path => Path.GetFileName(path);

        public const string NoProfileMessage = "Choose a publish target first.";
        public const string UnsavedFileMessage = "Save the file first.";

        /// <summary>The sync state of a diagram for a profile (Never published for untitled files or unknown profiles).</summary>
        public PublishSyncState GetState(string profileId, string? filePath, int diagramIndex, string? source)
        {
            try
            {
                var key = PublishMetadataService.GetFileKey(filePath);
                if (key == null || string.IsNullOrEmpty(profileId)) return PublishSyncState.NeverPublished;
                return _metadata.GetSyncState(profileId, key, diagramIndex, PublishContentHasher.Hash(source));
            }
            catch (Exception)
            {
                return PublishSyncState.NeverPublished;
            }
        }

        /// <summary>The dry run for a diagram: no network, no token. Never throws.</summary>
        public PublishDryRun DryRun(string profileId, string? filePath, int diagramIndex, string? title, string? source, string? svg)
        {
            try
            {
                var prepared = Prepare(profileId, filePath, diagramIndex, title, source, svg, null);
                if (prepared.Error != null) return Invalid(prepared.Error);
                var client = _clientFactory(prepared.Request!.Profile.Provider);
                var state = _metadata.GetState(profileId, prepared.FileKey!, diagramIndex);
                return client.BuildDryRun(prepared.Request, state);
            }
            catch (Exception ex)
            {
                return Invalid($"The dry run failed: {ex.Message}");
            }
        }

        /// <summary>Publishes a diagram and records the outcome. Never throws.</summary>
        public async Task<PublishResult> PublishAsync(string profileId, string? filePath, int diagramIndex, string? title, string? source,
            string? svg, byte[]? png, CancellationToken ct)
        {
            string? token = null;
            try
            {
                var prepared = Prepare(profileId, filePath, diagramIndex, title, source, svg, png);
                if (prepared.Error != null) return Failure(prepared.ErrorKind, prepared.Error, null);
                var request = prepared.Request!;

                token = _secrets.GetSecret(profileId);
                if (string.IsNullOrWhiteSpace(token)) return Failure(PublishErrorKind.MissingToken, $"Add a token for {request.Profile.Name} first.", null);

                var client = _clientFactory(request.Profile.Provider);
                var state = _metadata.GetState(profileId, prepared.FileKey!, diagramIndex);
                var result = await client.PublishAsync(request, state, token, ct).ConfigureAwait(false);
                result = result with { Message = Redact(result.Message, token) };

                var now = _clock();
                if (result.Success)
                {
                    _metadata.RecordSuccess(profileId, prepared.FileKey!, diagramIndex, request.MarkerId, request.ContentHash, result, now);
                }
                else if (result.ErrorKind != PublishErrorKind.Cancelled)
                {
                    _metadata.RecordFailure(profileId, prepared.FileKey!, diagramIndex, request.MarkerId, result.Message, now);
                }
                return result;
            }
            catch (OperationCanceledException)
            {
                return Failure(PublishErrorKind.Cancelled, "The publish was cancelled.", token);
            }
            catch (Exception ex)
            {
                return Failure(PublishErrorKind.UnexpectedResponse, $"The publish failed: {ex.Message}", token);
            }
        }

        /// <summary>Tests the connection of a saved profile with its saved token. Never throws.</summary>
        public async Task<PublishConnectionTestResult> TestConnectionAsync(string profileId, CancellationToken ct)
        {
            string? token = null;
            try
            {
                var profile = _metadata.GetProfile(profileId);
                if (profile == null) return new PublishConnectionTestResult(false, PublishErrorKind.InvalidConfig, NoProfileMessage);
                var validation = PublishTargetValidator.ValidateProfile(profile);
                if (!validation.IsValid) return new PublishConnectionTestResult(false, PublishErrorKind.InvalidConfig, Redact(validation.Error, null));

                token = _secrets.GetSecret(profileId);
                if (string.IsNullOrWhiteSpace(token))
                    return new PublishConnectionTestResult(false, PublishErrorKind.MissingToken, Redact($"Add a token for {profile.Name} first.", null));

                var result = await _clientFactory(profile.Provider).TestConnectionAsync(validation.Normalized!, token, ct).ConfigureAwait(false);
                return result with { Message = Redact(result.Message, token) };
            }
            catch (OperationCanceledException)
            {
                return new PublishConnectionTestResult(false, PublishErrorKind.Cancelled, "The connection test was cancelled.");
            }
            catch (Exception ex)
            {
                return new PublishConnectionTestResult(false, PublishErrorKind.UnexpectedResponse, Redact($"The connection test failed: {ex.Message}", token));
            }
        }

        /// <summary>Deletes a profile, its file states and its token. True when the profile was deleted.</summary>
        public bool DeleteProfile(string profileId)
        {
            try
            {
                var deleted = _metadata.DeleteProfile(profileId);
                _secrets.RemoveSecret(profileId);
                return deleted;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #region Shared

        private sealed record Prepared(PublishRequest? Request, string? FileKey, PublishErrorKind ErrorKind, string? Error);

        private Prepared Prepare(string profileId, string? filePath, int diagramIndex, string? title, string? source, string? svg, byte[]? png)
        {
            var profile = _metadata.GetProfile(profileId);
            if (profile == null) return Error(PublishErrorKind.InvalidConfig, NoProfileMessage);
            var validation = PublishTargetValidator.ValidateProfile(profile);
            if (!validation.IsValid) return Error(PublishErrorKind.InvalidConfig, validation.Error!);
            var normalized = validation.Normalized!;

            var fileKey = PublishMetadataService.GetFileKey(filePath);
            if (fileKey == null) return Error(PublishErrorKind.InvalidConfig, UnsavedFileMessage);
            if (diagramIndex < 0) return Error(PublishErrorKind.InvalidConfig, "Choose a diagram to publish.");

            var sourceError = PublishTargetValidator.ValidateSource(source);
            if (sourceError != null)
            {
                var tooLong = source != null && source.Length > PublishTargetValidator.MaxSourceChars;
                return Error(tooLong ? PublishErrorKind.PayloadTooLarge : PublishErrorKind.InvalidConfig, sourceError);
            }

            // Untrusted SVG is sanitized before it reaches any target (§1.3).
            string? cleanSvg = null;
            if (!string.IsNullOrWhiteSpace(svg))
            {
                var sanitized = SvgSanitizer.Sanitize(svg, SvgSanitizeProfile.Snapshot);
                if (sanitized.Success && !string.IsNullOrWhiteSpace(sanitized.Svg)) cleanSvg = sanitized.Svg;
            }
            if (cleanSvg != null && Encoding.UTF8.GetByteCount(cleanSvg) > PublishTargetValidator.MaxSvgBytes)
                return Error(PublishErrorKind.PayloadTooLarge, "The diagram image is larger than 5 MB.");

            var needsImage = normalized.Provider is PublishProviderKind.ConfluenceCloud or PublishProviderKind.ConfluenceServer;
            if (needsImage && normalized.AttachmentFormat == PublishAttachmentFormat.Svg && cleanSvg == null)
                return Error(PublishErrorKind.InvalidConfig, string.IsNullOrWhiteSpace(svg)
                    ? "The diagram hasn't rendered yet; wait for the preview and try again."
                    : "The rendered SVG couldn't be made safe to publish.");

            var markerId = _metadata.GetOrCreateMarkerId(profileId, fileKey, diagramIndex);
            var displayName = SafeDisplayName(filePath!);
            var diagramTitle = string.IsNullOrWhiteSpace(title) ? $"Diagram {diagramIndex + 1}" : title.Trim();
            if (diagramTitle.Length > 200) diagramTitle = diagramTitle.Substring(0, 200);
            var request = new PublishRequest(normalized, displayName, diagramTitle, source!, cleanSvg, png, markerId,
                PublishContentHasher.Hash(source), AppVersion, _clock());
            return new Prepared(request, fileKey, PublishErrorKind.None, null);
        }

        private string SafeDisplayName(string filePath)
        {
            try
            {
                var name = DisplayNameResolver(filePath);
                return string.IsNullOrWhiteSpace(name) ? Path.GetFileName(filePath) : name;
            }
            catch (Exception)
            {
                return Path.GetFileName(filePath);
            }
        }

        private static Prepared Error(PublishErrorKind kind, string error) => new(null, null, kind, error);

        private static PublishDryRun Invalid(string error)
        {
            var text = Redact(error, null);
            return new PublishDryRun(false, text, Array.Empty<PublishPlannedCall>(), text);
        }

        private static PublishResult Failure(PublishErrorKind kind, string message, string? token) =>
            new(false, kind, Redact(message, token), null, null, null, false, null);

        private static string Redact(string? text, string? token) =>
            LogSanitizer.Sanitize(AiSecretRedactor.Redact(text, token == null ? null : new List<string> { token }), PublishHttpClientBase.MaxMessageLength);

        #endregion
    }
}
