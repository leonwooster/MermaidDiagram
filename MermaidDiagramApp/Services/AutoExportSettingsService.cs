using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>Which tabs Watch &amp; Auto-Export follows.</summary>
    public enum AutoExportScope
    {
        /// <summary>Only the active tab's document.</summary>
        Active,

        /// <summary>Every open tab that has a file.</summary>
        All
    }

    /// <summary>The persisted Watch &amp; Auto-Export choices (the enabled state is deliberately not part of it).</summary>
    public sealed record AutoExportSettings(AutoExportProfile Profile, AutoExportScope Scope)
    {
        public static AutoExportSettings Default { get; } = new(
            new AutoExportProfile(AutoExportSettingsService.DefaultFormat, string.Empty),
            AutoExportSettingsService.DefaultScope);
    }

    /// <summary>
    /// Remembers the Watch &amp; Auto-Export profile (<c>AutoExport.Format</c>, <c>.OutputFolder</c>,
    /// <c>.ThemePresetId</c>, <c>.OnSave</c>, <c>.OnExternalChange</c>, <c>.Scope</c>,
    /// <c>.PackAsFolder</c>) in the key/value settings store. <b>Whether auto-export is on is never
    /// persisted</b>, so the app doesn't start writing files silently on launch. Same pattern as
    /// <see cref="InspectorSettingsService"/>: lenient readers, wrong types or unknown names give the
    /// default, nothing throws. An empty output folder means "the default" (<c>&lt;document folder&gt;\exports</c>,
    /// decided by the UI).
    /// </summary>
    public sealed class AutoExportSettingsService
    {
        public const string FormatKey = "AutoExport.Format";
        public const string OutputFolderKey = "AutoExport.OutputFolder";
        public const string ThemePresetIdKey = "AutoExport.ThemePresetId";
        public const string OnSaveKey = "AutoExport.OnSave";
        public const string OnExternalChangeKey = "AutoExport.OnExternalChange";
        public const string ScopeKey = "AutoExport.Scope";
        public const string PackAsFolderKey = "AutoExport.PackAsFolder";

        public const BatchExportFormat DefaultFormat = BatchExportFormat.Png;
        public const AutoExportScope DefaultScope = AutoExportScope.Active;

        /// <summary>Longer stored folder / theme values are ignored (corrupt or hand-edited file).</summary>
        public const int MaxStoredTextLength = 4096;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public AutoExportSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal AutoExportSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public AutoExportSettings Load()
        {
            if (_store == null) return AutoExportSettings.Default;

            var profile = new AutoExportProfile(ReadFormat(TryRead(FormatKey)), ReadText(TryRead(OutputFolderKey)) ?? string.Empty)
            {
                ThemePresetId = ReadText(TryRead(ThemePresetIdKey)),
                OnSave = DiagramCopySettingsService.ReadStrictBool(TryRead(OnSaveKey), true),
                OnExternalChange = DiagramCopySettingsService.ReadStrictBool(TryRead(OnExternalChangeKey), true),
                PackAsFolder = DiagramCopySettingsService.ReadStrictBool(TryRead(PackAsFolderKey), false)
            };
            return new AutoExportSettings(profile, ReadScope(TryRead(ScopeKey)));
        }

        /// <summary>Persists the profile and scope (DiagramsOnly and the enabled state are not stored).</summary>
        public void Save(AutoExportSettings settings)
        {
            if (_store == null || settings?.Profile == null) return;
            var profile = settings.Profile;
            try
            {
                _store.SetMany(new[]
                {
                    new KeyValuePair<string, object>(FormatKey, profile.Format.ToString()),
                    new KeyValuePair<string, object>(OutputFolderKey, profile.OutputFolder?.Trim() ?? string.Empty),
                    new KeyValuePair<string, object>(ThemePresetIdKey, profile.ThemePresetId?.Trim() ?? string.Empty),
                    new KeyValuePair<string, object>(OnSaveKey, profile.OnSave),
                    new KeyValuePair<string, object>(OnExternalChangeKey, profile.OnExternalChange),
                    new KeyValuePair<string, object>(ScopeKey, settings.Scope == AutoExportScope.All ? "All" : "Active"),
                    new KeyValuePair<string, object>(PackAsFolderKey, profile.PackAsFolder)
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save auto-export settings: {ex.Message}");
            }
        }

        /// <summary>
        /// A <see cref="BatchExportFormat"/> name (any case, e.g. "Png", "pptx"); numbers, numeric text
        /// and unknown names give <see cref="DefaultFormat"/>.
        /// </summary>
        internal static BatchExportFormat ReadFormat(object? value)
        {
            if (value is not string text) return DefaultFormat;
            text = text.Trim();
            if (text.Length == 0 || char.IsDigit(text[0]) || text[0] == '-' || text[0] == '+') return DefaultFormat;
            return Enum.TryParse<BatchExportFormat>(text, ignoreCase: true, out var format) && Enum.IsDefined(format)
                ? format
                : DefaultFormat;
        }

        /// <summary>"Active" / "All" (any case); anything else gives <see cref="DefaultScope"/>.</summary>
        internal static AutoExportScope ReadScope(object? value) => value is string s
            && string.Equals(s.Trim(), "All", StringComparison.OrdinalIgnoreCase)
                ? AutoExportScope.All
                : DefaultScope;

        /// <summary>Non-blank text up to <see cref="MaxStoredTextLength"/> (trimmed); anything else gives null.</summary>
        private static string? ReadText(object? value) =>
            value is string s && !string.IsNullOrWhiteSpace(s) && s.Length <= MaxStoredTextLength ? s.Trim() : null;

        private object? TryRead(string key)
        {
            try
            {
                return _store != null && _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
                return null;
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
                System.Diagnostics.Debug.WriteLine($"Auto-export settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
