using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Round-trip metadata (C25, spec §5.5 step 2). The root <c>&lt;object id="0"&gt;</c> carries <c>mdd-version</c>,
    /// <c>mdd-type</c>, <c>mdd-source</c>, <c>mdd-fingerprint</c>, <c>mdd-header</c>, <c>mdd-classdefs</c>; every exported
    /// cell carries <c>mdd-id</c>/<c>mdd-kind</c> (and optional <c>mdd-shape</c>, …). The fingerprint is a SHA-256 over the
    /// cells sorted by id (id, parent, vertex/edge, source, target, normalized label, normalized style without
    /// geometry/position keys), so moving or resizing shapes in draw.io keeps it, and any structural/label/style edit changes it.
    /// </summary>
    public static class DrawioRoundTripMetadata
    {
        public const string CurrentVersion = "1";

        public const string VersionAttribute = "mdd-version";
        public const string TypeAttribute = "mdd-type";
        public const string SourceAttribute = "mdd-source";
        public const string FingerprintAttribute = "mdd-fingerprint";
        public const string HeaderAttribute = "mdd-header";
        public const string ClassDefsAttribute = "mdd-classdefs";

        public const string IdAttribute = "mdd-id";
        public const string KindAttribute = "mdd-kind";
        public const string ShapeAttribute = "mdd-shape";
        public const string DirectionAttribute = "mdd-direction";
        public const string IconAttribute = "mdd-icon";
        public const string DescriptionAttribute = "mdd-desc";
        public const string AutonumberAttribute = "mdd-autonumber";

        /// <summary>Prefix shared by every metadata attribute.</summary>
        public const string Prefix = "mdd-";

        /// <summary>Largest <c>mdd-source</c> written/accepted (characters).</summary>
        public const int MaxSourceChars = 2 * 1024 * 1024;

        /// <summary>
        /// Style keys that only describe position, size or routing; ignored by the fingerprint so moving boxes or
        /// re-routing connectors in draw.io keeps the round-trip shortcut.
        /// </summary>
        public static readonly IReadOnlyList<string> GeometryStyleKeys = new[]
        {
            "exitX", "exitY", "exitDx", "exitDy", "exitPerimeter",
            "entryX", "entryY", "entryDx", "entryDy", "entryPerimeter",
            "points", "rotation", "jettySize", "sourcePortConstraint", "targetPortConstraint",
            "elbow", "orthogonalLoop"
        };

        /// <summary>
        /// SHA-256 (lowercase hex) over the page's non-root cells sorted by id (ordinal). The root cell (which stores the
        /// fingerprint itself) and wrapper attributes are excluded; geometry is never part of it.
        /// </summary>
        public static string Fingerprint(DrawioPage page)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            var sb = new StringBuilder();
            foreach (var cell in page.Cells.Where(c => c.ParentId != null).OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                Append(sb, cell.Id);
                Append(sb, cell.ParentId);
                Append(sb, cell.IsVertex ? "v" : cell.IsEdge ? "e" : "-");
                Append(sb, cell.IsEdge ? cell.SourceId : null);
                Append(sb, cell.IsEdge ? cell.TargetId : null);
                Append(sb, DrawioLabelText.ToPlainText(cell.Value, DrawioLabelText.IsHtml(cell.Style)));
                Append(sb, NormalizeStyle(cell.Style));
                sb.Append('\n');
            }
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>The style in sorted order without <see cref="GeometryStyleKeys"/>.</summary>
        public static string NormalizeStyle(DrawioStyle? style) =>
            style == null ? string.Empty : style.ToNormalizedString(GeometryStyleKeys);

        /// <summary>Reads the root metadata; null when the page has no root cell or no <c>mdd-</c> attributes on it.</summary>
        public static DrawioRoundTripInfo? Read(DrawioPage page)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            var root = page.RootCell;
            if (root == null || !root.Attributes.Keys.Any(k => k.StartsWith(Prefix, StringComparison.Ordinal))) return null;
            return new DrawioRoundTripInfo
            {
                Version = root.GetAttribute(VersionAttribute) ?? CurrentVersion,
                Type = root.GetAttribute(TypeAttribute),
                Source = root.GetAttribute(SourceAttribute),
                Fingerprint = root.GetAttribute(FingerprintAttribute),
                Header = root.GetAttribute(HeaderAttribute),
                ClassDefs = root.GetAttribute(ClassDefsAttribute)
            };
        }

        /// <summary>
        /// Writes <paramref name="info"/> onto the root cell (creating it when missing), computing the fingerprint from the
        /// page's current cells (call after all cells are added). Returns the fingerprint.
        /// </summary>
        public static string Apply(DrawioPage page, DrawioRoundTripInfo info)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            if (info == null) throw new ArgumentNullException(nameof(info));
            var root = page.RootCell;
            if (root == null)
            {
                root = new DrawioCell("0");
                page.Cells.Insert(0, root);
            }
            var fingerprint = Fingerprint(page);
            root.IsWrapped = true;
            root.SetAttribute(VersionAttribute, string.IsNullOrEmpty(info.Version) ? CurrentVersion : info.Version);
            root.SetAttribute(TypeAttribute, info.Type);
            var source = info.Source;
            if (source != null && source.Length > MaxSourceChars) source = null;
            root.SetAttribute(SourceAttribute, source);
            root.SetAttribute(FingerprintAttribute, fingerprint);
            root.SetAttribute(HeaderAttribute, info.Header);
            root.SetAttribute(ClassDefsAttribute, info.ClassDefs);
            return fingerprint;
        }

        /// <summary>
        /// The stored Mermaid source when the page is unchanged since export (metadata present, version known, fingerprint
        /// equal to the recomputed one); otherwise null.
        /// </summary>
        public static string? TryGetUnchangedSource(DrawioPage page)
        {
            var info = Read(page);
            if (info == null || string.IsNullOrEmpty(info.Source) || string.IsNullOrEmpty(info.Fingerprint)) return null;
            if (!string.Equals(info.Version, CurrentVersion, StringComparison.Ordinal)) return null;
            return string.Equals(info.Fingerprint, Fingerprint(page), StringComparison.OrdinalIgnoreCase) ? info.Source : null;
        }

        /// <summary>True when <see cref="TryGetUnchangedSource"/> would return the source.</summary>
        public static bool IsUnchanged(DrawioPage page) => TryGetUnchangedSource(page) != null;

        /// <summary>
        /// Encodes <c>classDef</c>s as one <c>name style</c> pair per line (<c>s1 fill:#f9f,stroke:#333</c>); names/styles
        /// with line breaks are skipped.
        /// </summary>
        public static string EncodeClassDefs(IEnumerable<KeyValuePair<string, string>> classDefs)
        {
            if (classDefs == null) return string.Empty;
            var lines = new List<string>();
            foreach (var pair in classDefs)
            {
                var name = (pair.Key ?? string.Empty).Trim();
                var style = (pair.Value ?? string.Empty).Trim();
                if (name.Length == 0 || name.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0 || style.IndexOfAny(new[] { '\r', '\n' }) >= 0) continue;
                lines.Add(style.Length == 0 ? name : name + " " + style);
            }
            return string.Join("\n", lines);
        }

        /// <summary>Inverse of <see cref="EncodeClassDefs"/>, in written order; malformed lines skipped, later duplicates win.</summary>
        public static IReadOnlyList<KeyValuePair<string, string>> DecodeClassDefs(string? encoded)
        {
            var result = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrWhiteSpace(encoded)) return result;
            foreach (var raw in encoded.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var space = line.IndexOfAny(new[] { ' ', '\t' });
                var name = space < 0 ? line : line.Substring(0, space);
                var style = space < 0 ? string.Empty : line.Substring(space + 1).Trim();
                var existing = result.FindIndex(p => p.Key == name);
                if (existing >= 0) result[existing] = new KeyValuePair<string, string>(name, style);
                else result.Add(new KeyValuePair<string, string>(name, style));
            }
            return result;
        }

        /// <summary>
        /// A deterministic 8-hex-digit hash for ids such as the <c>&lt;diagram id="mdd-…"&gt;</c> attribute.
        /// </summary>
        public static string ShortHash(string text)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty));
            return Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
        }

        private static void Append(StringBuilder sb, string? value)
        {
            // Length-prefixed so field boundaries can't be forged by content.
            if (value == null)
            {
                sb.Append("-1:");
                return;
            }
            sb.Append(value.Length).Append(':').Append(value).Append('|');
        }
    }
}
