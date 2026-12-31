using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Stores the BYOK API keys of the AI Copilot (spec §3.1.4). Keys never go to settings.json,
    /// session.json, logs or UI text. Implementations never throw.
    /// </summary>
    public interface IAiSecretStore
    {
        /// <summary>False for a session-only (in-memory) store: keys are lost when the app closes.</summary>
        bool IsPersistent { get; }

        bool HasSecret(AiProviderKind kind);

        /// <summary>The key for <paramref name="kind"/>; null when none is saved or it is unreadable. Never throws.</summary>
        string? GetSecret(AiProviderKind kind);

        /// <summary>
        /// Validates (trim; 8–512 printable ASCII characters) and stores the key. On failure
        /// <paramref name="error"/> is a user-facing message that never echoes the key.
        /// </summary>
        bool TrySetSecret(AiProviderKind kind, string secret, out string? error);

        /// <summary>Removes the key; true when one was removed.</summary>
        bool RemoveSecret(AiProviderKind kind);

        /// <summary>Raised after a key was added, replaced or removed.</summary>
        event EventHandler? Changed;
    }

    /// <summary>Encryption seam of <see cref="ProtectedFileAiSecretStore"/> (DPAPI on Windows, a fake in tests).</summary>
    public interface IAiDataProtector
    {
        byte[] Protect(byte[] plaintext, byte[] entropy);

        /// <summary>Throws <see cref="System.Security.Cryptography.CryptographicException"/> when the data is unreadable.</summary>
        byte[] Unprotect(byte[] protectedData, byte[] entropy);
    }

    /// <summary>API key validation shared by every <see cref="IAiSecretStore"/>. Messages never echo the key.</summary>
    public static class AiSecretValidation
    {
        public const int MinLength = 8;
        public const int MaxLength = 512;

        public const string EmptyMessage = "Enter an API key.";
        public const string InvalidCharactersMessage = "That doesn't look like an API key (unexpected characters).";
        public const string LengthMessage = "That doesn't look like an API key (it must be 8 to 512 characters long).";

        /// <summary>Trims <paramref name="secret"/> and checks its length and characters (printable ASCII 0x21–0x7E).</summary>
        public static bool TryNormalize(string? secret, out string normalized, out string? error)
        {
            normalized = string.Empty;
            var trimmed = secret?.Trim() ?? string.Empty;
            if (trimmed.Length == 0)
            {
                error = EmptyMessage;
                return false;
            }

            foreach (var c in trimmed)
            {
                if (c < '\x21' || c > '\x7E')
                {
                    error = InvalidCharactersMessage;
                    return false;
                }
            }

            if (trimmed.Length < MinLength || trimmed.Length > MaxLength)
            {
                error = LengthMessage;
                return false;
            }

            normalized = trimmed;
            error = null;
            return true;
        }
    }

    /// <summary>
    /// Session-only key store: used on non-Windows hosts (tests) and when DPAPI is unavailable at
    /// startup. Keys are lost when the app closes.
    /// </summary>
    public sealed class InMemoryAiSecretStore : IAiSecretStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<AiProviderKind, string> _keys = new();

        public bool IsPersistent => false;

        public event EventHandler? Changed;

        public bool HasSecret(AiProviderKind kind)
        {
            lock (_gate) return _keys.ContainsKey(kind);
        }

        public string? GetSecret(AiProviderKind kind)
        {
            lock (_gate) return _keys.TryGetValue(kind, out var value) ? value : null;
        }

        public bool TrySetSecret(AiProviderKind kind, string secret, out string? error)
        {
            if (!Enum.IsDefined(kind))
            {
                error = "Unknown AI provider.";
                return false;
            }
            if (!AiSecretValidation.TryNormalize(secret, out var normalized, out error)) return false;

            lock (_gate) _keys[kind] = normalized;
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public bool RemoveSecret(AiProviderKind kind)
        {
            bool removed;
            lock (_gate) removed = _keys.Remove(kind);
            if (removed) Changed?.Invoke(this, EventArgs.Empty);
            return removed;
        }
    }

    /// <summary>Creates the app's <see cref="IAiSecretStore"/> singleton.</summary>
    public static class AiSecretStoreFactory
    {
        public const string FileName = ProtectedFileAiSecretStore.DefaultFileName;

        /// <summary>
        /// Windows: <see cref="ProtectedFileAiSecretStore"/> over DPAPI at
        /// <c>{LocalDataPath}\</c><see cref="ProtectedFileAiSecretStore.DefaultFileName"/>. If DPAPI or the data folder fails at startup, or on
        /// any other OS: <see cref="InMemoryAiSecretStore"/>. Never throws.
        /// </summary>
        public static IAiSecretStore CreateDefault()
        {
            if (!OperatingSystem.IsWindows()) return new InMemoryAiSecretStore();

            try
            {
                var path = Path.Combine(AppEnvironment.LocalDataPath, FileName);
                return CreateWithFallback(path, new DpapiAiDataProtector());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AI key storage unavailable ({ex.GetType().Name}); keys are kept for this session only.");
                return new InMemoryAiSecretStore();
            }
        }

        /// <summary>
        /// A file store over <paramref name="protector"/> after a protect/unprotect self-test; an
        /// in-memory store when the self-test or construction throws. Never throws.
        /// </summary>
        public static IAiSecretStore CreateWithFallback(string filePath, IAiDataProtector protector)
        {
            try
            {
                var probe = Encoding.UTF8.GetBytes("probe");
                var entropy = ProtectedFileAiSecretStore.GetEntropy();
                var roundTrip = protector.Unprotect(protector.Protect(probe, entropy), entropy);
                if (!roundTrip.AsSpan().SequenceEqual(probe)) throw new InvalidOperationException("Protector self-test failed.");
                return new ProtectedFileAiSecretStore(filePath, protector);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AI key storage unavailable ({ex.GetType().Name}); keys are kept for this session only.");
                return new InMemoryAiSecretStore();
            }
        }
    }
}
