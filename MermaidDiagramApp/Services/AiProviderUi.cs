using System;
using System.Collections.Generic;
using System.Globalization;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Pure UI helpers for the AI provider pickers (v2.0, spec C5): provider combo/radio items carry
    /// <c>Tag="&lt;EnumName&gt;"</c> and code maps by tag instead of by index. Also the provider notes,
    /// the consent rule and the usage text. No WinUI types.
    /// </summary>
    public static class AiProviderUi
    {
        public const string LmStudioHint = "Start the LM Studio local server (Developer tab)";
        public const string OfflineNote = "Offline mode uses built-in rules; no data leaves this PC.";

        /// <summary>The providers in picker order (the enum order).</summary>
        public static IReadOnlyList<AiProviderKind> PickerOrder { get; } = new[]
        {
            AiProviderKind.OpenAI, AiProviderKind.Anthropic, AiProviderKind.Gemini, AiProviderKind.Ollama,
            AiProviderKind.LmStudio, AiProviderKind.Offline,
        };

        /// <summary>
        /// The provider for a picker item tag (the enum name, case-insensitive, trimmed); null for
        /// null/blank/unknown/numeric tags.
        /// </summary>
        public static AiProviderKind? FromTag(string? tag)
        {
            var t = tag?.Trim();
            if (string.IsNullOrEmpty(t) || !char.IsLetter(t[0])) return null;
            foreach (var kind in PickerOrder)
            {
                if (string.Equals(kind.ToString(), t, StringComparison.OrdinalIgnoreCase)) return kind;
            }
            return null;
        }

        /// <summary>The tag for a provider (its enum name); "" for undefined values.</summary>
        public static string ToTag(AiProviderKind kind) => Enum.IsDefined(kind) ? kind.ToString() : string.Empty;

        /// <summary>Picker index of <paramref name="kind"/> in <see cref="PickerOrder"/>; -1 when undefined.</summary>
        public static int IndexOf(AiProviderKind kind)
        {
            for (var i = 0; i < PickerOrder.Count; i++)
            {
                if (PickerOrder[i] == kind) return i;
            }
            return -1;
        }

        /// <summary>The display name (<see cref="AiProviderDefaults.GetDisplayName"/>).</summary>
        public static string DisplayName(AiProviderKind kind) => AiProviderDefaults.GetDisplayName(kind);

        /// <summary>The LM Studio server hint, the Offline note, or "" for other providers.</summary>
        public static string ProviderNote(AiProviderKind kind) => kind switch
        {
            AiProviderKind.LmStudio => LmStudioHint,
            AiProviderKind.Offline => OfflineNote,
            _ => string.Empty,
        };

        /// <summary>True when the API key box applies (OpenAI, Anthropic, Gemini).</summary>
        public static bool ShowsApiKey(AiProviderKind kind) => AiProviderDefaults.RequiresApiKey(kind);

        /// <summary>True when the endpoint/model boxes apply (every provider except Offline).</summary>
        public static bool ShowsEndpoint(AiProviderKind kind) => kind != AiProviderKind.Offline;

        /// <summary>
        /// True when no consent prompt is needed: Offline always, Ollama and LM Studio when the endpoint
        /// is a loopback host (the v1.7 Ollama rule extended).
        /// </summary>
        public static bool IsConsentExempt(AiProviderKind kind, string? endpoint)
        {
            if (kind == AiProviderKind.Offline) return true;
            if (kind is not (AiProviderKind.Ollama or AiProviderKind.LmStudio)) return false;
            return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && AiEndpointValidator.IsLoopbackHost(uri.Host);
        }

        /// <summary>Usage text, e.g. "1,240 chars · 3.2 s" (InvariantCulture; negative values count as 0).</summary>
        public static string FormatUsage(int charCount, TimeSpan elapsed)
        {
            var chars = System.Math.Max(0, charCount);
            var seconds = System.Math.Max(0, elapsed.TotalSeconds);
            return chars.ToString("N0", CultureInfo.InvariantCulture) + (chars == 1 ? " char" : " chars") + " · "
                + seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        }

        /// <summary>The last <paramref name="maxChars"/> characters (the live preview shows the tail), never splitting a surrogate pair.</summary>
        public static string PreviewTail(string? text, int maxChars = 4000)
        {
            if (string.IsNullOrEmpty(text) || maxChars <= 0) return string.Empty;
            if (text.Length <= maxChars) return text;
            var start = text.Length - maxChars;
            if (char.IsLowSurrogate(text[start])) start++;
            return text.Substring(start);
        }

        /// <summary>Display name of a refactor preset.</summary>
        public static string PresetDisplayName(AiRefactorPreset preset) => preset switch
        {
            AiRefactorPreset.CleanLayout => "Clean up layout",
            AiRefactorPreset.LeftToRight => "Left to right",
            AiRefactorPreset.GroupSubgraphs => "Group into subgraphs",
            AiRefactorPreset.ReadableIds => "Readable ids",
            _ => "Free-form",
        };

        /// <summary>The preset for a combo item tag (enum name, case-insensitive); null when unknown.</summary>
        public static AiRefactorPreset? PresetFromTag(string? tag)
        {
            var t = tag?.Trim();
            if (string.IsNullOrEmpty(t) || !char.IsLetter(t[0])) return null;
            return Enum.TryParse<AiRefactorPreset>(t, ignoreCase: true, out var preset) && Enum.IsDefined(preset) ? preset : null;
        }
    }
}
