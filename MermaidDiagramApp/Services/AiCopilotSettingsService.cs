using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// AI Copilot preferences in settings.json (spec §3.1.9): provider, per-provider model and
    /// endpoint, timeout, temperature, max output tokens, panel state, last mode, the "Fix with AI"
    /// toggle and the providers the user consented to. Credentials are never stored here (they live
    /// in the encrypted key store). Lenient reads (wrong types → defaults); never throws.
    /// </summary>
    public sealed class AiCopilotSettingsService
    {
        public const string ProviderKey = "AiCopilot.Provider";
        public const string ModelKeyPrefix = "AiCopilot.Model.";
        public const string EndpointKeyPrefix = "AiCopilot.Endpoint.";
        public const string TimeoutSecondsKey = "AiCopilot.TimeoutSeconds";
        public const string TemperatureKey = "AiCopilot.Temperature";
        public const string MaxOutputTokensKey = "AiCopilot.MaxOutputTokens";
        public const string PanelOpenKey = "AiCopilot.PanelOpen";
        public const string PanelWidthKey = "AiCopilot.PanelWidth";
        public const string LastModeKey = "AiCopilot.LastMode";
        public const string ShowFixButtonKey = "AiCopilot.ShowFixButton";
        public const string ConsentedProvidersKey = "AiCopilot.ConsentedProviders";
        public const string StreamResponsesKey = "AiCopilot.StreamResponses";
        public const string DiffViewKey = "AiCopilot.DiffView";
        public const string RefactorPresetKey = "AiCopilot.RefactorPreset";

        public const string DiffViewUnified = "unified";
        public const string DiffViewSideBySide = "sideBySide";
        public const string DefaultDiffView = DiffViewUnified;
        public const bool DefaultStreamResponses = true;
        public const AiRefactorPreset DefaultRefactorPreset = AiRefactorPreset.Free;

        public const AiProviderKind DefaultProvider = AiProviderKind.Ollama;
        public const double DefaultTemperature = 0.2;
        public const int DefaultMaxOutputTokens = 4096;
        public const bool DefaultPanelOpen = false;
        public const double DefaultPanelWidth = 380;
        public const double MinPanelWidth = 320;
        public const double MaxPanelWidth = 640;
        public const AiCopilotMode DefaultLastMode = AiCopilotMode.Generate;
        public const bool DefaultShowFixButton = true;

        private const int MaxTextLength = 2048;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public AiCopilotSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal AiCopilotSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public static string GetModelKey(AiProviderKind kind) => ModelKeyPrefix + kind;

        public static string GetEndpointKey(AiProviderKind kind) => EndpointKeyPrefix + kind;

        #region Provider, model, endpoint

        public AiProviderKind LoadProvider() =>
            TryParseEnum<AiProviderKind>(Read(ProviderKey), out var kind) ? kind : DefaultProvider;

        public void SaveProvider(AiProviderKind kind)
        {
            if (!Enum.IsDefined(kind)) return;
            Write(ProviderKey, kind.ToString());
        }

        /// <summary>The saved model for <paramref name="kind"/>, or the provider default.</summary>
        public string LoadModel(AiProviderKind kind) => ReadText(GetModelKey(kind)) ?? AiProviderDefaults.GetModel(kind);

        /// <summary>True when a model was saved for <paramref name="kind"/>.</summary>
        public bool HasSavedModel(AiProviderKind kind) => ReadText(GetModelKey(kind)) != null;

        /// <summary>Saves a trimmed model id; blank text reverts to the default.</summary>
        public void SaveModel(AiProviderKind kind, string? model)
        {
            if (!Enum.IsDefined(kind)) return;
            var trimmed = model?.Trim() ?? string.Empty;
            if (trimmed.Length > MaxTextLength) return;
            Write(GetModelKey(kind), trimmed);
        }

        /// <summary>The saved endpoint for <paramref name="kind"/>, or the provider default.</summary>
        public string LoadEndpoint(AiProviderKind kind) => ReadText(GetEndpointKey(kind)) ?? AiProviderDefaults.GetEndpoint(kind);

        public bool HasSavedEndpoint(AiProviderKind kind) => ReadText(GetEndpointKey(kind)) != null;

        /// <summary>Saves a trimmed endpoint; blank text reverts to the default.</summary>
        public void SaveEndpoint(AiProviderKind kind, string? endpoint)
        {
            if (!Enum.IsDefined(kind)) return;
            var trimmed = endpoint?.Trim() ?? string.Empty;
            if (trimmed.Length > MaxTextLength) return;
            Write(GetEndpointKey(kind), trimmed);
        }

        #endregion

        #region Numbers

        /// <summary>The saved timeout (clamped 5..300); unset → 60, or 120 for Ollama and LM Studio.</summary>
        public int LoadTimeoutSeconds(AiProviderKind kind)
        {
            var fallback = AiProviderDefaults.GetDefaultTimeoutSeconds(kind);
            return ReadNumber(Read(TimeoutSecondsKey)) is double value
                ? AiProviderDefaults.ClampTimeout((int)System.Math.Round(System.Math.Clamp(value, 0, 100_000)))
                : fallback;
        }

        public void SaveTimeoutSeconds(int seconds) => Write(TimeoutSecondsKey, AiProviderDefaults.ClampTimeout(seconds));

        public double LoadTemperature() =>
            ReadNumber(Read(TemperatureKey)) is double value ? AiProviderDefaults.ClampTemperature(value) : DefaultTemperature;

        public void SaveTemperature(double value) => Write(TemperatureKey, System.Math.Round(AiProviderDefaults.ClampTemperature(value), 2));

        public int LoadMaxOutputTokens() =>
            ReadNumber(Read(MaxOutputTokensKey)) is double value
                ? AiProviderDefaults.ClampMaxOutputTokens((int)System.Math.Round(System.Math.Clamp(value, 0, 1_000_000)))
                : DefaultMaxOutputTokens;

        public void SaveMaxOutputTokens(int tokens) => Write(MaxOutputTokensKey, AiProviderDefaults.ClampMaxOutputTokens(tokens));

        #endregion

        #region Panel

        public bool LoadPanelOpen() => InspectorSettingsService.ReadBool(Read(PanelOpenKey), DefaultPanelOpen);

        public void SavePanelOpen(bool open) => Write(PanelOpenKey, open);

        /// <summary>Panel width clamped to 320..640 (default 380).</summary>
        public double LoadPanelWidth() =>
            ReadNumber(Read(PanelWidthKey)) is double value ? ClampPanelWidth(value) : DefaultPanelWidth;

        public void SavePanelWidth(double width)
        {
            if (!double.IsFinite(width)) return;
            Write(PanelWidthKey, ClampPanelWidth(width));
        }

        public static double ClampPanelWidth(double width) =>
            double.IsFinite(width) ? System.Math.Clamp(width, MinPanelWidth, MaxPanelWidth) : DefaultPanelWidth;

        public AiCopilotMode LoadLastMode() =>
            TryParseEnum<AiCopilotMode>(Read(LastModeKey), out var mode) ? mode : DefaultLastMode;

        public void SaveLastMode(AiCopilotMode mode)
        {
            if (!Enum.IsDefined(mode)) return;
            Write(LastModeKey, mode.ToString());
        }

        public bool LoadShowFixButton() => InspectorSettingsService.ReadBool(Read(ShowFixButtonKey), DefaultShowFixButton);

        public void SaveShowFixButton(bool show) => Write(ShowFixButtonKey, show);

        #endregion

        #region Streaming, diff view, refactor preset (v2.0)

        /// <summary>Whether Copilot responses stream live (default true).</summary>
        public bool LoadStreamResponses() => InspectorSettingsService.ReadBool(Read(StreamResponsesKey), DefaultStreamResponses);

        public void SaveStreamResponses(bool stream) => Write(StreamResponsesKey, stream);

        /// <summary><see cref="DiffViewUnified"/> or <see cref="DiffViewSideBySide"/> (anything else → unified).</summary>
        public string LoadDiffView() => NormalizeDiffView(Read(DiffViewKey) as string);

        public void SaveDiffView(string? view) => Write(DiffViewKey, NormalizeDiffView(view));

        /// <summary>"sideBySide" (case-insensitive, also "side-by-side") → <see cref="DiffViewSideBySide"/>; anything else → unified.</summary>
        public static string NormalizeDiffView(string? view)
        {
            var t = view?.Trim().Replace("-", string.Empty, StringComparison.Ordinal);
            return string.Equals(t, DiffViewSideBySide, StringComparison.OrdinalIgnoreCase) ? DiffViewSideBySide : DiffViewUnified;
        }

        public AiRefactorPreset LoadRefactorPreset() =>
            TryParseEnum<AiRefactorPreset>(Read(RefactorPresetKey), out var preset) ? preset : DefaultRefactorPreset;

        public void SaveRefactorPreset(AiRefactorPreset preset)
        {
            if (!Enum.IsDefined(preset)) return;
            Write(RefactorPresetKey, preset.ToString());
        }

        #endregion

        #region Consent

        /// <summary>The providers whose "Don't ask again" consent was saved (unknown names are ignored).</summary>
        public IReadOnlyList<AiProviderKind> LoadConsentedProviders()
        {
            if (Read(ConsentedProvidersKey) is not string text) return Array.Empty<AiProviderKind>();
            var result = new List<AiProviderKind>();
            foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TryParseEnum<AiProviderKind>(part, out var kind) && !result.Contains(kind)) result.Add(kind);
            }
            return result;
        }

        public bool IsProviderConsented(AiProviderKind kind) => LoadConsentedProviders().Contains(kind);

        public void AddConsentedProvider(AiProviderKind kind)
        {
            if (!Enum.IsDefined(kind)) return;
            var current = LoadConsentedProviders().ToList();
            if (current.Contains(kind)) return;
            current.Add(kind);
            SaveConsentedProviders(current);
        }

        public void RemoveConsentedProvider(AiProviderKind kind)
        {
            var current = LoadConsentedProviders().ToList();
            if (!current.Remove(kind)) return;
            SaveConsentedProviders(current);
        }

        public void SaveConsentedProviders(IEnumerable<AiProviderKind>? kinds)
        {
            var names = (kinds ?? Enumerable.Empty<AiProviderKind>())
                .Where(k => Enum.IsDefined(k))
                .Distinct()
                .OrderBy(k => (int)k)
                .Select(k => k.ToString());
            Write(ConsentedProvidersKey, string.Join(",", names));
        }

        #endregion

        /// <summary>The provider configuration from the saved values (defaults for anything unset or invalid).</summary>
        public AiProviderConfig LoadConfig(AiProviderKind kind)
        {
            if (!Enum.IsDefined(kind)) kind = DefaultProvider;
            return new AiProviderConfig(kind, LoadEndpoint(kind), LoadModel(kind))
            {
                TimeoutSeconds = LoadTimeoutSeconds(kind),
                Temperature = LoadTemperature(),
                MaxOutputTokens = LoadMaxOutputTokens(),
            };
        }

        #region Helpers

        private string? ReadText(string key) =>
            Read(key) is string s && !string.IsNullOrWhiteSpace(s) && s.Length <= MaxTextLength ? s.Trim() : null;

        private static bool TryParseEnum<T>(object? value, out T result) where T : struct, Enum
        {
            result = default;
            if (value is not string text) return false;
            var trimmed = text.Trim();
            if (trimmed.Length == 0 || !char.IsLetter(trimmed[0])) return false;
            return Enum.TryParse(trimmed, ignoreCase: true, out result) && Enum.IsDefined(result);
        }

        private static double? ReadNumber(object? value) => value switch
        {
            int i => i,
            long l => l,
            double d when double.IsFinite(d) => d,
            float f when float.IsFinite(f) => f,
            decimal m => (double)m,
            string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) => parsed,
            _ => null
        };

        private object? Read(string key)
        {
            if (_store == null) return null;
            try
            {
                return _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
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
                System.Diagnostics.Debug.WriteLine($"AI Copilot settings unavailable: {ex.Message}");
                return null;
            }
        }

        #endregion
    }
}
