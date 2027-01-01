using System;
using System.Buffers.Text;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Passphrase sealing for commentable HTML snapshots (spec §3.5.6, C29). PBKDF2-HMAC-SHA256 derives a
    /// 256-bit key from the NFC-normalized passphrase; AES-GCM (128-bit tag, AAD <c>mdd-snapshot-v1</c>)
    /// encrypts the payload. The envelope is Web Crypto compatible: the viewer page decrypts it with
    /// <c>crypto.subtle</c> (the tag is appended to the ciphertext, as Web Crypto expects).
    /// Key and plaintext byte arrays are zeroed after use; the passphrase string itself can't be zeroed.
    /// </summary>
    public static class SnapshotCrypto
    {
        /// <summary>OWASP 2023 recommendation for PBKDF2-HMAC-SHA256.</summary>
        public const int DefaultIterations = 600_000;

        /// <summary>Lowest iteration count accepted on the public path and by the viewer page.</summary>
        public const int MinIterations = 100_000;

        /// <summary>Highest iteration count accepted (a crafted file can't hang the browser).</summary>
        public const int MaxIterations = 2_000_000;

        public const int SaltSize = 16;
        public const int IvSize = 12;
        public const int TagSize = 16;
        public const int KeySize = 32;

        /// <summary>Envelope format version (<c>"v"</c>).</summary>
        public const int EnvelopeVersion = 1;
        public const string Algorithm = "AES-GCM";
        public const string Kdf = "PBKDF2-SHA256";

        /// <summary>Additional authenticated data bound into every seal.</summary>
        public const string AssociatedDataText = "mdd-snapshot-v1";

        /// <summary>Message for malformed envelopes (same text as the viewer page).</summary>
        public const string DamagedMessage = "This snapshot is damaged.";

        /// <summary>Message for a wrong passphrase or tampered ciphertext (same text as the viewer page).</summary>
        public const string WrongPassphraseMessage = "That passphrase didn't unlock this snapshot.";

        /// <summary>Largest envelope accepted by <see cref="Open"/>/<see cref="TryOpen"/> (payload cap + base64 overhead).</summary>
        internal const int MaxEnvelopeChars = 16 * 1024 * 1024;

        private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes(AssociatedDataText);

        /// <summary>
        /// Seals <paramref name="plaintext"/> with a fresh random salt and IV and returns the envelope JSON.
        /// Throws <see cref="ArgumentOutOfRangeException"/> when <paramref name="iterations"/> is outside
        /// <see cref="MinIterations"/>–<see cref="MaxIterations"/>, and <see cref="ArgumentException"/> for an empty passphrase.
        /// </summary>
        public static string Seal(string plaintext, string passphrase, int iterations = DefaultIterations)
        {
            if (iterations < MinIterations || iterations > MaxIterations)
            {
                throw new ArgumentOutOfRangeException(nameof(iterations), iterations,
                    $"Iterations must be between {MinIterations} and {MaxIterations}.");
            }

            var salt = new byte[SaltSize];
            var iv = new byte[IvSize];
            RandomNumberGenerator.Fill(salt);
            RandomNumberGenerator.Fill(iv);
            return Seal(plaintext, passphrase, iterations, salt, iv);
        }

        /// <summary>
        /// Deterministic seal for tests and known-answer vectors. Iteration counts below
        /// <see cref="MinIterations"/> are allowed here only (must still be ≥ 1 and ≤ <see cref="MaxIterations"/>).
        /// </summary>
        internal static string Seal(string plaintext, string passphrase, int iterations, byte[] salt, byte[] iv)
        {
            if (plaintext == null) throw new ArgumentNullException(nameof(plaintext));
            if (string.IsNullOrEmpty(passphrase)) throw new ArgumentException("A passphrase is required.", nameof(passphrase));
            if (iterations < 1 || iterations > MaxIterations) throw new ArgumentOutOfRangeException(nameof(iterations));
            if (salt == null || salt.Length != SaltSize) throw new ArgumentException($"Salt must be {SaltSize} bytes.", nameof(salt));
            if (iv == null || iv.Length != IvSize) throw new ArgumentException($"IV must be {IvSize} bytes.", nameof(iv));

            var plainBytes = Encoding.UTF8.GetBytes(plaintext);
            var key = DeriveKey(passphrase, salt, iterations);
            var output = new byte[plainBytes.Length + TagSize];
            try
            {
                using var aes = new AesGcm(key, TagSize);
                aes.Encrypt(iv, plainBytes, output.AsSpan(0, plainBytes.Length), output.AsSpan(plainBytes.Length, TagSize), AssociatedData);
                return WriteEnvelope(iterations, salt, iv, output);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }

        /// <summary>
        /// Opens an envelope. Throws <see cref="FormatException"/> (<see cref="DamagedMessage"/>) for a malformed
        /// envelope or an iteration count outside the accepted range, and <see cref="CryptographicException"/>
        /// (<see cref="WrongPassphraseMessage"/>) for a wrong passphrase or tampered data.
        /// </summary>
        public static string Open(string envelopeJson, string passphrase)
        {
            if (!TryOpenCore(envelopeJson, passphrase, MinIterations, out var plaintext, out var damaged))
            {
                if (damaged) throw new FormatException(DamagedMessage);
                throw new CryptographicException(WrongPassphraseMessage);
            }
            return plaintext!;
        }

        /// <summary>Non-throwing <see cref="Open"/>; <paramref name="error"/> is one of the two user-facing messages.</summary>
        public static bool TryOpen(string? envelopeJson, string? passphrase, out string? plaintext, out string? error)
            => TryOpen(envelopeJson, passphrase, MinIterations, out plaintext, out error);

        /// <summary>Test overload: accepts envelopes sealed with fewer than <see cref="MinIterations"/> iterations.</summary>
        internal static bool TryOpen(string? envelopeJson, string? passphrase, int minIterations, out string? plaintext, out string? error)
        {
            if (TryOpenCore(envelopeJson, passphrase, minIterations, out plaintext, out var damaged))
            {
                error = null;
                return true;
            }
            error = damaged ? DamagedMessage : WrongPassphraseMessage;
            return false;
        }

        /// <summary>Parsed envelope fields (no secrets).</summary>
        internal sealed record SnapshotEnvelope(int Version, string Alg, string Kdf, int Iterations, byte[] Salt, byte[] Iv, byte[] CipherTextWithTag);

        /// <summary>
        /// Strictly parses an envelope: <c>v == 1</c>, known <c>alg</c>/<c>kdf</c>, <c>iter</c> in
        /// [<paramref name="minIterations"/>, <see cref="MaxIterations"/>], canonical base64, exact salt/IV sizes, ct ≥ tag size.
        /// </summary>
        internal static bool TryParseEnvelope(string? envelopeJson, int minIterations, out SnapshotEnvelope? envelope)
        {
            envelope = null;
            if (string.IsNullOrWhiteSpace(envelopeJson) || envelopeJson.Length > MaxEnvelopeChars) return false;
            try
            {
                using var doc = JsonDocument.Parse(envelopeJson);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != EnvelopeVersion) return false;
                if (!root.TryGetProperty("alg", out var alg) || alg.ValueKind != JsonValueKind.String || alg.GetString() != Algorithm) return false;
                if (!root.TryGetProperty("kdf", out var kdf) || kdf.ValueKind != JsonValueKind.String || kdf.GetString() != Kdf) return false;
                if (!root.TryGetProperty("iter", out var iterEl) || iterEl.ValueKind != JsonValueKind.Number || !iterEl.TryGetInt32(out var iter)) return false;
                if (iter < System.Math.Max(1, minIterations) || iter > MaxIterations) return false;
                if (!TryGetBase64(root, "salt", out var salt) || salt.Length != SaltSize) return false;
                if (!TryGetBase64(root, "iv", out var iv) || iv.Length != IvSize) return false;
                if (!TryGetBase64(root, "ct", out var ct) || ct.Length < TagSize) return false;
                envelope = new SnapshotEnvelope(version, Algorithm, Kdf, iter, salt, iv, ct);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>True when the text parses as a well-formed envelope within the public iteration range.</summary>
        public static bool IsWellFormedEnvelope(string? envelopeJson) => TryParseEnvelope(envelopeJson, MinIterations, out _);

        private static bool TryOpenCore(string? envelopeJson, string? passphrase, int minIterations, out string? plaintext, out bool damaged)
        {
            plaintext = null;
            damaged = false;
            if (!TryParseEnvelope(envelopeJson, minIterations, out var env) || env == null)
            {
                damaged = true;
                return false;
            }
            if (string.IsNullOrEmpty(passphrase)) return false;

            var ctLength = env.CipherTextWithTag.Length - TagSize;
            var key = DeriveKey(passphrase, env.Salt, env.Iterations);
            var plainBytes = new byte[ctLength];
            try
            {
                using var aes = new AesGcm(key, TagSize);
                aes.Decrypt(env.Iv, env.CipherTextWithTag.AsSpan(0, ctLength), env.CipherTextWithTag.AsSpan(ctLength, TagSize), plainBytes, AssociatedData);
                plaintext = new UTF8Encoding(false, true).GetString(plainBytes);
                return true;
            }
            catch (CryptographicException)
            {
                // Wrong passphrase or tampered ciphertext/tag/AAD: indistinguishable by design.
                return false;
            }
            catch (ArgumentException)
            {
                // Decrypted bytes are not valid UTF-8 (can't happen for our own seals).
                damaged = true;
                return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }

        /// <summary>PBKDF2-HMAC-SHA256 over the UTF-8 bytes of the NFC-normalized passphrase.</summary>
        internal static byte[] DeriveKey(string passphrase, byte[] salt, int iterations)
        {
            var passBytes = Encoding.UTF8.GetBytes(passphrase.Normalize(NormalizationForm.FormC));
            try
            {
                return Rfc2898DeriveBytes.Pbkdf2(passBytes, salt, iterations, HashAlgorithmName.SHA256, KeySize);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passBytes);
            }
        }

        private static string WriteEnvelope(int iterations, byte[] salt, byte[] iv, byte[] ciphertextWithTag)
        {
            using var stream = new MemoryStream();
            // The envelope holds only fixed ASCII names and base64, so relaxed escaping is safe and keeps
            // '+' readable (it can't contain '<', '>' or '&'; the snapshot builder re-checks for "</").
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("v", EnvelopeVersion);
                writer.WriteString("alg", Algorithm);
                writer.WriteString("kdf", Kdf);
                writer.WriteNumber("iter", iterations);
                writer.WriteString("salt", Convert.ToBase64String(salt));
                writer.WriteString("iv", Convert.ToBase64String(iv));
                writer.WriteString("ct", Convert.ToBase64String(ciphertextWithTag));
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static bool TryGetBase64(JsonElement root, string name, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String) return false;
            var text = el.GetString();
            if (string.IsNullOrEmpty(text) || text.Length % 4 != 0) return false;
            var utf8 = Encoding.ASCII.GetBytes(text);
            if (!Base64.IsValid(utf8)) return false;
            foreach (var c in text)
            {
                // Whitespace is tolerated by Base64.IsValid but not by the viewer; reject it here too.
                if (char.IsWhiteSpace(c)) return false;
            }
            try
            {
                bytes = Convert.FromBase64String(text);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }
    }
}
