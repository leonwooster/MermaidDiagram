using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Strict validation of Visual Style Inspector values (spec §3.2.5) so nothing typed into the
    /// panel can break out of a <c>style</c> / <c>classDef</c> / <c>linkStyle</c> directive.
    /// Colours: <c>#rgb</c>, <c>#rgba</c>, <c>#rrggbb</c>, <c>#rrggbbaa</c>, the 148 CSS named
    /// colours + <c>transparent</c>, <c>rgb()/rgba()</c> and <c>hsl()/hsla()</c> with range checks.
    /// Errors are per field, user-facing, and never echo more than <see cref="MaxEcho"/> characters
    /// of the input. Conventions shared with <see cref="MermaidStyleInspectorService.ApplyStyle"/>:
    /// an empty string field and a <see cref="double.NaN"/> number mean "remove this pair" and are valid.
    /// </summary>
    public static class MermaidStyleValueValidator
    {
        /// <summary>The most input characters an error message repeats.</summary>
        public const int MaxEcho = 40;

        public const double MaxStrokeWidth = 20;
        public const double MaxDashValue = 50;
        public const int MaxDashValues = 6;
        public const double MaxBorderRadius = 50;

        /// <summary>Field names used in <see cref="StyleValidationResult.Errors"/>.</summary>
        public const string FillField = "FillColor";
        public const string StrokeField = "StrokeColor";
        public const string StrokeWidthField = "StrokeWidth";
        public const string DashField = "StrokeDashArray";
        public const string TextColorField = "TextColor";
        public const string FontWeightField = "FontWeight";
        public const string BorderRadiusField = "BorderRadius";
        public const string IconField = "IconId";
        public const string ClassNameField = "ClassName";
        public const string ExtraField = "Extra";

        /// <summary>Twelve theme-neutral swatches shown under every colour field.</summary>
        public static IReadOnlyList<string> CuratedSwatches { get; } = Array.AsReadOnly(new[]
        {
            "#1f6feb", "#0b3d91", "#2da44e", "#116329", "#d29922", "#bf8700",
            "#cf222e", "#8250df", "#e16f24", "#57606a", "#ffffff", "#24292f"
        });

        private static readonly string[] Named =
        {
            "aliceblue", "antiquewhite", "aqua", "aquamarine", "azure", "beige", "bisque", "black", "blanchedalmond", "blue",
            "blueviolet", "brown", "burlywood", "cadetblue", "chartreuse", "chocolate", "coral", "cornflowerblue", "cornsilk", "crimson",
            "cyan", "darkblue", "darkcyan", "darkgoldenrod", "darkgray", "darkgreen", "darkgrey", "darkkhaki", "darkmagenta", "darkolivegreen",
            "darkorange", "darkorchid", "darkred", "darksalmon", "darkseagreen", "darkslateblue", "darkslategray", "darkslategrey", "darkturquoise", "darkviolet",
            "deeppink", "deepskyblue", "dimgray", "dimgrey", "dodgerblue", "firebrick", "floralwhite", "forestgreen", "fuchsia", "gainsboro",
            "ghostwhite", "gold", "goldenrod", "gray", "green", "greenyellow", "grey", "honeydew", "hotpink", "indianred",
            "indigo", "ivory", "khaki", "lavender", "lavenderblush", "lawngreen", "lemonchiffon", "lightblue", "lightcoral", "lightcyan",
            "lightgoldenrodyellow", "lightgray", "lightgreen", "lightgrey", "lightpink", "lightsalmon", "lightseagreen", "lightskyblue", "lightslategray", "lightslategrey",
            "lightsteelblue", "lightyellow", "lime", "limegreen", "linen", "magenta", "maroon", "mediumaquamarine", "mediumblue", "mediumorchid",
            "mediumpurple", "mediumseagreen", "mediumslateblue", "mediumspringgreen", "mediumturquoise", "mediumvioletred", "midnightblue", "mintcream", "mistyrose", "moccasin",
            "navajowhite", "navy", "oldlace", "olive", "olivedrab", "orange", "orangered", "orchid", "palegoldenrod", "palegreen",
            "paleturquoise", "palevioletred", "papayawhip", "peachpuff", "peru", "pink", "plum", "powderblue", "purple", "rebeccapurple",
            "red", "rosybrown", "royalblue", "saddlebrown", "salmon", "sandybrown", "seagreen", "seashell", "sienna", "silver",
            "skyblue", "slateblue", "slategray", "slategrey", "snow", "springgreen", "steelblue", "tan", "teal", "thistle",
            "tomato", "turquoise", "violet", "wheat", "white", "whitesmoke", "yellow", "yellowgreen"
        };

        private static readonly HashSet<string> NamedSet = new(Named, StringComparer.OrdinalIgnoreCase);

        /// <summary>The 148 CSS named colours (lower case, alphabetical); <c>transparent</c> is accepted separately.</summary>
        public static IReadOnlyList<string> NamedColors { get; } = Array.AsReadOnly(Named);

        private static readonly Regex Hex = new(@"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z", RegexOptions.Compiled);

        private static readonly Regex Functional = new(@"^(?<fn>rgba?|hsla?)\((?<args>[^()]*)\)\z", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex Number = new(@"^[0-9]+(?:\.[0-9]+)?\z|^\.[0-9]+\z", RegexOptions.Compiled);

        private static readonly Regex OneDecimal = new(@"^[0-9]{1,3}(?:\.[0-9])?\z", RegexOptions.Compiled);

        private static readonly Regex ClassName = new(@"^[A-Za-z_][A-Za-z0-9_-]{0,63}\z", RegexOptions.Compiled);

        private static readonly Regex IconId = new(@"^[a-z0-9][a-z0-9-]{0,31}:[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.Compiled);

        private static readonly Regex ExtraKey = new(@"^-?[a-z][a-z0-9-]{0,63}\z", RegexOptions.Compiled);

        private static readonly string[] FontWeights = { "normal", "bold", "bolder", "lighter", "100", "200", "300", "400", "500", "600", "700", "800", "900" };

        /// <summary>Characters (and <c>%%</c>) no value may contain; a functional colour may contain <c>,</c>.</summary>
        private static readonly char[] Forbidden = { '\r', '\n', ';', ',', ':', '{', '}', '"', '\'', '`', '<', '>' };

        #region Whole style

        /// <summary>
        /// Validates every set field of <paramref name="style"/>. <paramref name="isKnownIcon"/> is
        /// the icon catalog lookup (null = only the id syntax is checked).
        /// </summary>
        public static StyleValidationResult Validate(MermaidStyle? style, Func<string, bool>? isKnownIcon = null)
        {
            var errors = new List<(string Field, string Message)>();
            if (style == null) return new StyleValidationResult(true, errors);

            AddIfError(errors, FillField, ValidateColor(style.FillColor, "Fill"));
            AddIfError(errors, StrokeField, ValidateColor(style.StrokeColor, "Stroke"));
            AddIfError(errors, StrokeWidthField, ValidateStrokeWidth(style.StrokeWidth));
            AddIfError(errors, DashField, ValidateDashArray(style.StrokeDashArray));
            AddIfError(errors, TextColorField, ValidateColor(style.TextColor, "Text colour"));
            AddIfError(errors, FontWeightField, ValidateFontWeight(style.FontWeight));
            AddIfError(errors, BorderRadiusField, ValidateBorderRadius(style.BorderRadius));
            AddIfError(errors, IconField, ValidateIconId(style.IconId, isKnownIcon));
            foreach (var pair in style.Extra) AddIfError(errors, ExtraField, ValidateExtra(pair.Key, pair.Value));

            return new StyleValidationResult(errors.Count == 0, errors);
        }

        private static void AddIfError(List<(string Field, string Message)> errors, string field, string? message)
        {
            if (message != null) errors.Add((field, message));
        }

        #endregion

        #region Colours

        /// <summary>True when <paramref name="value"/> is an accepted colour (not empty).</summary>
        public static bool IsValidColor(string? value) => !string.IsNullOrEmpty(value) && ValidateColor(value) == null;

        /// <summary>True for <c>#rgb</c>, <c>#rgba</c>, <c>#rrggbb</c> and <c>#rrggbbaa</c>.</summary>
        public static bool IsHexColor(string? value) => value != null && Hex.IsMatch(value);

        /// <summary>
        /// Null when <paramref name="value"/> is null (not set), empty (remove) or an accepted
        /// colour; otherwise the message, prefixed with <paramref name="label"/>.
        /// </summary>
        public static string? ValidateColor(string? value, string label = "Colour")
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (Hex.IsMatch(value)) return null;
            if (value.Equals("transparent", StringComparison.OrdinalIgnoreCase) || NamedSet.Contains(value)) return null;

            var function = Functional.Match(value);
            if (function.Success && IsValidFunctional(function.Groups["fn"].Value.ToLowerInvariant(), function.Groups["args"].Value)) return null;

            return $"{label}: {Echo(value)} isn't a colour. Use #rrggbb, a CSS colour name, rgb() or hsl().";
        }

        private static bool IsValidFunctional(string fn, string args)
        {
            var parts = args.Split(',');
            if (parts.Length is not (3 or 4)) return false;
            var values = parts.Select(p => p.Trim()).ToArray();
            if (values.Any(v => v.Length == 0)) return false;

            var isRgb = fn.StartsWith("rgb", StringComparison.Ordinal);
            for (var i = 0; i < 3; i++)
            {
                var ok = isRgb ? IsRgbChannel(values[i]) : i == 0 ? IsHue(values[i]) : IsPercent(values[i], 100);
                if (!ok) return false;
            }
            return values.Length == 3 || IsAlpha(values[3]);
        }

        private static bool IsRgbChannel(string value) =>
            value.EndsWith('%') ? IsPercent(value, 100) : TryNumber(value, out var n) && n <= 255;

        private static bool IsHue(string value)
        {
            if (value.EndsWith("deg", StringComparison.OrdinalIgnoreCase)) value = value.Substring(0, value.Length - 3);
            return TryNumber(value, out var n) && n <= 360;
        }

        private static bool IsPercent(string value, double max) =>
            value.EndsWith('%') && TryNumber(value.Substring(0, value.Length - 1), out var n) && n <= max;

        private static bool IsAlpha(string value) =>
            value.EndsWith('%') ? IsPercent(value, 100) : TryNumber(value, out var n) && n <= 1;

        /// <summary>A non-negative plain decimal (<c>12</c>, <c>0.5</c>, <c>.5</c>); no sign, exponent or unit.</summary>
        private static bool TryNumber(string value, out double number)
        {
            number = 0;
            return Number.IsMatch(value) && double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number);
        }

        #endregion

        #region Numbers, dashes, weights

        /// <summary>Null when the stroke width is unset, NaN (remove) or 0–20 with at most one decimal.</summary>
        public static string? ValidateStrokeWidth(double? value) =>
            ValidateRange(value, MaxStrokeWidth, "Stroke width", "px");

        /// <summary>Null when the corner radius is unset, NaN (remove) or 0–50 with at most one decimal.</summary>
        public static string? ValidateBorderRadius(double? value) =>
            ValidateRange(value, MaxBorderRadius, "Corner radius", "px");

        private static string? ValidateRange(double? value, double max, string label, string unit)
        {
            if (value == null || double.IsNaN(value.Value)) return null;
            var v = value.Value;
            if (double.IsInfinity(v) || v < 0 || v > max) return $"{label} must be between 0 and {max.ToString(CultureInfo.InvariantCulture)} {unit}.";
            if (System.Math.Abs(v * 10 - System.Math.Round(v * 10)) > 1e-9) return $"{label} can have at most one decimal place.";
            return null;
        }

        /// <summary>
        /// Parses a stroke width typed by the user: <c>2</c>, <c>2.5</c>, <c>2px</c> (0–20, one
        /// decimal). False with a message for <c>-1</c>, <c>21</c>, <c>2em</c> and anything else.
        /// </summary>
        public static bool TryParseStrokeWidth(string? text, out double value, out string? error) =>
            TryParseLength(text, MaxStrokeWidth, "Stroke width", out value, out error);

        /// <summary>Parses a corner radius typed by the user (0–50, optional <c>px</c>).</summary>
        public static bool TryParseBorderRadius(string? text, out double value, out string? error) =>
            TryParseLength(text, MaxBorderRadius, "Corner radius", out value, out error);

        private static bool TryParseLength(string? text, double max, string label, out double value, out string? error)
        {
            value = 0;
            var trimmed = (text ?? string.Empty).Trim();
            if (trimmed.EndsWith("px", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed.Substring(0, trimmed.Length - 2).TrimEnd();
            if (!OneDecimal.IsMatch(trimmed) || !double.TryParse(trimmed, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
            {
                error = $"{label}: {Echo(text ?? string.Empty)} isn't a number of pixels (0–{max.ToString(CultureInfo.InvariantCulture)}).";
                return false;
            }
            error = ValidateRange(value, max, label, "px");
            return error == null;
        }

        /// <summary>Null when the dash array is unset, empty (remove) or 1–6 numbers 0–50 (one decimal) separated by single spaces.</summary>
        public static string? ValidateDashArray(string? value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            var message = $"Dash: {Echo(value)} isn't a dash pattern. Use 1–6 numbers separated by spaces, like 6 4.";
            var parts = value.Split(' ');
            if (parts.Length > MaxDashValues) return message;
            foreach (var part in parts)
            {
                if (!OneDecimal.IsMatch(part) || !double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) || n > MaxDashValue) return message;
            }
            return null;
        }

        /// <summary>Null when the font weight is unset, empty (remove), <c>normal|bold|bolder|lighter</c> or 100–900 by 100.</summary>
        public static string? ValidateFontWeight(string? value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            return FontWeights.Contains(value, StringComparer.OrdinalIgnoreCase)
                ? null
                : $"Font weight: {Echo(value)} isn't a weight. Use normal, bold, bolder, lighter or 100–900.";
        }

        #endregion

        #region Names and icons

        /// <summary>
        /// Null when <paramref name="name"/> is a valid class name (<c>^[A-Za-z_][A-Za-z0-9_-]{0,63}$</c>);
        /// <c>default</c> is refused when <paramref name="forAssignment"/> (it can be defined, not assigned).
        /// </summary>
        public static string? ValidateClassName(string? name, bool forAssignment)
        {
            if (string.IsNullOrEmpty(name)) return "Enter a class name.";
            if (!ClassName.IsMatch(name)) return $"Class name: {Echo(name)} isn't valid. Use letters, digits, _ and - (start with a letter or _).";
            if (forAssignment && name.Equals("default", StringComparison.Ordinal)) return "The default class applies to every node and can't be assigned.";
            return null;
        }

        /// <summary>
        /// Null when the icon id is unset, empty (remove) or <c>pack:name</c> and (when
        /// <paramref name="isKnownIcon"/> is given) known to the icon catalog.
        /// </summary>
        public static string? ValidateIconId(string? value, Func<string, bool>? isKnownIcon = null)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (!IconId.IsMatch(value)) return $"Icon: {Echo(value)} isn't an icon id like aws:lambda.";
            if (isKnownIcon != null)
            {
                bool known;
                try { known = isKnownIcon(value); }
                catch (Exception) { known = false; }
                if (!known) return $"Icon: {Echo(value)} isn't in the installed icon packs.";
            }
            return null;
        }

        /// <summary>Null when an extra CSS pair supplied by the caller is safe to write.</summary>
        public static string? ValidateExtra(string? key, string? value)
        {
            if (key == null || !ExtraKey.IsMatch(key)) return $"Style property {Echo(key ?? string.Empty)} isn't a CSS property name.";
            if (string.IsNullOrEmpty(value)) return $"Style property {key} needs a value.";
            if (IsValidColor(value) || IsSafeValue(value)) return null;
            return $"Style property {key}: {Echo(value)} contains characters that would break the directive.";
        }

        #endregion

        #region Injection guard

        /// <summary>
        /// True when <paramref name="value"/> has none of <c>\r \n %% ; , : { } " ' ` &lt; &gt;</c>
        /// (the characters that would end or corrupt a Mermaid directive).
        /// </summary>
        public static bool IsSafeValue(string? value)
        {
            if (value == null) return true;
            return value.IndexOfAny(Forbidden) < 0 && !value.Contains("%%", StringComparison.Ordinal);
        }

        /// <summary>The input quoted for an error message: at most <see cref="MaxEcho"/> characters, control characters shown as spaces.</summary>
        public static string Echo(string value)
        {
            var text = value ?? string.Empty;
            var cut = text.Length > MaxEcho ? text.Substring(0, MaxEcho - 1) + "…" : text;
            var chars = cut.Select(c => char.IsControl(c) ? ' ' : c).ToArray();
            return "\"" + new string(chars) + "\"";
        }

        #endregion
    }
}
