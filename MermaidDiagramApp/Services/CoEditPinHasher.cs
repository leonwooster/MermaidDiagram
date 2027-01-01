using System;
using System.Security.Cryptography;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>A salted PBKDF2 hash of the host PIN, kept only in memory. <see cref="ToString"/> reveals nothing.</summary>
    public sealed class CoEditPinHash
    {
        internal CoEditPinHash(byte[] salt, byte[] hash)
        {
            Salt = salt;
            Hash = hash;
        }

        internal byte[] Salt { get; }
        internal byte[] Hash { get; }

        public override string ToString() => "CoEditPinHash(redacted)";
    }

    /// <summary>
    /// Hashes and verifies co-edit PINs: PBKDF2-SHA256 (static <see cref="Rfc2898DeriveBytes.Pbkdf2(byte[], byte[], int, HashAlgorithmName, int)"/>),
    /// 16-byte random salt, 50,000 iterations, 32-byte output; constant-time comparison with
    /// <see cref="CryptographicOperations.FixedTimeEquals"/>.
    /// </summary>
    public static class CoEditPinHasher
    {
        public const int SaltBytes = 16;
        public const int HashBytes = 32;
        public const int Iterations = 50_000;

        /// <summary>True for 4–8 ASCII digits.</summary>
        public static bool IsValidPin(string? pin)
        {
            if (pin == null || pin.Length < 4 || pin.Length > 8) return false;
            foreach (var c in pin)
            {
                if (c < '0' || c > '9') return false;
            }
            return true;
        }

        /// <summary>Hashes a valid PIN with a fresh salt. Throws <see cref="ArgumentException"/> unless <see cref="IsValidPin"/>.</summary>
        public static CoEditPinHash Hash(string pin)
        {
            if (!IsValidPin(pin)) throw new ArgumentException("The PIN must be 4 to 8 digits.", nameof(pin));
            var salt = RandomNumberGenerator.GetBytes(SaltBytes);
            return new CoEditPinHash(salt, Derive(pin, salt));
        }

        /// <summary>
        /// True when <paramref name="pin"/> matches. Malformed or missing PINs are still run through
        /// PBKDF2 so every attempt costs the same time; never throws.
        /// </summary>
        public static bool Verify(CoEditPinHash? hash, string? pin)
        {
            if (hash == null) return false;
            var candidate = Derive(pin ?? string.Empty, hash.Salt);
            var matches = CryptographicOperations.FixedTimeEquals(candidate, hash.Hash);
            CryptographicOperations.ZeroMemory(candidate);
            return matches && IsValidPin(pin);
        }

        private static byte[] Derive(string pin, byte[] salt)
        {
            var bytes = Encoding.UTF8.GetBytes(pin);
            try
            {
                return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
    }
}
