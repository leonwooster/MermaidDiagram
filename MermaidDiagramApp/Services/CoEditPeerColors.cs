using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The 8-slot presence palette. Slots are 1-based (they map to the page CSS variables
    /// <c>--mdd-peer-1</c> … <c>--mdd-peer-8</c>) and are assigned by join order.
    /// </summary>
    public static class CoEditPeerColors
    {
        /// <summary>Number of colour slots.</summary>
        public const int Count = 8;

        /// <summary>Accessible mid-tone colours readable on light and dark backgrounds (slot 1 first).</summary>
        public static IReadOnlyList<string> Palette { get; } = new[]
        {
            "#2F7FE0", "#D9480F", "#2B8A3E", "#AE3EC9", "#C2255C", "#0C8599", "#E67700", "#5F3DC4"
        };

        /// <summary>The slot (1–8) for the zero-based join index <paramref name="n"/>; cycles; negative input is wrapped.</summary>
        public static int ForIndex(int n)
        {
            var mod = n % Count;
            if (mod < 0) mod += Count;
            return mod + 1;
        }

        /// <summary>The palette colour of slot <paramref name="slot"/> (1–8; out-of-range slots wrap).</summary>
        public static string Hex(int slot) => Palette[ForIndex(slot - 1) - 1];
    }
}
