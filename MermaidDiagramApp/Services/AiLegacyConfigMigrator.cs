using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Outcome of <see cref="AiLegacyConfigMigrator.Migrate"/>. <paramref name="Warning"/> never contains key text.</summary>
    public sealed record AiLegacyMigrationResult(bool KeyMigrated, bool FileRewritten, string? Warning)
    {
        /// <summary>True when the legacy model or Ollama endpoint was copied into the Copilot settings.</summary>
        public bool SettingsCopied { get; init; }

        public static AiLegacyMigrationResult None { get; } = new(false, false, null);
    }

    /// <summary>
    /// One-time move of the plaintext <c>ApiKey</c> of the legacy (v1.0–1.6) <c>ai-config.json</c>
    /// into <see cref="IAiSecretStore"/> (spec §3.1.4, decision C4). The file is rewritten with
    /// <c>"ApiKey": ""</c>, keeping every other property (unknown ones too), so the legacy loader still
    /// reads it. Idempotent, atomic, never throws, never logs key text.
    /// </summary>
    public static class AiLegacyConfigMigrator
    {
        public const string FileName = "ai-config.json";

        /// <summary>Property names written by the legacy <c>AiConfigStorageService</c> (System.Text.Json defaults).</summary>
        public const string ApiKeyProperty = "ApiKey";
        public const string ProviderTypeProperty = "ProviderType";
        public const string ModelNameProperty = "ModelName";
        public const string BaseUrlProperty = "BaseUrl";

        /// <summary>The legacy <c>AiConfiguration.ProviderType</c> default when the property is missing.</summary>
        public const string LegacyDefaultProvider = "OpenAI";

        public const string NotPersistentWarning = "The legacy AI key was kept in ai-config.json because keys can't be stored encrypted on this system.";
        public const string SaveFailedWarning = "The legacy AI key couldn't be moved to encrypted storage; ai-config.json was left unchanged.";
        public const string InvalidKeyWarning = "The legacy AI key didn't look like an API key and was removed from ai-config.json.";
        public const string UnsupportedProviderWarning = "The legacy AI key belongs to a provider the Copilot doesn't use and was removed from ai-config.json.";
        public const string UnreadableFileWarning = "The legacy ai-config.json couldn't be read; it was left unchanged.";
        public const string WriteFailedWarning = "The legacy ai-config.json couldn't be rewritten; the key may still be stored there.";

        private const long MaxFileBytes = 1024 * 1024;

        /// <summary>
        /// Migrates <c>{dataFolder}\ai-config.json</c>. When <paramref name="settings"/> is given, the
        /// legacy <c>ModelName</c> (and <c>BaseUrl</c> for Ollama) is copied into it only when no v1.7
        /// value is saved yet.
        /// </summary>
        public static AiLegacyMigrationResult Migrate(string dataFolder, IAiSecretStore store, AiCopilotSettingsService? settings = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dataFolder) || store == null) return AiLegacyMigrationResult.None;
                var path = Path.Combine(dataFolder, FileName);
                if (!File.Exists(path)) return AiLegacyMigrationResult.None;

                if (new FileInfo(path).Length > MaxFileBytes) return new AiLegacyMigrationResult(false, false, UnreadableFileWarning);

                JsonObject? root;
                try
                {
                    root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject;
                }
                catch (JsonException)
                {
                    root = null;
                }
                if (root == null) return new AiLegacyMigrationResult(false, false, UnreadableFileWarning);

                var providerText = ReadString(root, ProviderTypeProperty) ?? LegacyDefaultProvider;
                var kind = MapProvider(providerText);
                var settingsCopied = settings != null && CopySettings(root, kind, settings);

                var keyProperties = root.Where(p => string.Equals(p.Key, ApiKeyProperty, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToList();
                var key = keyProperties.Select(name => ReadString(root, name)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                if (key == null)
                {
                    return new AiLegacyMigrationResult(false, false, null) { SettingsCopied = settingsCopied };
                }

                var keyMigrated = false;
                string? warning = null;
                if (kind is not AiProviderKind keyKind || keyKind == AiProviderKind.Ollama)
                {
                    warning = UnsupportedProviderWarning;
                }
                else if (!AiSecretValidation.TryNormalize(key, out _, out _))
                {
                    warning = InvalidKeyWarning;
                }
                else if (!store.IsPersistent)
                {
                    // Blanking the file would lose the key at the next launch.
                    if (!store.HasSecret(keyKind)) store.TrySetSecret(keyKind, key, out _);
                    return new AiLegacyMigrationResult(false, false, NotPersistentWarning) { SettingsCopied = settingsCopied };
                }
                else if (!store.HasSecret(keyKind))
                {
                    if (!store.TrySetSecret(keyKind, key, out _))
                    {
                        return new AiLegacyMigrationResult(false, false, SaveFailedWarning) { SettingsCopied = settingsCopied };
                    }
                    keyMigrated = true;
                    System.Diagnostics.Debug.WriteLine("Legacy AI key migrated");
                }

                foreach (var name in keyProperties) root[name] = string.Empty;
                if (!TryWriteAtomic(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })))
                {
                    return new AiLegacyMigrationResult(keyMigrated, false, WriteFailedWarning) { SettingsCopied = settingsCopied };
                }

                return new AiLegacyMigrationResult(keyMigrated, true, warning) { SettingsCopied = settingsCopied };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Legacy AI config migration failed ({ex.GetType().Name}).");
                return new AiLegacyMigrationResult(false, false, UnreadableFileWarning);
            }
        }

        /// <summary>Legacy <c>ProviderType</c> → provider: OpenAI/Azure → OpenAI, Ollama → Ollama, anything else → null.</summary>
        public static AiProviderKind? MapProvider(string? providerType)
        {
            var value = providerType?.Trim() ?? string.Empty;
            if (value.Equals("OpenAI", StringComparison.OrdinalIgnoreCase) || value.Equals("Azure", StringComparison.OrdinalIgnoreCase))
                return AiProviderKind.OpenAI;
            if (value.Equals("Ollama", StringComparison.OrdinalIgnoreCase)) return AiProviderKind.Ollama;
            return null;
        }

        private static bool CopySettings(JsonObject root, AiProviderKind? kind, AiCopilotSettingsService settings)
        {
            if (kind is not AiProviderKind target) return false;
            var copied = false;

            var model = ReadString(root, ModelNameProperty)?.Trim();
            if (!string.IsNullOrEmpty(model) && AiEndpointValidator.ValidateModel(model) == null && !settings.HasSavedModel(target))
            {
                settings.SaveModel(target, model);
                copied = true;
            }

            if (target == AiProviderKind.Ollama)
            {
                var baseUrl = ReadString(root, BaseUrlProperty)?.Trim();
                if (!string.IsNullOrEmpty(baseUrl) && !settings.HasSavedEndpoint(target)
                    && AiEndpointValidator.ValidateEndpoint(target, baseUrl, new List<string>()) == null)
                {
                    settings.SaveEndpoint(target, baseUrl.TrimEnd('/'));
                    copied = true;
                }
            }

            return copied;
        }

        private static string? ReadString(JsonObject root, string name)
        {
            try
            {
                return root[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TryWriteAtomic(string path, string json)
        {
            var tmp = path + ".tmp";
            try
            {
                File.WriteAllText(tmp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tmp, path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Legacy AI config rewrite failed ({ex.GetType().Name}).");
                try
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                catch (Exception)
                {
                    // best effort
                }
                return false;
            }
        }
    }
}
