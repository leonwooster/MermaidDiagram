using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One minimal replacement turning an old text into a new one (common prefix/suffix), used to
    /// apply remote co-edit text through <c>SetSelection</c> + <c>SelectedText</c> so the caret,
    /// scroll position and undo history survive (C26). Never splits a surrogate pair or a CRLF.
    /// </summary>
    public readonly record struct TextPatch(int Start, int Length, string Replacement)
    {
        /// <summary>True when the patch changes nothing.</summary>
        public bool IsEmpty => Length == 0 && string.IsNullOrEmpty(Replacement);

        /// <summary>The minimal single replacement; both null inputs count as empty text.</summary>
        public static TextPatch Compute(string? oldText, string? newText)
        {
            var oldValue = oldText ?? string.Empty;
            var newValue = newText ?? string.Empty;
            if (string.Equals(oldValue, newValue, StringComparison.Ordinal)) return new TextPatch(0, 0, string.Empty);

            var max = System.Math.Min(oldValue.Length, newValue.Length);
            var prefix = 0;
            while (prefix < max && oldValue[prefix] == newValue[prefix]) prefix++;

            // Don't cut between a high and a low surrogate, or between \r and \n
            while (prefix > 0 && (char.IsHighSurrogate(oldValue[prefix - 1]) || IsCrLfSplit(oldValue, newValue, prefix)))
            {
                prefix--;
            }

            var suffix = 0;
            var maxSuffix = max - prefix;
            while (suffix < maxSuffix && oldValue[oldValue.Length - 1 - suffix] == newValue[newValue.Length - 1 - suffix]) suffix++;

            while (suffix > 0 && (char.IsLowSurrogate(oldValue[oldValue.Length - suffix])
                || (oldValue[oldValue.Length - suffix] == '\n' && EndsWithCr(oldValue, oldValue.Length - suffix, newValue, newValue.Length - suffix))))
            {
                suffix--;
            }

            var length = oldValue.Length - prefix - suffix;
            var replacement = newValue.Substring(prefix, newValue.Length - prefix - suffix);
            return new TextPatch(prefix, length, replacement);
        }

        /// <summary>Applies the patch to <paramref name="text"/> (throws on an out-of-range patch).</summary>
        public static string Apply(string? text, TextPatch patch)
        {
            var value = text ?? string.Empty;
            if (patch.Start < 0 || patch.Length < 0 || patch.Start + patch.Length > value.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(patch), "The patch does not fit the text.");
            }
            return string.Concat(value.AsSpan(0, patch.Start), patch.Replacement ?? string.Empty, value.AsSpan(patch.Start + patch.Length));
        }

        /// <summary>
        /// Maps a local caret through the patch: before (or at) the start → unchanged; after the
        /// replaced range → shifted by the length delta; inside it → the end of the replacement.
        /// </summary>
        public static int MapCaret(int caret, TextPatch patch)
        {
            if (caret <= patch.Start) return System.Math.Max(0, caret);
            var replacementLength = patch.Replacement?.Length ?? 0;
            var end = patch.Start + patch.Length;
            if (caret >= end) return caret + replacementLength - patch.Length;
            return patch.Start + replacementLength;
        }

        private static bool IsCrLfSplit(string oldValue, string newValue, int prefix)
        {
            if (oldValue[prefix - 1] != '\r') return false;
            return (prefix < oldValue.Length && oldValue[prefix] == '\n') || (prefix < newValue.Length && newValue[prefix] == '\n');
        }

        private static bool EndsWithCr(string oldValue, int oldIndex, string newValue, int newIndex) =>
            (oldIndex > 0 && oldValue[oldIndex - 1] == '\r') || (newIndex > 0 && newValue[newIndex - 1] == '\r');
    }
}
