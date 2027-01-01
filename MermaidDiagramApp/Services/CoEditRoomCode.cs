using System;
using System.Security.Cryptography;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Six-character co-edit room codes from an unambiguous alphabet (no <c>I</c>, <c>O</c>, <c>0</c>, <c>1</c>).
    /// Generated with <see cref="RandomNumberGenerator"/>; typed without the display dash.
    /// </summary>
    public static class CoEditRoomCode
    {
        /// <summary>The 32-character alphabet.</summary>
        public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        /// <summary>Code length.</summary>
        public const int Length = 6;

        /// <summary>A new random code, e.g. <c>K7MQ2P</c>.</summary>
        public static string Generate()
        {
            var chars = new char[Length];
            for (var i = 0; i < Length; i++)
            {
                chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }
            return new string(chars);
        }

        /// <summary>True when <paramref name="code"/> is exactly six alphabet characters (already normalized).</summary>
        public static bool IsValid(string? code)
        {
            if (code == null || code.Length != Length) return false;
            foreach (var c in code)
            {
                if (Alphabet.IndexOf(c) < 0) return false;
            }
            return true;
        }

        /// <summary>Upper-cases and strips dashes and whitespace (<c>k7m-q2p</c> → <c>K7MQ2P</c>); null → empty.</summary>
        public static string Normalize(string? code)
        {
            if (string.IsNullOrEmpty(code)) return string.Empty;
            var builder = new StringBuilder(code.Length);
            foreach (var c in code)
            {
                if (c == '-' || char.IsWhiteSpace(c)) continue;
                builder.Append(char.ToUpperInvariant(c));
            }
            return builder.ToString();
        }

        /// <summary>Display form with a middle dash (<c>K7MQ2P</c> → <c>K7M-Q2P</c>); other input is returned unchanged.</summary>
        public static string Format(string? code)
        {
            var normalized = Normalize(code);
            return IsValid(normalized) ? normalized.Substring(0, 3) + "-" + normalized.Substring(3) : code ?? string.Empty;
        }
    }
}
