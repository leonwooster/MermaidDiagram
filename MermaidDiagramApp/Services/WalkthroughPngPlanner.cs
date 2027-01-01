using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Plans a walkthrough PNG sequence export (spec §5.6): one <c>{stem}-step-NN.png</c> per step, the
    /// number 1-based and zero-padded to the width of the total (at least 2 digits), plus the optional
    /// <c>{stem}-notes.md</c>. The host renders each frame with <c>getWalkthroughFrameSvg(i)</c>. Pure.
    /// </summary>
    public static class WalkthroughPngPlanner
    {
        public const int MinScale = 1;
        public const int MaxScale = 4;
        public const int DefaultScale = 2;
        public const int MaxStemLength = 120;

        /// <summary>The frames for <paramref name="document"/> in step order; empty for a walkthrough without steps.</summary>
        public static IReadOnlyList<WalkthroughPngFrame> Plan(WalkthroughDocument document, string? stem, string? folder)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            var safeStem = SanitizeStem(stem);
            var total = document.Steps.Count;
            var width = System.Math.Max(2, total.ToString(CultureInfo.InvariantCulture).Length);
            var frames = new List<WalkthroughPngFrame>(total);
            for (var i = 0; i < total; i++)
            {
                var name = $"{safeStem}-step-{(i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0')}.png";
                var path = string.IsNullOrEmpty(folder) ? name : Path.Combine(folder, name);
                frames.Add(new WalkthroughPngFrame(i, name, path, document.Steps[i].Title));
            }
            return frames;
        }

        /// <summary><c>{stem}-notes.md</c>.</summary>
        public static string NotesFileName(string? stem) => SanitizeStem(stem) + "-notes.md";

        /// <summary>
        /// The notes file: <c># title</c>, the intro notes, then <c>## n. Step title</c> and its notes per step
        /// (LF line endings, one trailing newline).
        /// </summary>
        public static string BuildNotesMarkdown(WalkthroughDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            var sb = new StringBuilder();
            sb.Append("# ").Append(OneLine(document.Title)).Append('\n');
            if (!string.IsNullOrWhiteSpace(document.IntroNotes)) sb.Append('\n').Append(Normalize(document.IntroNotes)).Append('\n');
            for (var i = 0; i < document.Steps.Count; i++)
            {
                var step = document.Steps[i];
                sb.Append('\n').Append("## ").Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(". ").Append(OneLine(step.Title)).Append('\n');
                if (!string.IsNullOrWhiteSpace(step.Notes)) sb.Append('\n').Append(Normalize(step.Notes)).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>The export scale clamped to 1–4 (the <c>Walkthrough.ExportScale</c> setting).</summary>
        public static int ClampScale(int scale) => System.Math.Clamp(scale, MinScale, MaxScale);

        /// <summary>A file-name-safe stem: invalid/control characters → <c>_</c>, trimmed, ≤ 120 characters; <c>diagram</c> when empty.</summary>
        public static string SanitizeStem(string? stem)
        {
            if (string.IsNullOrWhiteSpace(stem)) return "diagram";
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
            var chars = stem.Trim().Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
            var result = new string(chars).Trim().TrimEnd('.');
            if (result.Length > MaxStemLength) result = result.Substring(0, MaxStemLength).TrimEnd();
            return result.Length == 0 || result.All(c => c == '_' || c == '.') ? "diagram" : result;
        }

        private static string OneLine(string? text) =>
            string.IsNullOrWhiteSpace(text) ? string.Empty : string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();

        private static string Normalize(string? text) => (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
    }
}
