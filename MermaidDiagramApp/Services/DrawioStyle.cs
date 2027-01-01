using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A draw.io cell style: <c>ellipse;shape=doubleEllipse;whiteSpace=wrap;html=1;</c>. Bare tokens (no <c>=</c>) are
    /// base styles (<see cref="BaseStyles"/>; the first is the shape token draw.io uses, e.g. <c>ellipse</c>, <c>rhombus</c>,
    /// <c>swimlane</c>, <c>text</c>); the rest are ordinal <c>key=value</c> pairs. Parsing keeps the written order,
    /// a repeated key keeps its first position and its last value (draw.io semantics), <c>key=</c> keeps an empty value,
    /// and <see cref="ToString"/> re-serializes as <c>base;k=v;…;</c> so <c>Parse(s).ToString()</c> is stable.
    /// </summary>
    public sealed class DrawioStyle
    {
        /// <summary>Style strings longer than this are truncated before parsing (draw.io styles are tiny).</summary>
        public const int MaxLength = 64 * 1024;

        private readonly List<string> _baseStyles = new();
        private readonly List<KeyValuePair<string, string>> _entries = new();

        public DrawioStyle()
        {
        }

        /// <summary>A style with the bare base token <paramref name="baseStyle"/> (null/empty → none).</summary>
        public DrawioStyle(string? baseStyle)
        {
            if (!string.IsNullOrWhiteSpace(baseStyle)) _baseStyles.Add(baseStyle.Trim());
        }

        /// <summary>Bare tokens in written order.</summary>
        public IReadOnlyList<string> BaseStyles => _baseStyles;

        /// <summary>The first bare token (<c>ellipse</c>, <c>rhombus</c>, <c>swimlane</c>, <c>text</c>, <c>line</c>, …); null when none.</summary>
        public string? BaseStyle => _baseStyles.Count > 0 ? _baseStyles[0] : null;

        /// <summary><c>key=value</c> pairs in written order.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Entries => _entries;

        public int Count => _entries.Count;

        public IEnumerable<string> Keys => _entries.Select(e => e.Key);

        /// <summary><c>shape=…</c> when present, else the base token (so <c>ellipse;</c> and <c>shape=ellipse;</c> both read <c>ellipse</c>).</summary>
        public string? ShapeName
        {
            get
            {
                var shape = Get("shape");
                return !string.IsNullOrEmpty(shape) ? shape : BaseStyle;
            }
        }

        public string? this[string key]
        {
            get => Get(key);
            set
            {
                if (value == null) Remove(key);
                else Set(key, value);
            }
        }

        /// <summary>Parses a style string. Null/blank → an empty style. Never throws.</summary>
        public static DrawioStyle Parse(string? style)
        {
            var result = new DrawioStyle();
            if (string.IsNullOrEmpty(style)) return result;
            if (style.Length > MaxLength) style = style.Substring(0, MaxLength);

            foreach (var raw in style.Split(';'))
            {
                var token = raw.Trim();
                if (token.Length == 0) continue;
                var eq = token.IndexOf('=');
                if (eq < 0)
                {
                    if (!result._baseStyles.Contains(token, StringComparer.Ordinal)) result._baseStyles.Add(token);
                    continue;
                }
                var key = token.Substring(0, eq).Trim();
                if (key.Length == 0) continue;
                result.Set(key, token.Substring(eq + 1).Trim());
            }
            return result;
        }

        /// <summary>The value of <paramref name="key"/> (ordinal, case-sensitive like draw.io); null when absent.</summary>
        public string? Get(string key)
        {
            var index = IndexOf(key);
            return index < 0 ? null : _entries[index].Value;
        }

        public bool Has(string key) => IndexOf(key) >= 0;

        /// <summary>True when <paramref name="token"/> is one of the bare base styles.</summary>
        public bool HasBaseStyle(string token) => _baseStyles.Contains(token, StringComparer.Ordinal);

        /// <summary>True when the key is <c>1</c> (draw.io's boolean true; <c>true</c> is accepted too).</summary>
        public bool IsTrue(string key)
        {
            var value = Get(key);
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The value as an invariant-culture finite number; null when absent or not numeric.</summary>
        public double? GetNumber(string key)
        {
            var value = Get(key);
            if (value != null && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                return number;
            return null;
        }

        /// <summary>Sets <paramref name="key"/> in place (keeps its position) or appends it. Returns this for chaining.</summary>
        public DrawioStyle Set(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Style key must not be empty.", nameof(key));
            key = key.Trim();
            value = Clean(value ?? string.Empty);
            var index = IndexOf(key);
            if (index >= 0) _entries[index] = new KeyValuePair<string, string>(key, value);
            else _entries.Add(new KeyValuePair<string, string>(key, value));
            return this;
        }

        public DrawioStyle Set(string key, double value) => Set(key, FormatNumber(value));

        public DrawioStyle Set(string key, bool value) => Set(key, value ? "1" : "0");

        /// <summary>Sets <paramref name="key"/> only when it is absent.</summary>
        public DrawioStyle SetDefault(string key, string value)
        {
            if (!Has(key)) Set(key, value);
            return this;
        }

        /// <summary>Adds a bare base token (no-op when already present).</summary>
        public DrawioStyle AddBaseStyle(string token)
        {
            token = Clean(token ?? string.Empty).Replace("=", string.Empty).Trim();
            if (token.Length > 0 && !HasBaseStyle(token)) _baseStyles.Add(token);
            return this;
        }

        public bool RemoveBaseStyle(string token) => _baseStyles.Remove(token);

        public bool Remove(string key)
        {
            var index = IndexOf(key);
            if (index < 0) return false;
            _entries.RemoveAt(index);
            return true;
        }

        /// <summary>Appends/overrides every entry and base token of <paramref name="other"/> (later wins).</summary>
        public DrawioStyle Merge(DrawioStyle? other)
        {
            if (other == null) return this;
            foreach (var token in other._baseStyles) AddBaseStyle(token);
            foreach (var entry in other._entries) Set(entry.Key, entry.Value);
            return this;
        }

        public DrawioStyle Clone()
        {
            var copy = new DrawioStyle();
            copy._baseStyles.AddRange(_baseStyles);
            copy._entries.AddRange(_entries);
            return copy;
        }

        /// <summary>A copy without <paramref name="keys"/>.</summary>
        public DrawioStyle Without(IEnumerable<string> keys)
        {
            var drop = new HashSet<string>(keys ?? Array.Empty<string>(), StringComparer.Ordinal);
            var copy = new DrawioStyle();
            copy._baseStyles.AddRange(_baseStyles);
            copy._entries.AddRange(_entries.Where(e => !drop.Contains(e.Key)));
            return copy;
        }

        /// <summary><c>base;k=v;…;</c> in written order (empty string for an empty style).</summary>
        public override string ToString()
        {
            var sb = new StringBuilder();
            foreach (var token in _baseStyles) sb.Append(token).Append(';');
            foreach (var entry in _entries) sb.Append(entry.Key).Append('=').Append(entry.Value).Append(';');
            return sb.ToString();
        }

        /// <summary>
        /// Order-independent form for comparisons/fingerprints: base tokens sorted, then entries sorted by key (ordinal),
        /// <paramref name="ignoreKeys"/> dropped.
        /// </summary>
        public string ToNormalizedString(IEnumerable<string>? ignoreKeys = null)
        {
            var drop = new HashSet<string>(ignoreKeys ?? Array.Empty<string>(), StringComparer.Ordinal);
            var sb = new StringBuilder();
            foreach (var token in _baseStyles.OrderBy(t => t, StringComparer.Ordinal)) sb.Append(token).Append(';');
            foreach (var entry in _entries.Where(e => !drop.Contains(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal))
                sb.Append(entry.Key).Append('=').Append(entry.Value).Append(';');
            return sb.ToString();
        }

        /// <summary>Invariant, round-trippable, at most 2 decimals, no trailing zeros (<c>12</c>, <c>0.5</c>, <c>-3.25</c>).</summary>
        public static string FormatNumber(double value)
        {
            if (!double.IsFinite(value)) return "0";
            var rounded = System.Math.Round(value, 2, MidpointRounding.AwayFromZero);
            if (rounded == 0) rounded = 0; // no "-0"
            return rounded.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private int IndexOf(string key)
        {
            for (var i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].Key, key, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        /// <summary>Values cannot contain the separator; <c>;</c> and line breaks are dropped.</summary>
        private static string Clean(string value) =>
            value.IndexOfAny(new[] { ';', '\r', '\n' }) < 0 ? value : value.Replace(";", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
    }
}
