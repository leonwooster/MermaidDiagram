using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Publish &amp; Sync preferences in the key/value settings store (spec §3.4.9):
    /// <c>Publish.LastProfileId</c> (a profile id or nothing), <c>Publish.TimeoutSeconds</c> (30, clamped
    /// 5–120; numbers come back as <c>double</c>) and <c>Publish.ConfirmBeforePublish</c> (false). Wrong
    /// types read as defaults. Tokens are never stored here (they live in <c>IPublishSecretStore</c>).
    /// Never throws.
    /// </summary>
    public sealed class PublishSettingsService
    {
        public const string LastProfileIdKey = "Publish.LastProfileId";
        public const string TimeoutSecondsKey = "Publish.TimeoutSeconds";
        public const string ConfirmBeforePublishKey = "Publish.ConfirmBeforePublish";

        public const double DefaultTimeoutSeconds = 30;
        public const double MinTimeoutSeconds = 5;
        public const double MaxTimeoutSeconds = 120;
        public const bool DefaultConfirmBeforePublish = false;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public PublishSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal PublishSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        /// <summary>The last selected profile id, or null when missing / not a valid profile id.</summary>
        public string? LoadLastProfileId() =>
            Read(LastProfileIdKey) is string text && PublishTargetValidator.IsValidProfileId(text.Trim()) ? text.Trim() : null;

        /// <summary>Saves the last profile id; null or blank clears it, invalid ids are ignored.</summary>
        public void SaveLastProfileId(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId))
            {
                Write(LastProfileIdKey, string.Empty);
                return;
            }
            if (PublishTargetValidator.IsValidProfileId(profileId.Trim())) Write(LastProfileIdKey, profileId.Trim());
        }

        /// <summary>The HTTP timeout in seconds (30 by default, clamped 5–120).</summary>
        public double LoadTimeoutSeconds()
        {
            var value = Read(TimeoutSecondsKey) switch
            {
                double d => d,
                int i => i,
                long l => l,
                float f => f,
                decimal m => (double)m,
                _ => double.NaN,
            };
            return ClampTimeout(value);
        }

        /// <summary>Saves the timeout (clamped; NaN/infinity → default).</summary>
        public void SaveTimeoutSeconds(double seconds) => Write(TimeoutSecondsKey, ClampTimeout(seconds));

        /// <summary>Clamps to 5–120; NaN or infinity → 30.</summary>
        public static double ClampTimeout(double seconds) =>
            double.IsNaN(seconds) || double.IsInfinity(seconds) ? DefaultTimeoutSeconds : System.Math.Clamp(seconds, MinTimeoutSeconds, MaxTimeoutSeconds);

        /// <summary>Whether a confirm flyout with the dry-run summary shows before publishing (default false).</summary>
        public bool LoadConfirmBeforePublish() => Read(ConfirmBeforePublishKey) is bool b ? b : DefaultConfirmBeforePublish;

        public void SaveConfirmBeforePublish(bool confirm) => Write(ConfirmBeforePublishKey, confirm);

        private object? Read(string key)
        {
            if (_store == null) return null;
            try
            {
                return _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.GetType().Name}");
                return null;
            }
        }

        private void Write(string key, object value)
        {
            if (_store == null) return;
            try
            {
                _store.Set(key, value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save {key}: {ex.GetType().Name}");
            }
        }

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Publish settings unavailable: {ex.GetType().Name}");
                return null;
            }
        }
    }
}
