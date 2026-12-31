using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// "Export PR Diff Summary" dialog preferences (v1.7) in the key/value settings store:
    /// <c>PrDiff.LastBaseRef</c> (default empty: the dialog picks main/master/origin/HEAD),
    /// <c>PrDiff.IncludeSvg</c> (off) and <c>PrDiff.LastOutputFolder</c> (empty). Reads are lenient
    /// (wrong types give defaults, an unsafe ref is ignored); never throws.
    /// </summary>
    public sealed class PrDiffSettingsService
    {
        public const string LastBaseRefKey = "PrDiff.LastBaseRef";
        public const string IncludeSvgKey = "PrDiff.IncludeSvg";
        public const string LastOutputFolderKey = "PrDiff.LastOutputFolder";
        public const bool DefaultIncludeSvg = false;
        public const int MaxFolderLength = 4096;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public PrDiffSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal PrDiffSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        /// <summary>The last base ref, or empty when none was saved or it isn't a safe ref name.</summary>
        public string LoadLastBaseRef()
        {
            var value = ReadString(LastBaseRefKey)?.Trim();
            return value != null && GitRefValidator.IsSafeRefName(value) ? value : string.Empty;
        }

        /// <summary>Saves a safe ref name; an empty value clears it; an unsafe value is ignored.</summary>
        public void SaveLastBaseRef(string? baseRef)
        {
            var value = (baseRef ?? string.Empty).Trim();
            if (value.Length > 0 && !GitRefValidator.IsSafeRefName(value)) return;
            Save(LastBaseRefKey, value);
        }

        public bool LoadIncludeSvg()
        {
            if (_store == null) return DefaultIncludeSvg;
            try
            {
                return _store.TryGetValue(IncludeSvgKey, out var value) ? InspectorSettingsService.ReadBool(value, DefaultIncludeSvg) : DefaultIncludeSvg;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {IncludeSvgKey}: {ex.Message}");
                return DefaultIncludeSvg;
            }
        }

        public void SaveIncludeSvg(bool include) => Save(IncludeSvgKey, include);

        public string LoadLastOutputFolder()
        {
            var value = ReadString(LastOutputFolderKey)?.Trim();
            return string.IsNullOrEmpty(value) || value.Length > MaxFolderLength || value.IndexOf('\0') >= 0 ? string.Empty : value;
        }

        public void SaveLastOutputFolder(string? folder)
        {
            var value = (folder ?? string.Empty).Trim();
            if (value.Length > MaxFolderLength || value.IndexOf('\0') >= 0) return;
            Save(LastOutputFolderKey, value);
        }

        private string? ReadString(string key)
        {
            if (_store == null) return null;
            try
            {
                return _store.TryGetValue(key, out var value) && value is string text ? text : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
                return null;
            }
        }

        private void Save(string key, object value)
        {
            if (_store == null) return;
            try
            {
                _store.Set(key, value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save {key}: {ex.Message}");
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
                System.Diagnostics.Debug.WriteLine($"PR diff settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
