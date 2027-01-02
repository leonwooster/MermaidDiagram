using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 Confluence storage-format round trip (§5.4). A section is bracketed by the anchor pair
    /// <c>mermaid-diagram-sync-{id}-start/-end</c> (id = diagram id) and holds the optional attachment
    /// image, a <c>code</c> macro whose CDATA body is header + source (<c>]]&gt;</c> split), and an info line.
    /// Extract parses with <see cref="XDocument"/> (DTDs prohibited, no resolver; common HTML entities mapped)
    /// and also accepts <c>noformat</c> macros and <c>&lt;pre&gt;</c>.
    /// </summary>
    public sealed class ConfluenceRoundTripAdapter : IWikiRoundTripAdapter
    {
        public const string AcNamespace = "http://atlassian.com/content";
        public const string RiNamespace = "http://atlassian.com/resource/identifier";
        public const string DefaultInfoLine = "Edit the Mermaid source above; MermaidDiagram re-imports it losslessly.";
        public const int MaxDocumentChars = 16 * 1024 * 1024;

        private static readonly XNamespace Ac = AcNamespace;
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);

        private static readonly Dictionary<string, string> HtmlEntities = new(StringComparer.Ordinal)
        {
            ["nbsp"] = "&#160;", ["ndash"] = "&#8211;", ["mdash"] = "&#8212;", ["hellip"] = "&#8230;", ["lsquo"] = "&#8216;",
            ["rsquo"] = "&#8217;", ["ldquo"] = "&#8220;", ["rdquo"] = "&#8221;", ["middot"] = "&#183;", ["bull"] = "&#8226;",
            ["copy"] = "&#169;", ["reg"] = "&#174;", ["trade"] = "&#8482;", ["laquo"] = "&#171;", ["raquo"] = "&#187;",
            ["euro"] = "&#8364;", ["times"] = "&#215;", ["rarr"] = "&#8594;", ["larr"] = "&#8592;", ["deg"] = "&#176;",
            ["amp"] = "&amp;", ["lt"] = "&lt;", ["gt"] = "&gt;", ["quot"] = "&quot;", ["apos"] = "&apos;"
        };

        private static readonly Regex NamedEntity = new(@"&([A-Za-z][A-Za-z0-9]{1,10});", RegexOptions.CultureInvariant, RegexTimeout);

        public WikiFormat Format => WikiFormat.ConfluenceStorage;

        public static string StartAnchor(string diagramId) => Anchor(diagramId, true);

        public static string EndAnchor(string diagramId) => Anchor(diagramId, false);

        private static string Anchor(string id, bool start) =>
            "<ac:structured-macro ac:name=\"anchor\"><ac:parameter ac:name=\"\">" + ConfluenceStorageBuilder.AnchorPrefix +
            ConfluenceStorageBuilder.EscapeXml(id) + (start ? "-start" : "-end") + "</ac:parameter></ac:structured-macro>";

        /// <summary>The image file name: the option, else <c>mdd-{id}.png</c> (PNG present) or <c>.svg</c>.</summary>
        public static string ImageFileName(WikiDiagramPayload payload, WikiSerializeOptions options) =>
            !string.IsNullOrWhiteSpace(options.ImageFileName) ? options.ImageFileName!.Trim()
                : "mdd-" + payload.DiagramId + (payload.Png is { Length: > 0 } || string.IsNullOrEmpty(payload.Svg) ? ".png" : ".svg");

        /// <inheritdoc />
        public string Serialize(WikiDiagramPayload payload, WikiSerializeOptions options) =>
            StartAnchor(payload.DiagramId) + BuildSectionBody(payload, options) + EndAnchor(payload.DiagramId);

        /// <summary>The section content between the anchors (image, code macro, info line).</summary>
        public static string BuildSectionBody(WikiDiagramPayload payload, WikiSerializeOptions? options = null)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            options ??= new WikiSerializeOptions();
            var builder = new StringBuilder();
            var hasImage = payload.Png is { Length: > 0 } || !string.IsNullOrEmpty(payload.Svg) || !string.IsNullOrWhiteSpace(options.ImageFileName);
            if (options.IncludeImageReference && hasImage)
            {
                builder.Append("<p><ac:image ac:alt=\"").Append(ConfluenceStorageBuilder.EscapeXml(payload.Title)).Append("\"><ri:attachment ri:filename=\"")
                    .Append(ConfluenceStorageBuilder.EscapeXml(ImageFileName(payload, options))).Append("\" /></ac:image></p>");
            }
            var body = options.IncludeHeader ? WikiRoundTripHeader.Compose(payload) : NormalizeSource(payload.MermaidSource);
            builder.Append("<ac:structured-macro ac:name=\"code\">")
                .Append("<ac:parameter ac:name=\"language\">text</ac:parameter>")
                .Append("<ac:parameter ac:name=\"title\">").Append(ConfluenceStorageBuilder.EscapeXml("Mermaid source · " + payload.Title)).Append("</ac:parameter>")
                .Append("<ac:parameter ac:name=\"linenumbers\">false</ac:parameter>")
                .Append("<ac:plain-text-body>").Append(ConfluenceStorageBuilder.Cdata(body)).Append("</ac:plain-text-body>")
                .Append("</ac:structured-macro>");
            builder.Append("<p><sub>").Append(ConfluenceStorageBuilder.EscapeXml(options.Caption ?? DefaultInfoLine)).Append("</sub></p>");
            return builder.ToString();
        }

        /// <inheritdoc />
        public IReadOnlyList<WikiExtractedDiagram> Extract(string remoteDocument)
        {
            var result = new List<WikiExtractedDiagram>();
            if (string.IsNullOrEmpty(remoteDocument) || remoteDocument.Length > MaxDocumentChars) return result;
            if (remoteDocument.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) >= 0
                || remoteDocument.IndexOf("<!ENTITY", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return result; // DTDs are never processed
            }

            var root = ParseStorage(remoteDocument);
            if (root == null) return result;

            foreach (var element in root.DescendantsAndSelf())
            {
                string? body = null;
                var isMermaidLanguage = false;
                if (element.Name == Ac + "structured-macro" || element.Name == Ac + "macro")
                {
                    var name = (string?)element.Attribute(Ac + "name");
                    if (name != "code" && name != "noformat") continue;
                    var textBody = element.Element(Ac + "plain-text-body");
                    if (textBody == null) continue;
                    body = textBody.Value;
                    isMermaidLanguage = element.Elements(Ac + "parameter")
                        .Any(p => (string?)p.Attribute(Ac + "name") == "language" && string.Equals(p.Value.Trim(), "mermaid", StringComparison.OrdinalIgnoreCase));
                }
                else if (element.Name.LocalName == "pre" && element.Name.Namespace == XNamespace.None)
                {
                    if (element.Ancestors().Any(a => a.Name == Ac + "structured-macro")) continue;
                    body = element.Value;
                }
                if (body == null) continue;

                var item = ToExtracted(body, element.ToString(SaveOptions.DisableFormatting), result.Count, isMermaidLanguage);
                if (item != null) result.Add(item);
            }
            return result;
        }

        /// <summary>A block from a code body: header blocks, and header-less blocks that look like Mermaid.</summary>
        internal static WikiExtractedDiagram? ToExtracted(string body, string raw, int ordinal, bool isMermaidLanguage)
        {
            var normalized = body.Replace("\r\n", "\n").Replace('\r', '\n');
            var source = WikiRoundTripHeader.Strip(normalized, out var info, out var status);
            if (status == WikiHeaderParseStatus.NotAHeader)
            {
                if (!isMermaidLanguage && MermaidDiagramIndexService.DetectDiagramType(normalized) == MermaidDiagramIndexService.UnknownType) return null;
                return new WikiExtractedDiagram(null, normalized.Trim('\n'), raw, ordinal, false);
            }
            return new WikiExtractedDiagram(info, source.Trim('\n'), raw, ordinal, status != WikiHeaderParseStatus.Ok);
        }

        /// <inheritdoc />
        public string ReplaceOrAppend(string remoteDocument, WikiDiagramPayload payload, WikiSerializeOptions options)
        {
            var current = remoteDocument ?? string.Empty;
            var section = Serialize(payload, options);
            var (start, end) = FindSection(current, payload.DiagramId);
            if (start < 0) return current + section;
            return current.Substring(0, start) + section + current.Substring(end);
        }

        /// <summary>(start, endExclusive) of the anchored section for <paramref name="diagramId"/>; (-1, -1) when absent.</summary>
        public static (int Start, int End) FindSection(string storage, string diagramId)
        {
            var pattern = new Regex(
                @"<ac:structured-macro\b(?=[^>]*\bac:name\s*=\s*([""'])anchor\1)[^>]*>\s*<ac:parameter\b[^>]*>\s*" +
                Regex.Escape(ConfluenceStorageBuilder.AnchorPrefix + diagramId) + @"-(?<edge>start|end)\s*</ac:parameter>\s*</ac:structured-macro>",
                RegexOptions.CultureInvariant, RegexTimeout);
            Match? start = null;
            Match? end = null;
            try
            {
                foreach (Match match in pattern.Matches(storage))
                {
                    if (match.Groups["edge"].Value == "start")
                    {
                        if (start != null) throw new WikiRoundTripException(ConfluenceStorageBuilder.DamagedSectionMessage);
                        start = match;
                    }
                    else
                    {
                        if (start == null || end != null) throw new WikiRoundTripException(ConfluenceStorageBuilder.DamagedSectionMessage);
                        end = match;
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                throw new WikiRoundTripException("The page is too complex to update safely.");
            }
            if (start == null && end == null) return (-1, -1);
            if (start == null || end == null) throw new WikiRoundTripException(ConfluenceStorageBuilder.DamagedSectionMessage);
            return (start.Index, end.Index + end.Length);
        }

        /// <summary>Parses storage XHTML inside a root that declares <c>ac:</c>/<c>ri:</c>; null when it isn't well-formed.</summary>
        internal static XElement? ParseStorage(string storage)
        {
            string prepared;
            try
            {
                prepared = NamedEntity.Replace(storage, m => HtmlEntities.TryGetValue(m.Groups[1].Value, out var rep) ? rep : "&amp;" + m.Groups[1].Value + ";");
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
            var wrapped = "<mdd-root xmlns:ac=\"" + AcNamespace + "\" xmlns:ri=\"" + RiNamespace + "\">" + prepared + "</mdd-root>";
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                IgnoreProcessingInstructions = true,
                MaxCharactersInDocument = MaxDocumentChars * 2L
            };
            try
            {
                using var reader = XmlReader.Create(new StringReader(wrapped), settings);
                return XElement.Load(reader, LoadOptions.None);
            }
            catch (XmlException)
            {
                return null;
            }
        }

        private static string NormalizeSource(string? source) =>
            WikiRoundTripHeader.Strip(source ?? string.Empty, out _).Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
    }
}
