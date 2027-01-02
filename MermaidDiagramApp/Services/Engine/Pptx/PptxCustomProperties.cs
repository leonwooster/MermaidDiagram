using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 <c>docProps/custom.xml</c> (§5.1): string properties such as <c>mdd.app.version</c>,
    /// <c>mdd.source.file</c>, <c>mdd.diagram.id</c>, <c>mdd.source.sha256</c>, <c>mdd.walkthrough.steps</c>.
    /// Written only when there is at least one usable property; names are sorted ordinally.
    /// </summary>
    public static class PptxCustomProperties
    {
        public const string ContentType = "application/vnd.openxmlformats-officedocument.custom-properties+xml";
        public const string RelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/custom-properties";
        public const string PartName = "docProps/custom.xml";
        public const string FormatId = "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}";
        public const int MaxNameLength = 255;
        public const int MaxValueLength = 4096;

        public const string AppVersion = "mdd.app.version";
        public const string SourceFile = "mdd.source.file";
        public const string DiagramId = "mdd.diagram.id";
        public const string SourceSha256 = "mdd.source.sha256";
        public const string WalkthroughSteps = "mdd.walkthrough.steps";

        private static readonly XNamespace Cust = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
        private static readonly XNamespace Vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";

        /// <summary>The usable (name, value) pairs: sanitized, single-line, non-empty names, distinct, sorted.</summary>
        public static IReadOnlyList<KeyValuePair<string, string>> Normalize(IReadOnlyDictionary<string, string>? properties)
        {
            if (properties == null || properties.Count == 0) return Array.Empty<KeyValuePair<string, string>>();
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in properties)
            {
                var name = OneLine(key);
                if (name.Length == 0) continue;
                if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength);
                var text = PptxDeckBuilderService.SanitizeXmlText(value);
                if (text.Length > MaxValueLength) text = text.Substring(0, MaxValueLength);
                result[name] = text;
            }
            return result.ToList();
        }

        public static bool HasAny(IReadOnlyDictionary<string, string>? properties) => Normalize(properties).Count > 0;

        /// <summary>The custom properties part (pids start at 2, as Office writes them).</summary>
        public static XDocument Build(IReadOnlyDictionary<string, string>? properties)
        {
            var root = new XElement(Cust + "Properties", new XAttribute(XNamespace.Xmlns + "vt", Vt));
            var pid = 2;
            foreach (var (name, value) in Normalize(properties))
            {
                root.Add(new XElement(Cust + "property",
                    new XAttribute("fmtid", FormatId),
                    new XAttribute("pid", pid++),
                    new XAttribute("name", name),
                    new XElement(Vt + "lpwstr", value)));
            }
            return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
        }

        private static string OneLine(string? text) =>
            PptxDeckBuilderService.SanitizeXmlText(text).Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
    }
}
