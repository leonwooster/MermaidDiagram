using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Stores publish tokens keyed by profile id (spec §3.4.7, C13). Tokens never go to settings.json,
    /// publish-targets.json, logs, dry runs or UI text. Implementations never throw.
    /// </summary>
    public interface IPublishSecretStore
    {
        /// <summary>False for a session-only (in-memory) store: tokens are lost when the app closes.</summary>
        bool IsPersistent { get; }

        bool HasSecret(string profileId);

        /// <summary>The token for <paramref name="profileId"/>; null when none is saved. Never throws.</summary>
        string? GetSecret(string profileId);

        /// <summary>
        /// Validates (<see cref="AiSecretValidation.TryNormalize"/>: trim, 8–512 printable ASCII) and stores
        /// the token. On failure <paramref name="error"/> is user-facing and never echoes the token.
        /// </summary>
        bool TrySetSecret(string profileId, string secret, out string? error);

        /// <summary>Removes the token; true when one was removed.</summary>
        bool RemoveSecret(string profileId);

        /// <summary>Raised after a token was added, replaced or removed.</summary>
        event EventHandler? Changed;
    }

    /// <summary>Shared messages of the publish secret stores.</summary>
    public static class PublishSecretMessages
    {
        public const string UnknownProfile = "Unknown publish target.";
    }

    /// <summary>Session-only token store (non-Windows hosts, tests, or DPAPI unavailable at startup).</summary>
    public sealed class InMemoryPublishSecretStore : IPublishSecretStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

        public bool IsPersistent => false;

        public event EventHandler? Changed;

        public bool HasSecret(string profileId)
        {
            if (!PublishTargetValidator.IsValidProfileId(profileId)) return false;
            lock (_gate) return _secrets.ContainsKey(profileId);
        }

        public string? GetSecret(string profileId)
        {
            if (!PublishTargetValidator.IsValidProfileId(profileId)) return null;
            lock (_gate) return _secrets.TryGetValue(profileId, out var value) ? value : null;
        }

        public bool TrySetSecret(string profileId, string secret, out string? error)
        {
            if (!PublishTargetValidator.IsValidProfileId(profileId))
            {
                error = PublishSecretMessages.UnknownProfile;
                return false;
            }
            if (!AiSecretValidation.TryNormalize(secret, out var normalized, out error)) return false;

            lock (_gate) _secrets[profileId] = normalized;
            RaiseChanged();
            return true;
        }

        public bool RemoveSecret(string profileId)
        {
            if (!PublishTargetValidator.IsValidProfileId(profileId)) return false;
            bool removed;
            lock (_gate) removed = _secrets.Remove(profileId);
            if (removed) RaiseChanged();
            return removed;
        }

        private void RaiseChanged()
        {
            try
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Publish token store Changed handler failed ({ex.GetType().Name}).");
            }
        }
    }

    /// <summary>Creates the app's <see cref="IPublishSecretStore"/> singleton (mirrors <see cref="AiSecretStoreFactory"/>).</summary>
    public static class PublishSecretStoreFactory
    {
        /// <summary>The file name inside the app data folder (defined once, on <see cref="ProtectedFilePublishSecretStore"/>).</summary>
        public const string FileName = ProtectedFilePublishSecretStore.DefaultFileName;

        /// <summary>
        /// Windows: <see cref="ProtectedFilePublishSecretStore"/> over <see cref="DpapiAiDataProtector"/> at
        /// <c>{LocalDataPath}\</c><see cref="FileName"/>. DPAPI or data-folder failure, or any other OS:
        /// <see cref="InMemoryPublishSecretStore"/>. Never throws.
        /// </summary>
        public static IPublishSecretStore CreateDefault()
        {
            if (!OperatingSystem.IsWindows()) return new InMemoryPublishSecretStore();

            try
            {
                var path = Path.Combine(AppEnvironment.LocalDataPath, FileName);
                return CreateWithFallback(path, new DpapiAiDataProtector());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Publish token storage unavailable ({ex.GetType().Name}); tokens are kept for this session only.");
                return new InMemoryPublishSecretStore();
            }
        }

        /// <summary>
        /// A file store over <paramref name="protector"/> after a protect/unprotect self-test; an in-memory
        /// store when the self-test or construction throws. Never throws.
        /// </summary>
        public static IPublishSecretStore CreateWithFallback(string filePath, IAiDataProtector protector)
        {
            try
            {
                var probe = Encoding.UTF8.GetBytes("probe");
                var entropy = ProtectedFilePublishSecretStore.GetEntropy();
                var roundTrip = protector.Unprotect(protector.Protect(probe, entropy), entropy);
                if (!roundTrip.AsSpan().SequenceEqual(probe)) throw new InvalidOperationException("Protector self-test failed.");
                return new ProtectedFilePublishSecretStore(filePath, protector);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Publish token storage unavailable ({ex.GetType().Name}); tokens are kept for this session only.");
                return new InMemoryPublishSecretStore();
            }
        }
    }
}
