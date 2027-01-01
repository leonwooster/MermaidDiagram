using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// How strict <see cref="SvgSanitizer"/> is. <see cref="Icon"/> (local icon packs) keeps drawing
    /// elements only; <see cref="Snapshot"/> (rendered Mermaid diagrams for snapshots and publish
    /// targets) also keeps Mermaid's <c>&lt;style&gt;</c> (filtered), <c>data-*</c> attributes,
    /// data-URI images and simple XHTML labels inside <c>&lt;foreignObject&gt;</c>.
    /// </summary>
    public enum SvgSanitizeProfile { Icon, Snapshot }

    /// <summary>
    /// Outcome of <see cref="SvgSanitizer.Sanitize"/>. <paramref name="Svg"/> is the re-serialized,
    /// allowlisted document (null on failure); <paramref name="Removed"/> lists what was dropped
    /// (human-readable, e.g. "&lt;script&gt; element"); <paramref name="Error"/> says why the input
    /// was rejected.
    /// </summary>
    public sealed record SvgSanitizeResult(bool Success, string? Svg, IReadOnlyList<string> Removed, string? Error);

    /// <summary>
    /// XML allowlist sanitizer for untrusted SVG (spec §3.3.5, C18). Parses with <see cref="XmlReader"/>
    /// (DTDs prohibited, no resolver, size caps) and re-emits only allowlisted elements, attributes and
    /// CSS with <see cref="XmlWriter"/>: a rewrite, not a blocklist strip. Everything else is dropped
    /// with its subtree and recorded. Pure and thread-safe; never throws.
    /// </summary>
    public static class SvgSanitizer
    {
        public const string SvgNamespace = "http://www.w3.org/2000/svg";
        public const string XLinkNamespace = "http://www.w3.org/1999/xlink";
        public const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";
        private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
        private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

        /// <summary>Icon profile input cap (characters).</summary>
        public const int MaxIconCharacters = 256 * 1024;

        /// <summary>Snapshot profile input cap (characters).</summary>
        public const int MaxSnapshotCharacters = 8 * 1024 * 1024;

        /// <summary>Largest data-URI image kept in the Snapshot profile (characters of the attribute value).</summary>
        public const int MaxDataImageCharacters = 1024 * 1024;

        /// <summary>Deepest element nesting accepted.</summary>
        public const int MaxDepth = 256;

        /// <summary>Prefix of ids kept (renamed) by the Icon profile: <c>mddi-&lt;hash8&gt;-</c>.</summary>
        public const string IconIdPrefix = "mddi-";

        private const int MaxRemovedEntries = 100;

        private static readonly HashSet<string> CommonElements = new(StringComparer.Ordinal)
        {
            "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "textPath",
            "defs", "symbol", "use", "title", "desc", "linearGradient", "radialGradient", "stop", "clipPath", "mask",
            "pattern", "marker"
        };

        /// <summary>Snapshot-only extras (besides style/image/foreignObject/a, handled specially): drop-shadow filters.</summary>
        private static readonly HashSet<string> SnapshotFilterElements = new(StringComparer.Ordinal)
        {
            "filter", "feGaussianBlur", "feOffset", "feFlood", "feComposite", "feMerge", "feMergeNode", "feBlend",
            "feColorMatrix", "feDropShadow"
        };

        private static readonly HashSet<string> XhtmlElements = new(StringComparer.Ordinal)
        {
            "div", "span", "p", "br", "b", "i", "em", "strong", "code", "small", "sub", "sup"
        };

        /// <summary>Presentation / geometry attributes (no namespace) allowed in both profiles.</summary>
        private static readonly HashSet<string> CommonAttributes = new(StringComparer.Ordinal)
        {
            "d", "x", "y", "x1", "y1", "x2", "y2", "cx", "cy", "r", "rx", "ry", "fx", "fy", "fr", "dx", "dy", "rotate",
            "width", "height", "points", "viewBox", "preserveAspectRatio", "transform", "pathLength",
            "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-dasharray", "stroke-dashoffset",
            "stroke-miterlimit", "stroke-opacity", "fill-opacity", "fill-rule", "clip-rule", "opacity", "color",
            "class", "id", "style", "font-family", "font-size", "font-weight", "font-style", "text-anchor",
            "dominant-baseline", "alignment-baseline", "baseline-shift", "letter-spacing", "word-spacing", "text-decoration",
            "textLength", "lengthAdjust", "startOffset", "offset", "stop-color", "stop-opacity", "gradientUnits",
            "gradientTransform", "spreadMethod", "markerWidth", "markerHeight", "markerUnits", "refX", "refY", "orient",
            "clip-path", "clipPathUnits", "mask", "maskUnits", "maskContentUnits", "patternUnits", "patternContentUnits",
            "patternTransform", "marker-start", "marker-mid", "marker-end", "visibility", "display", "overflow",
            "vector-effect", "paint-order", "pointer-events", "shape-rendering", "text-rendering", "role", "name", "version"
        };

        private static readonly HashSet<string> SnapshotFilterAttributes = new(StringComparer.Ordinal)
        {
            "filter", "filterUnits", "primitiveUnits", "in", "in2", "result", "stdDeviation", "flood-color", "flood-opacity",
            "operator", "mode", "values", "type", "k1", "k2", "k3", "k4"
        };

        private static readonly Regex DataImage = new(@"^data:image/(png|jpeg|gif|webp);base64,[A-Za-z0-9+/=\s]+$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

        private static readonly Regex UrlReference = new(@"url\(\s*(['""]?)#([^'"")\s]+)\1\s*\)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex IdPrefixed = new(@"^mddi-[0-9a-f]{8}-", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex Number = new(@"^\s*(\d+(?:\.\d+)?)\s*(px)?\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// Sanitizes <paramref name="svg"/> with <paramref name="profile"/>. A DOCTYPE, any parse error,
        /// a non-<c>&lt;svg&gt;</c> root, an empty or oversized input gives <c>Success = false</c>.
        /// </summary>
        public static SvgSanitizeResult Sanitize(string? svg, SvgSanitizeProfile profile)
        {
            var removed = new List<string>();
            try
            {
                if (!TryBuildSanitizedTree(svg, profile, removed, out var root, out var error))
                {
                    return new SvgSanitizeResult(false, null, removed, error);
                }
                return new SvgSanitizeResult(true, Serialize(root!, fragment: false), removed, null);
            }
            catch (Exception ex)
            {
                // Defensive: the pipeline is exception-free by design; never let one escape.
                return new SvgSanitizeResult(false, null, removed, "The SVG could not be sanitized: " + ex.GetType().Name);
            }
        }

        /// <summary>
        /// Splits an already sanitized Icon-profile SVG into its root <c>viewBox</c> (null when absent)
        /// and the serialized children (no namespace declarations), as stored in
        /// <see cref="Models.IconDefinition.SvgBody"/>. False when the text is not a parsable SVG.
        /// </summary>
        internal static bool TrySplitIcon(string? sanitizedSvg, out string? viewBox, out string body)
        {
            viewBox = null;
            body = string.Empty;
            try
            {
                if (!TryParse(sanitizedSvg, MaxIconCharacters, out var root, out _)) return false;
                viewBox = root!.Attributes.FirstOrDefault(a => a.Namespace.Length == 0 && a.LocalName == "viewBox")?.Value;
                body = SerializeChildren(root);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        #region Tree

        private abstract class Node { }

        private sealed class TextNode : Node
        {
            public TextNode(string text) => Text = text;
            public string Text { get; set; }
        }

        private sealed class Attr
        {
            public Attr(string ns, string prefix, string localName, string value)
            {
                Namespace = ns;
                Prefix = prefix;
                LocalName = localName;
                Value = value;
            }

            public string Namespace { get; }
            public string Prefix { get; }
            public string LocalName { get; set; }
            public string Value { get; set; }
        }

        private sealed class Element : Node
        {
            public Element(string ns, string localName)
            {
                Namespace = ns;
                LocalName = localName;
            }

            public string Namespace { get; set; }
            public string LocalName { get; }
            public List<Attr> Attributes { get; } = new();
            public List<Node> Children { get; } = new();
            public bool DeclaresXLink { get; set; }
        }

        #endregion

        #region Parse

        private static bool TryParse(string? svg, int maxCharacters, out Element? root, out string? error)
        {
            root = null;
            error = null;
            if (string.IsNullOrWhiteSpace(svg))
            {
                error = "The SVG is empty.";
                return false;
            }
            if (svg.Length > maxCharacters)
            {
                error = $"The SVG is larger than {maxCharacters / 1024} KB.";
                return false;
            }

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = maxCharacters,
                MaxCharactersFromEntities = 1024,
                IgnoreProcessingInstructions = true,
                IgnoreComments = true,
                IgnoreWhitespace = false,
                CloseInput = true
            };

            try
            {
                using var reader = XmlReader.Create(new StringReader(svg), settings);
                var stack = new Stack<Element>();
                while (reader.Read())
                {
                    switch (reader.NodeType)
                    {
                        case XmlNodeType.Element:
                        {
                            if (stack.Count >= MaxDepth)
                            {
                                error = "The SVG is nested too deeply.";
                                return false;
                            }
                            var element = new Element(reader.NamespaceURI, reader.LocalName);
                            if (reader.HasAttributes)
                            {
                                while (reader.MoveToNextAttribute())
                                {
                                    if (reader.NamespaceURI == XmlnsNamespace)
                                    {
                                        if (reader.Value == XLinkNamespace) element.DeclaresXLink = true;
                                        continue;
                                    }
                                    element.Attributes.Add(new Attr(reader.NamespaceURI, reader.Prefix, reader.LocalName, reader.Value));
                                }
                                reader.MoveToElement();
                            }

                            if (stack.Count == 0)
                            {
                                if (root != null)
                                {
                                    error = "The SVG has more than one root element.";
                                    return false;
                                }
                                root = element;
                            }
                            else
                            {
                                stack.Peek().Children.Add(element);
                            }

                            if (!reader.IsEmptyElement) stack.Push(element);
                            break;
                        }
                        case XmlNodeType.EndElement:
                            if (stack.Count > 0) stack.Pop();
                            break;
                        case XmlNodeType.Text:
                        case XmlNodeType.CDATA:
                        case XmlNodeType.Whitespace:
                        case XmlNodeType.SignificantWhitespace:
                            if (stack.Count > 0)
                            {
                                // Adjacent text/CDATA pieces are merged so a style sheet is filtered as one unit.
                                var children = stack.Peek().Children;
                                if (children.Count > 0 && children[^1] is TextNode previous) previous.Text += reader.Value;
                                else children.Add(new TextNode(reader.Value));
                            }
                            break;
                        case XmlNodeType.DocumentType:
                            error = "The SVG has a DOCTYPE.";
                            return false;
                    }
                }
            }
            catch (XmlException ex)
            {
                error = ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase)
                    ? "The SVG has a DOCTYPE (DTDs are not allowed)."
                    : "The SVG is not well-formed XML.";
                return false;
            }

            if (root == null)
            {
                error = "The file has no root element.";
                return false;
            }
            if (root.LocalName != "svg" || (root.Namespace.Length > 0 && root.Namespace != SvgNamespace))
            {
                error = "The root element is not <svg>.";
                return false;
            }

            // A missing xmlns on the root is added; unprefixed descendants inherited "no namespace".
            if (root.Namespace.Length == 0) AdoptSvgNamespace(root);
            return true;
        }

        private static void AdoptSvgNamespace(Element element)
        {
            if (element.Namespace.Length != 0) return;
            element.Namespace = SvgNamespace;
            foreach (var child in element.Children.OfType<Element>()) AdoptSvgNamespace(child);
        }

        #endregion

        #region Sanitize

        private sealed class Context
        {
            public Context(SvgSanitizeProfile profile, List<string> removed)
            {
                Profile = profile;
                Removed = removed;
            }

            public SvgSanitizeProfile Profile { get; }
            public List<string> Removed { get; }
            public bool UsesXLink { get; set; }

            public void Record(string what)
            {
                if (Removed.Count >= MaxRemovedEntries || Removed.Contains(what)) return;
                Removed.Add(what);
            }
        }

        private static bool TryBuildSanitizedTree(string? svg, SvgSanitizeProfile profile, List<string> removed, out Element? root, out string? error)
        {
            var max = profile == SvgSanitizeProfile.Icon ? MaxIconCharacters : MaxSnapshotCharacters;
            if (!TryParse(svg, max, out root, out error)) return false;

            var context = new Context(profile, removed);
            SanitizeAttributes(root!, context, isRoot: true);
            SanitizeChildren(root!, context, insideForeignObject: false);

            if (profile == SvgSanitizeProfile.Icon)
            {
                NormalizeIconRoot(root!);
                PrefixIconIds(root!, svg!);
            }
            else
            {
                root!.DeclaresXLink = root.DeclaresXLink || context.UsesXLink;
            }
            return true;
        }

        private static void SanitizeChildren(Element parent, Context context, bool insideForeignObject)
        {
            var result = new List<Node>(parent.Children.Count);
            foreach (var node in parent.Children)
            {
                if (node is TextNode text)
                {
                    if (parent.LocalName == "style" && parent.Namespace == SvgNamespace)
                    {
                        var css = FilterStyleSheet(text.Text, context);
                        if (css.Length > 0) result.Add(new TextNode(css));
                    }
                    else
                    {
                        result.Add(text);
                    }
                    continue;
                }

                var element = (Element)node;
                var action = Classify(element, context.Profile, insideForeignObject);
                switch (action)
                {
                    case ElementAction.Keep:
                        SanitizeAttributes(element, context, isRoot: false);
                        if (element.Namespace == SvgNamespace && element.LocalName == "image" && !HasAttribute(element, "href"))
                        {
                            context.Record("<image> element (only data:image URIs are kept)");
                            continue;
                        }
                        SanitizeChildren(element, context, insideForeignObject || element.LocalName == "foreignObject");
                        result.Add(element);
                        break;
                    case ElementAction.Unwrap:
                        context.Record($"<{element.LocalName}> link (kept its content)");
                        SanitizeChildren(element, context, insideForeignObject);
                        result.AddRange(element.Children);
                        break;
                    default:
                        context.Record(element.Namespace == SvgNamespace || element.Namespace == XhtmlNamespace
                            ? $"<{element.LocalName}> element"
                            : $"<{element.LocalName}> element (unknown namespace)");
                        break;
                }
            }
            parent.Children.Clear();
            parent.Children.AddRange(result);
        }

        private enum ElementAction { Keep, Unwrap, Drop }

        private static ElementAction Classify(Element element, SvgSanitizeProfile profile, bool insideForeignObject)
        {
            var snapshot = profile == SvgSanitizeProfile.Snapshot;
            if (insideForeignObject)
            {
                // Only simple XHTML label markup inside foreignObject (Snapshot only reaches here).
                if (element.Namespace == XhtmlNamespace || element.Namespace.Length == 0)
                {
                    if (element.LocalName == "a") return ElementAction.Unwrap;
                    if (XhtmlElements.Contains(element.LocalName))
                    {
                        element.Namespace = XhtmlNamespace;
                        return ElementAction.Keep;
                    }
                }
                return ElementAction.Drop;
            }

            if (element.Namespace != SvgNamespace) return ElementAction.Drop;
            var name = element.LocalName;
            if (CommonElements.Contains(name)) return ElementAction.Keep;
            if (!snapshot) return ElementAction.Drop;
            if (name is "style" or "image" or "foreignObject") return ElementAction.Keep;
            if (name == "a") return ElementAction.Unwrap;
            return SnapshotFilterElements.Contains(name) ? ElementAction.Keep : ElementAction.Drop;
        }

        private static void SanitizeAttributes(Element element, Context context, bool isRoot)
        {
            var snapshot = context.Profile == SvgSanitizeProfile.Snapshot;
            var isXhtml = element.Namespace == XhtmlNamespace;
            var kept = new List<Attr>(element.Attributes.Count);
            foreach (var attr in element.Attributes)
            {
                var label = attr.Prefix.Length > 0 ? attr.Prefix + ":" + attr.LocalName : attr.LocalName;
                var name = attr.LocalName;

                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) && attr.Namespace.Length == 0)
                {
                    context.Record($"{label} event handler on <{element.LocalName}>");
                    continue;
                }

                if (isXhtml)
                {
                    if (attr.Namespace.Length != 0 || (name != "class" && name != "style"))
                    {
                        context.Record($"{label} attribute on <{element.LocalName}>");
                        continue;
                    }
                }
                else if (attr.Namespace == XLinkNamespace || (attr.Namespace.Length == 0 && name == "href"))
                {
                    if (attr.Namespace == XLinkNamespace && name != "href")
                    {
                        context.Record($"{label} attribute on <{element.LocalName}>");
                        continue;
                    }
                    if (!IsAllowedHref(element, attr.Value, snapshot))
                    {
                        context.Record($"{label} on <{element.LocalName}> (external or unsafe reference)");
                        continue;
                    }
                    if (attr.Namespace == XLinkNamespace)
                    {
                        if (snapshot)
                        {
                            context.UsesXLink = true;
                        }
                        else
                        {
                            // Icons use the SVG 2 plain href so bodies need no namespace declaration.
                            kept.Add(new Attr(string.Empty, string.Empty, "href", attr.Value));
                            continue;
                        }
                    }
                    kept.Add(attr);
                    continue;
                }
                else if (attr.Namespace == XmlNamespace)
                {
                    if (name != "space")
                    {
                        context.Record($"{label} attribute on <{element.LocalName}>");
                        continue;
                    }
                    kept.Add(attr);
                    continue;
                }
                else if (attr.Namespace.Length != 0)
                {
                    context.Record($"{label} attribute on <{element.LocalName}> (unknown namespace)");
                    continue;
                }
                else if (!IsAllowedAttributeName(name, snapshot))
                {
                    context.Record($"{label} attribute on <{element.LocalName}>");
                    continue;
                }

                if (name == "style")
                {
                    var css = FilterDeclarations(attr.Value, context, "style attribute");
                    if (css.Trim().Length == 0 && attr.Value.Trim().Length > 0) continue;
                    attr.Value = css;
                    kept.Add(attr);
                    continue;
                }

                if (IsUnsafeValue(attr.Value, allowDataImage: false))
                {
                    context.Record($"{label} on <{element.LocalName}> (unsafe value)");
                    continue;
                }
                kept.Add(attr);
            }

            if (isRoot && context.Profile == SvgSanitizeProfile.Icon) element.DeclaresXLink = false;
            element.Attributes.Clear();
            element.Attributes.AddRange(kept);
        }

        private static bool IsAllowedAttributeName(string name, bool snapshot)
        {
            if (CommonAttributes.Contains(name)) return true;
            if (name.StartsWith("aria-", StringComparison.Ordinal) && name.Length > 5 && IsSimpleName(name)) return true;
            if (!snapshot) return false;
            if (name.StartsWith("data-", StringComparison.Ordinal) && name.Length > 5 && IsSimpleName(name)) return true;
            return SnapshotFilterAttributes.Contains(name);
        }

        private static bool IsSimpleName(string name)
        {
            foreach (var c in name)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || c == '.')) return false;
            }
            return true;
        }

        private static bool HasAttribute(Element element, string localName) =>
            element.Attributes.Any(a => a.LocalName == localName && (a.Namespace.Length == 0 || a.Namespace == XLinkNamespace));

        /// <summary><c>#local</c> references everywhere; Snapshot <c>&lt;image&gt;</c> also takes small data:image URIs.</summary>
        private static bool IsAllowedHref(Element element, string value, bool snapshot)
        {
            var compact = MermaidSourceEditService.CompactForSchemeCheck(MermaidSourceEditService.DecodeLinkEntities(value ?? string.Empty));
            if (compact.StartsWith('#')) return !IsUnsafeValue(value ?? string.Empty, allowDataImage: false);
            if (snapshot && element.LocalName == "image" && element.Namespace == SvgNamespace)
            {
                var trimmed = (value ?? string.Empty).Trim();
                return trimmed.Length <= MaxDataImageCharacters && SafeMatch(DataImage, trimmed);
            }
            return false;
        }

        /// <summary>
        /// True when a value (entity-decoded, whitespace/control characters removed, lower-cased)
        /// carries a script scheme, a data: URI, <c>expression(</c> or a non-local <c>url(</c>.
        /// </summary>
        internal static bool IsUnsafeValue(string value, bool allowDataImage)
        {
            if (string.IsNullOrEmpty(value)) return false;
            var compact = MermaidSourceEditService.CompactForSchemeCheck(MermaidSourceEditService.DecodeLinkEntities(value));
            if (compact.Contains("javascript:", StringComparison.Ordinal)
                || compact.Contains("vbscript:", StringComparison.Ordinal)
                || compact.Contains("livescript:", StringComparison.Ordinal)
                || compact.Contains("expression(", StringComparison.Ordinal))
            {
                return true;
            }
            if (!allowDataImage && compact.Contains("data:", StringComparison.Ordinal)) return true;
            return HasNonLocalUrl(compact);
        }

        /// <summary>True when the compacted text has a <c>url(</c> that isn't <c>url(#id)</c> (quotes allowed).</summary>
        private static bool HasNonLocalUrl(string compact)
        {
            var index = 0;
            while ((index = compact.IndexOf("url(", index, StringComparison.Ordinal)) >= 0)
            {
                var next = index + 4;
                if (next < compact.Length && (compact[next] == '\'' || compact[next] == '"')) next++;
                if (next >= compact.Length || compact[next] != '#') return true;
                index = next;
            }
            return false;
        }

        private static bool SafeMatch(Regex regex, string value)
        {
            try
            {
                return regex.IsMatch(value);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        #endregion

        #region CSS

        /// <summary>
        /// Filters a declaration list (a <c>style</c> attribute or a rule body): declarations with
        /// <c>url(</c> (other than <c>url(#id)</c>), <c>expression(</c>, <c>behavior:</c>,
        /// <c>-moz-binding</c>, script schemes or <c>@import</c> are dropped. Returns the input
        /// unchanged when nothing was dropped.
        /// </summary>
        private static string FilterDeclarations(string css, Context context, string where)
        {
            var parts = SplitTopLevel(css, ';');
            var keptParts = new List<string>(parts.Count);
            var changed = false;
            foreach (var part in parts)
            {
                if (part.Trim().Length == 0)
                {
                    keptParts.Add(part);
                    continue;
                }
                if (IsDangerousCss(part, allowDataFonts: false))
                {
                    changed = true;
                    context.Record(DescribeCss(part) + " in " + where);
                    continue;
                }
                keptParts.Add(part);
            }
            if (!changed) return css;
            return string.Join(";", keptParts.Where(p => p.Trim().Length > 0).Select(p => p.Trim()));
        }

        private static string DescribeCss(string text)
        {
            var compact = MermaidSourceEditService.CompactForSchemeCheck(UnescapeCss(StripCssComments(text)));
            if (compact.Contains("@import", StringComparison.Ordinal)) return "@import rule";
            if (compact.Contains("expression(", StringComparison.Ordinal)) return "expression()";
            if (compact.Contains("javascript:", StringComparison.Ordinal) || compact.Contains("vbscript:", StringComparison.Ordinal)) return "script URL";
            if (compact.Contains("behavior:", StringComparison.Ordinal) || compact.Contains("-moz-binding", StringComparison.Ordinal)) return "behavior/binding";
            if (compact.Contains("@font-face", StringComparison.Ordinal)) return "@font-face rule";
            return "external url()";
        }

        private static bool IsDangerousCss(string text, bool allowDataFonts)
        {
            var compact = MermaidSourceEditService.CompactForSchemeCheck(UnescapeCss(StripCssComments(text)));
            if (compact.Contains("javascript:", StringComparison.Ordinal)
                || compact.Contains("vbscript:", StringComparison.Ordinal)
                || compact.Contains("livescript:", StringComparison.Ordinal)
                || compact.Contains("expression(", StringComparison.Ordinal)
                || compact.Contains("behavior:", StringComparison.Ordinal)
                || compact.Contains("-moz-binding", StringComparison.Ordinal)
                || compact.Contains("@import", StringComparison.Ordinal)
                || compact.Contains("image-set(", StringComparison.Ordinal)
                || compact.Contains('<'))
            {
                return true;
            }

            var index = 0;
            while ((index = compact.IndexOf("url(", index, StringComparison.Ordinal)) >= 0)
            {
                var next = index + 4;
                if (next < compact.Length && (compact[next] == '\'' || compact[next] == '"')) next++;
                var rest = compact.Substring(next);
                var ok = rest.StartsWith('#')
                    || (allowDataFonts && (rest.StartsWith("data:font/", StringComparison.Ordinal)
                                           || rest.StartsWith("data:application/font-", StringComparison.Ordinal)
                                           || rest.StartsWith("data:application/x-font-", StringComparison.Ordinal)));
                if (!ok) return true;
                index = next;
            }
            return false;
        }

        /// <summary>
        /// Filters a <c>&lt;style&gt;</c> sheet: statement at-rules (<c>@import</c>, <c>@namespace</c>,
        /// …) are removed; <c>@media</c>/<c>@supports</c>/<c>@keyframes</c> are filtered recursively;
        /// <c>@font-face</c> is kept only with data: font sources; unknown block at-rules are removed;
        /// every rule body goes through the declaration filter.
        /// </summary>
        private static string FilterStyleSheet(string css, Context context)
        {
            var text = StripCssComments(css);
            var index = 0;
            var output = new StringBuilder(text.Length);
            FilterRules(text, ref index, output, context, 0);
            return output.ToString();
        }

        private static void FilterRules(string css, ref int i, StringBuilder output, Context context, int depth)
        {
            while (i < css.Length)
            {
                var start = i;
                while (i < css.Length && char.IsWhiteSpace(css[i])) i++;
                output.Append(css, start, i - start);
                if (i >= css.Length) return;
                if (css[i] == '}')
                {
                    if (depth > 0) return;
                    i++; // stray brace at top level
                    continue;
                }

                var preludeStart = i;
                var terminator = ScanTo(css, ref i, "{;}");
                var prelude = css.Substring(preludeStart, i - preludeStart);

                if (terminator == ';' || terminator == '}' || terminator == '\0')
                {
                    // Statement at-rule (or garbage): only @charset survives.
                    var compactPrelude = MermaidSourceEditService.CompactForSchemeCheck(prelude);
                    if (terminator == ';') i++;
                    if (compactPrelude.StartsWith("@charset", StringComparison.Ordinal) && !IsDangerousCss(prelude, false))
                    {
                        output.Append(prelude).Append(';');
                    }
                    else if (compactPrelude.Length > 0)
                    {
                        context.Record((compactPrelude.StartsWith("@import", StringComparison.Ordinal) ? "@import rule" : "CSS statement") + " in <style>");
                    }
                    continue;
                }

                // Block: i is at '{'
                i++;
                var bodyStart = i;
                var bodyEnd = FindBlockEnd(css, bodyStart);
                var body = css.Substring(bodyStart, bodyEnd - bodyStart);
                i = System.Math.Min(css.Length, bodyEnd + 1);

                var trimmedPrelude = prelude.Trim();
                if (trimmedPrelude.StartsWith('@'))
                {
                    var atName = ReadAtName(trimmedPrelude);
                    if (atName is "media" or "supports" or "container" or "layer" or "keyframes" or "-webkit-keyframes")
                    {
                        if (IsDangerousCss(trimmedPrelude, false) || depth >= 16)
                        {
                            context.Record($"@{atName} rule in <style>");
                            continue;
                        }
                        var inner = new StringBuilder();
                        var innerIndex = 0;
                        FilterRules(body, ref innerIndex, inner, context, depth + 1);
                        output.Append(prelude).Append('{').Append(inner).Append('}');
                    }
                    else if (atName == "font-face")
                    {
                        if (IsDangerousCss(body, allowDataFonts: true))
                        {
                            context.Record("@font-face rule in <style>");
                            continue;
                        }
                        output.Append(prelude).Append('{').Append(body).Append('}');
                    }
                    else if (atName == "page")
                    {
                        output.Append(prelude).Append('{').Append(FilterDeclarations(body, context, "<style>")).Append('}');
                    }
                    else
                    {
                        context.Record($"@{atName} rule in <style>");
                    }
                    continue;
                }

                if (IsDangerousCss(prelude, false))
                {
                    context.Record("CSS rule with an unsafe selector in <style>");
                    continue;
                }
                output.Append(prelude).Append('{').Append(FilterDeclarations(body, context, "<style>")).Append('}');
            }
        }

        private static string ReadAtName(string prelude)
        {
            var end = 1;
            while (end < prelude.Length && (char.IsAsciiLetterOrDigit(prelude[end]) || prelude[end] == '-')) end++;
            return prelude.Substring(1, end - 1).ToLowerInvariant();
        }

        /// <summary>Advances to the first top-level char of <paramref name="stops"/> (skipping strings/parens); '\0' at the end.</summary>
        private static char ScanTo(string css, ref int i, string stops)
        {
            var parens = 0;
            while (i < css.Length)
            {
                var c = css[i];
                if (c == '"' || c == '\'')
                {
                    SkipString(css, ref i);
                    continue;
                }
                if (c == '\\')
                {
                    i += 2;
                    continue;
                }
                if (c == '(') parens++;
                else if (c == ')' && parens > 0) parens--;
                else if (parens == 0 && stops.IndexOf(c) >= 0) return c;
                i++;
            }
            i = css.Length;
            return '\0';
        }

        /// <summary>Index of the <c>}</c> closing a block whose content starts at <paramref name="start"/> (or the end).</summary>
        private static int FindBlockEnd(string css, int start)
        {
            var depth = 0;
            var i = start;
            while (i < css.Length)
            {
                var c = css[i];
                if (c == '"' || c == '\'')
                {
                    SkipString(css, ref i);
                    continue;
                }
                if (c == '\\')
                {
                    i += 2;
                    continue;
                }
                if (c == '{') depth++;
                else if (c == '}')
                {
                    if (depth == 0) return i;
                    depth--;
                }
                i++;
            }
            return css.Length;
        }

        private static void SkipString(string css, ref int i)
        {
            var quote = css[i];
            i++;
            while (i < css.Length && css[i] != quote && css[i] != '\n')
            {
                if (css[i] == '\\') i++;
                i++;
            }
            i = System.Math.Min(css.Length, i + 1);
        }

        /// <summary>Splits on <paramref name="separator"/> outside strings, parentheses and braces.</summary>
        private static List<string> SplitTopLevel(string text, char separator)
        {
            var parts = new List<string>();
            var depth = 0;
            var start = 0;
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == '"' || c == '\'')
                {
                    SkipString(text, ref i);
                    continue;
                }
                if (c == '\\')
                {
                    i += 2;
                    continue;
                }
                if (c == '(' || c == '{') depth++;
                else if ((c == ')' || c == '}') && depth > 0) depth--;
                else if (c == separator && depth == 0)
                {
                    parts.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
                i++;
            }
            parts.Add(text.Substring(System.Math.Min(start, text.Length)));
            return parts;
        }

        private static string StripCssComments(string css)
        {
            if (!css.Contains("/*", StringComparison.Ordinal)) return css;
            var sb = new StringBuilder(css.Length);
            var i = 0;
            while (i < css.Length)
            {
                if (i + 1 < css.Length && css[i] == '/' && css[i + 1] == '*')
                {
                    var end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? css.Length : end + 2;
                    sb.Append(' ');
                    continue;
                }
                sb.Append(css[i]);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>Resolves CSS escapes (<c>\6a</c>, <c>\j</c>) so they can't hide a scheme or function name.</summary>
        internal static string UnescapeCss(string css)
        {
            if (css.IndexOf('\\') < 0) return css;
            var sb = new StringBuilder(css.Length);
            var i = 0;
            while (i < css.Length)
            {
                var c = css[i];
                if (c != '\\' || i + 1 >= css.Length)
                {
                    sb.Append(c);
                    i++;
                    continue;
                }
                var j = i + 1;
                var hex = 0;
                while (j < css.Length && hex < 6 && Uri.IsHexDigit(css[j]))
                {
                    j++;
                    hex++;
                }
                if (hex > 0)
                {
                    var code = int.Parse(css.AsSpan(i + 1, hex), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    sb.Append(code is > 0 and < 0xD800 or > 0xDFFF and <= 0xFFFF ? (char)code : '�');
                    if (j < css.Length && char.IsWhiteSpace(css[j])) j++;
                    i = j;
                }
                else
                {
                    sb.Append(css[i + 1]);
                    i += 2;
                }
            }
            return sb.ToString();
        }

        #endregion

        #region Icon normalization

        /// <summary>Icon roots lose width/height (the catalog sets the size); a viewBox is derived from them when missing.</summary>
        private static void NormalizeIconRoot(Element root)
        {
            var width = root.Attributes.FirstOrDefault(a => a.Namespace.Length == 0 && a.LocalName == "width");
            var height = root.Attributes.FirstOrDefault(a => a.Namespace.Length == 0 && a.LocalName == "height");
            var hasViewBox = root.Attributes.Any(a => a.Namespace.Length == 0 && a.LocalName == "viewBox");
            if (!hasViewBox && width != null && height != null)
            {
                var w = Number.Match(width.Value);
                var h = Number.Match(height.Value);
                if (w.Success && h.Success)
                {
                    root.Attributes.Add(new Attr(string.Empty, string.Empty, "viewBox", $"0 0 {w.Groups[1].Value} {h.Groups[1].Value}"));
                }
            }
            root.Attributes.RemoveAll(a => a.Namespace.Length == 0 && (a.LocalName == "width" || a.LocalName == "height"));
        }

        /// <summary>
        /// Icon profile: ids are removed unless something references them (<c>href="#x"</c>,
        /// <c>url(#x)</c>); referenced ids are renamed <c>mddi-&lt;hash8&gt;-x</c> (hash of the input) so
        /// several icons in one page can't clash. Already-prefixed ids are kept as they are.
        /// </summary>
        private static void PrefixIconIds(Element root, string input)
        {
            var all = Descendants(root).ToList();
            var referenced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in all)
            {
                foreach (var attr in element.Attributes)
                {
                    if (attr.LocalName == "href" && attr.Value.Trim().StartsWith('#')) referenced.Add(attr.Value.Trim().Substring(1));
                    foreach (Match match in UrlReference.Matches(attr.Value)) referenced.Add(match.Groups[2].Value);
                }
            }

            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).Substring(0, 8).ToLowerInvariant();
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var element in all)
            {
                var id = element.Attributes.FirstOrDefault(a => a.Namespace.Length == 0 && a.LocalName == "id");
                if (id == null) continue;
                if (!referenced.Contains(id.Value))
                {
                    element.Attributes.Remove(id);
                    continue;
                }
                if (IdPrefixed.IsMatch(id.Value)) continue;
                if (!renames.TryGetValue(id.Value, out var renamed))
                {
                    renamed = IconIdPrefix + hash + "-" + id.Value;
                    renames[id.Value] = renamed;
                }
                id.Value = renamed;
            }
            if (renames.Count == 0) return;

            foreach (var element in all)
            {
                foreach (var attr in element.Attributes)
                {
                    if (attr.LocalName == "id") continue;
                    if (attr.LocalName == "href")
                    {
                        var target = attr.Value.Trim();
                        if (target.StartsWith('#') && renames.TryGetValue(target.Substring(1), out var newTarget)) attr.Value = "#" + newTarget;
                        continue;
                    }
                    attr.Value = UrlReference.Replace(attr.Value, m =>
                        renames.TryGetValue(m.Groups[2].Value, out var renamed) ? $"url(#{renamed})" : m.Value);
                }
            }
        }

        private static IEnumerable<Element> Descendants(Element root)
        {
            yield return root;
            foreach (var child in root.Children.OfType<Element>())
            {
                foreach (var descendant in Descendants(child)) yield return descendant;
            }
        }

        #endregion

        #region Serialize

        private static XmlWriterSettings WriterSettings(ConformanceLevel level) => new()
        {
            OmitXmlDeclaration = true,
            Indent = false,
            NewLineHandling = NewLineHandling.None,
            ConformanceLevel = level
        };

        private static string Serialize(Element root, bool fragment)
        {
            var sb = new StringBuilder();
            using (var writer = XmlWriter.Create(sb, WriterSettings(fragment ? ConformanceLevel.Fragment : ConformanceLevel.Document)))
            {
                WriteElement(writer, root, isRoot: true, dropNamespace: fragment, parentNamespace: string.Empty);
            }
            return sb.ToString();
        }

        private static string SerializeChildren(Element root)
        {
            var sb = new StringBuilder();
            using (var writer = XmlWriter.Create(sb, WriterSettings(ConformanceLevel.Fragment)))
            {
                foreach (var child in root.Children) WriteNode(writer, child, dropNamespace: true, parentNamespace: string.Empty);
            }
            return sb.ToString();
        }

        private static void WriteNode(XmlWriter writer, Node node, bool dropNamespace, string parentNamespace)
        {
            if (node is TextNode text) writer.WriteString(text.Text);
            else WriteElement(writer, (Element)node, isRoot: false, dropNamespace, parentNamespace);
        }

        private static void WriteElement(XmlWriter writer, Element element, bool isRoot, bool dropNamespace, string parentNamespace)
        {
            var ns = dropNamespace && element.Namespace == SvgNamespace ? string.Empty : element.Namespace;
            writer.WriteStartElement(null, element.LocalName, ns);
            // The namespace declaration goes first (XmlWriter would otherwise append it after the attributes).
            if (ns.Length > 0 && ns != parentNamespace) writer.WriteAttributeString(null, "xmlns", XmlnsNamespace, ns);
            if (isRoot && element.DeclaresXLink) writer.WriteAttributeString("xmlns", "xlink", XmlnsNamespace, XLinkNamespace);
            foreach (var attr in element.Attributes)
            {
                if (attr.Namespace == XLinkNamespace) writer.WriteAttributeString("xlink", attr.LocalName, XLinkNamespace, attr.Value);
                else if (attr.Namespace == XmlNamespace) writer.WriteAttributeString("xml", attr.LocalName, XmlNamespace, attr.Value);
                else writer.WriteAttributeString(attr.LocalName, attr.Value);
            }
            foreach (var child in element.Children) WriteNode(writer, child, dropNamespace, ns);
            // XHTML labels end up in HTML documents, where "<div />" would not close the element.
            if (element.Namespace == XhtmlNamespace && element.LocalName != "br") writer.WriteFullEndElement();
            else writer.WriteEndElement();
        }

        #endregion
    }
}
