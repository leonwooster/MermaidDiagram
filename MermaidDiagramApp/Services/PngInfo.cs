using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Minimal PNG header reader: the pixel size from the IHDR chunk, which the PNG specification
    /// requires to be the first chunk right after the 8-byte signature. Pure, never throws.
    /// </summary>
    public static class PngInfo
    {
        private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>
        /// Reads width and height from <paramref name="png"/>. False (and 0 × 0) when the bytes are
        /// not a PNG, are truncated, or declare a zero / out-of-range size.
        /// </summary>
        public static bool TryReadSize(byte[]? png, out int width, out int height)
        {
            width = 0;
            height = 0;
            // signature (8) + chunk length (4) + "IHDR" (4) + width (4) + height (4)
            if (png == null || png.Length < 24) return false;

            for (var i = 0; i < Signature.Length; i++)
            {
                if (png[i] != Signature[i]) return false;
            }

            if (ReadUInt32(png, 8) != 13) return false;
            if (png[12] != (byte)'I' || png[13] != (byte)'H' || png[14] != (byte)'D' || png[15] != (byte)'R') return false;

            var w = ReadUInt32(png, 16);
            var h = ReadUInt32(png, 20);
            // The spec caps dimensions at 2^31 - 1; zero is invalid
            if (w == 0 || h == 0 || w > int.MaxValue || h > int.MaxValue) return false;

            width = (int)w;
            height = (int)h;
            return true;
        }

        private static uint ReadUInt32(byte[] bytes, int offset) =>
            (uint)bytes[offset] << 24 | (uint)bytes[offset + 1] << 16 | (uint)bytes[offset + 2] << 8 | bytes[offset + 3];
    }
}
