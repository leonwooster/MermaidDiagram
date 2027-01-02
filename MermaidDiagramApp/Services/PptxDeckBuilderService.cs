using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One diagram slide: its title and the rendered PNG (null when the diagram could not be
    /// rendered; the slide then shows <see cref="FallbackText"/>). Pixel sizes are used for the
    /// aspect ratio; ≤ 0 = read from the PNG header.
    /// </summary>
    public sealed record PptxSlideContent(string Title, byte[]? Png, int PixelWidth, int PixelHeight)
    {
        /// <summary>Speaker notes (paragraphs split on newlines); null or blank = no notes page.</summary>
        public string? Notes { get; init; }

        /// <summary>Picture description for screen readers (<c>cNvPr descr</c>); null = the title.</summary>
        public string? AltText { get; init; }

        /// <summary>Shown when <see cref="Png"/> is null; null = "Diagram could not be rendered".</summary>
        public string? FallbackText { get; init; }

        /// <summary>v2.1: sanitized SVG embedded next to the PNG (<c>asvg:svgBlip</c>); ignored without a PNG or when unsafe.</summary>
        public string? Svg { get; init; }

        /// <summary>v2.1: spotlight callout (fractions of the picture box).</summary>
        public PptxCallout? Callout { get; init; }

        /// <summary>v2.1: step badge text such as "3 / 8".</summary>
        public string? StepBadge { get; init; }

        /// <summary>v2.1: small line under the title.</summary>
        public string? Subtitle { get; init; }

        /// <summary>v2.1: monospace source text shown when there is no PNG (e.g. the CLI without a renderer).</summary>
        public string? SourceText { get; init; }
    }

    /// <summary>v2.1 spotlight callout: focus box as fractions 0..1 of the picture box, and the callout text.</summary>
    public sealed record PptxCallout(double X, double Y, double Width, double Height, string Text);

    /// <summary>v2.1 theme style of the slide master (background and text colours in theme1).</summary>
    public enum PptxThemeStyle { Light, Dark }

    /// <summary>The deck: its title (title slide and document properties) and the diagram slides in order.</summary>
    public sealed record PptxDeckContent(string Title, IReadOnlyList<PptxSlideContent> Slides)
    {
        /// <summary>Title slide subtitle; null = "Generated with MermaidDiagram".</summary>
        public string? Subtitle { get; init; }

        /// <summary><c>dc:creator</c>; null = "MermaidDiagram".</summary>
        public string? Author { get; init; }
    }

    public sealed record PptxDeckOptions
    {
        public bool IncludeTitleSlide { get; init; } = true;

        /// <summary>Created/modified timestamp; null = now (tests pass a fixed value for reproducible bytes).</summary>
        public DateTimeOffset? Created { get; init; }

        /// <summary>Theme font (major and minor Latin typeface).</summary>
        public string LatinFont { get; init; } = "Segoe UI";

        /// <summary>Theme accent1 as RRGGBB; anything else falls back to <see cref="PptxDeckBuilderService.DefaultAccentHex"/>.</summary>
        public string AccentHex { get; init; } = PptxDeckBuilderService.DefaultAccentHex;

        /// <summary>v2.1: Dark gives a dark master background (bg1 0D1117, tx1 E6EDF3).</summary>
        public PptxThemeStyle ThemeStyle { get; init; } = PptxThemeStyle.Light;

        /// <summary>v2.1: <c>docProps/custom.xml</c> string properties (written only when non-empty).</summary>
        public IReadOnlyDictionary<string, string>? CustomProperties { get; init; }

        /// <summary>v2.1: optional intro slide after the title slide (title; null = "Introduction" when <see cref="IntroNotes"/> is set).</summary>
        public string? IntroTitle { get; init; }

        /// <summary>v2.1: intro slide text and speaker notes.</summary>
        public string? IntroNotes { get; init; }
    }

    /// <summary>A rectangle in EMUs (English Metric Units: 914400 per inch).</summary>
    public readonly record struct PptxRect(long X, long Y, long Cx, long Cy);

    /// <summary>
    /// Builds a minimal, schema-valid PowerPoint (.pptx, ECMA-376 PresentationML) deck: an optional
    /// title slide, then one "Title Only" slide per diagram with the PNG fitted under the title,
    /// optional speaker notes. Written with <see cref="ZipArchive"/> and <see cref="XDocument"/> only
    /// (no Office SDK): user text only ever reaches the package as XML text/attribute values, entry
    /// names are generated, and entry order and timestamps are fixed so the bytes are reproducible.
    /// </summary>
    public static class PptxDeckBuilderService
    {
        public const long SlideWidthEmu = 12192000;           // 13.333 in, 16:9
        public const long SlideHeightEmu = 6858000;           // 7.5 in
        public const long NotesWidthEmu = 6858000;
        public const long NotesHeightEmu = 9144000;
        public const long EmuPerPixel96 = 9525;
        public const string DefaultAccentHex = "0969DA";
        public const string DefaultFont = "Segoe UI";
        public const string DefaultFallbackText = "Diagram could not be rendered";
        public const string DefaultSubtitle = "Generated with MermaidDiagram";
        public const string ApplicationName = "MermaidDiagram";

        /// <summary>Area for the diagram picture: 0.5" margins, under the title.</summary>
        public static readonly PptxRect ContentBox = new(457200, 1325563, 11277600, 5075237);

        /// <summary>Fixed ZIP entry timestamp (the DOS epoch) for reproducible output.</summary>
        internal static readonly DateTimeOffset EntryTimestamp = new(new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Unspecified), TimeSpan.Zero);

        private const int FirstSlideId = 256;
        private const uint MasterId = 2147483648;
        private const uint TitleLayoutId = 2147483649;
        private const uint TitleOnlyLayoutId = 2147483650;
        private const uint CaptionLayoutId = 2147483651;

        /// <summary>v2.1: picture area when a slide has a subtitle line.</summary>
        public static readonly PptxRect SubtitledContentBox = new(457200, 1783080, 11277600, 4617720);

        /// <summary>v2.1: the subtitle line under the title.</summary>
        public static readonly PptxRect SubtitleBand = new(457200, 1325563, 11277600, 411480);

        public const string DefaultIntroTitle = "Introduction";
        public const string SourceFont = "Consolas";

        #region Namespaces, content and relationship types

        private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
        private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace PackageRels = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
        private static readonly XNamespace DcTerms = "http://purl.org/dc/terms/";
        private static readonly XNamespace DcmiType = "http://purl.org/dc/dcmitype/";
        private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
        private static readonly XNamespace ExtendedProps = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";
        private static readonly XNamespace Vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";

        private const string OfficeRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        private const string RelOfficeDocument = OfficeRel + "officeDocument";
        private const string RelCoreProperties = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";
        private const string RelExtendedProperties = OfficeRel + "extended-properties";
        private const string RelSlideMaster = OfficeRel + "slideMaster";
        private const string RelSlideLayout = OfficeRel + "slideLayout";
        private const string RelSlide = OfficeRel + "slide";
        private const string RelNotesMaster = OfficeRel + "notesMaster";
        private const string RelNotesSlide = OfficeRel + "notesSlide";
        private const string RelTheme = OfficeRel + "theme";
        private const string RelImage = OfficeRel + "image";
        private const string RelPresProps = OfficeRel + "presProps";
        private const string RelViewProps = OfficeRel + "viewProps";
        private const string RelTableStyles = OfficeRel + "tableStyles";

        private const string PmlType = "application/vnd.openxmlformats-officedocument.presentationml.";
        internal const string CtPresentation = PmlType + "presentation.main+xml";
        internal const string CtSlideMaster = PmlType + "slideMaster+xml";
        internal const string CtSlideLayout = PmlType + "slideLayout+xml";
        internal const string CtSlide = PmlType + "slide+xml";
        internal const string CtNotesMaster = PmlType + "notesMaster+xml";
        internal const string CtNotesSlide = PmlType + "notesSlide+xml";
        internal const string CtPresProps = PmlType + "presProps+xml";
        internal const string CtViewProps = PmlType + "viewProps+xml";
        internal const string CtTableStyles = PmlType + "tableStyles+xml";
        internal const string CtTheme = "application/vnd.openxmlformats-officedocument.theme+xml";
        internal const string CtCoreProperties = "application/vnd.openxmlformats-package.core-properties+xml";
        internal const string CtExtendedProperties = "application/vnd.openxmlformats-officedocument.extended-properties+xml";
        internal const string CtRelationships = "application/vnd.openxmlformats-package.relationships+xml";

        private const string DefaultTableStyleId = "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}";

        private static readonly Regex HexColor = new("^[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

        #endregion

        #region Public API

        /// <summary>The .pptx file bytes for <paramref name="deck"/>.</summary>
        public static byte[] Build(PptxDeckContent deck, PptxDeckOptions? options = null)
        {
            using var stream = new MemoryStream();
            Write(deck, stream, options);
            return stream.ToArray();
        }

        /// <summary>Writes the .pptx package to <paramref name="output"/> (left open).</summary>
        public static void Write(PptxDeckContent deck, Stream output, PptxDeckOptions? options = null)
        {
            if (deck == null) throw new ArgumentNullException(nameof(deck));
            if (output == null) throw new ArgumentNullException(nameof(output));
            options ??= new PptxDeckOptions();

            var parts = BuildParts(deck, options);
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var (name, bytes) in parts)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = EntryTimestamp;
                using var entryStream = entry.Open();
                entryStream.Write(bytes, 0, bytes.Length);
            }
        }

        /// <summary>
        /// The largest rectangle with the image's aspect ratio that fits <paramref name="box"/>,
        /// centred in it (images are scaled up to the box as well as down). EMUs are rounded.
        /// </summary>
        public static PptxRect FitImage(int pixelWidth, int pixelHeight, PptxRect box)
        {
            if (pixelWidth <= 0) throw new ArgumentOutOfRangeException(nameof(pixelWidth), "The image width must be positive.");
            if (pixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(pixelHeight), "The image height must be positive.");
            if (box.Cx <= 0 || box.Cy <= 0) throw new ArgumentOutOfRangeException(nameof(box), "The box must have a positive size.");

            var width = (double)pixelWidth * EmuPerPixel96;
            var height = (double)pixelHeight * EmuPerPixel96;
            var scale = System.Math.Min(box.Cx / width, box.Cy / height);

            var cx = System.Math.Clamp((long)System.Math.Round(width * scale, MidpointRounding.AwayFromZero), 1, box.Cx);
            var cy = System.Math.Clamp((long)System.Math.Round(height * scale, MidpointRounding.AwayFromZero), 1, box.Cy);
            return new PptxRect(box.X + (box.Cx - cx) / 2, box.Y + (box.Cy - cy) / 2, cx, cy);
        }

        /// <summary>
        /// <paramref name="text"/> without characters XML 1.0 can't carry (control characters other
        /// than tab/LF/CR, unpaired surrogates, U+FFFE/U+FFFF). Null → empty.
        /// </summary>
        public static string SanitizeXmlText(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            StringBuilder? builder = null;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (XmlConvert.IsXmlChar(c))
                {
                    builder?.Append(c);
                    continue;
                }
                if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], c))
                {
                    builder?.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }
                builder ??= new StringBuilder(text, 0, i, text.Length);
            }
            return builder?.ToString() ?? text;
        }

        #endregion

        #region Package assembly

        private sealed class SlidePlan
        {
            public int Number { get; init; }
            public bool IsTitleSlide { get; init; }
            public PptxSlideContent? Content { get; init; }
            public int? ImageNumber { get; init; }
            public PptxRect PictureBox { get; init; }
            public int? NotesNumber { get; init; }
            public string? Notes { get; init; }
            public int? SvgIndex { get; init; }
            public int? SvgNumber { get; set; }
            public bool UsesCaptionLayout { get; init; }
        }

        /// <summary>Every package part, in the fixed entry order ([Content_Types].xml first).</summary>
        private static List<(string Name, byte[] Bytes)> BuildParts(PptxDeckContent deck, PptxDeckOptions options)
        {
            var slides = new List<SlidePlan>();
            var images = new List<byte[]>();
            var svgs = new List<byte[]>();
            var notesCount = 0;

            if (options.IncludeTitleSlide)
            {
                slides.Add(new SlidePlan { Number = 1, IsTitleSlide = true });
            }

            IEnumerable<PptxSlideContent> contents = deck.Slides ?? Array.Empty<PptxSlideContent>();
            if (!string.IsNullOrWhiteSpace(options.IntroTitle) || !string.IsNullOrWhiteSpace(options.IntroNotes))
            {
                var introTitle = string.IsNullOrWhiteSpace(options.IntroTitle) ? DefaultIntroTitle : options.IntroTitle!;
                var intro = new PptxSlideContent(introTitle, null, 0, 0)
                {
                    Notes = options.IntroNotes,
                    FallbackText = string.IsNullOrWhiteSpace(options.IntroNotes) ? introTitle : options.IntroNotes
                };
                contents = new[] { intro }.Concat(contents);
            }

            foreach (var content in contents)
            {
                if (content == null) continue;

                int? imageNumber = null;
                int? svgIndex = null;
                var usesCaption = !string.IsNullOrWhiteSpace(content.Subtitle) || content.Callout != null || !string.IsNullOrWhiteSpace(content.StepBadge);
                var area = string.IsNullOrWhiteSpace(content.Subtitle) ? ContentBox : SubtitledContentBox;
                var box = area;
                if (content.Png is { Length: > 0 } png)
                {
                    images.Add(png);
                    imageNumber = images.Count;
                    var width = content.PixelWidth;
                    var height = content.PixelHeight;
                    if ((width <= 0 || height <= 0) && PngInfo.TryReadSize(png, out var w, out var h))
                    {
                        width = w;
                        height = h;
                    }
                    // Unknown size: stretch to the box rather than fail the deck
                    if (width > 0 && height > 0) box = FitImage(width, height, area);
                    if (content.Svg != null && PptxSvgBlip.IsSafe(content.Svg))
                    {
                        svgs.Add(new UTF8Encoding(false).GetBytes(content.Svg));
                        svgIndex = svgs.Count;
                    }
                }

                var notes = NormalizeNewlines(SanitizeXmlText(content.Notes)).Trim();
                int? notesNumber = notes.Length > 0 ? ++notesCount : null;
                slides.Add(new SlidePlan
                {
                    Number = slides.Count + 1,
                    Content = content,
                    ImageNumber = imageNumber,
                    PictureBox = box,
                    NotesNumber = notesNumber,
                    Notes = notesNumber.HasValue ? notes : null,
                    SvgIndex = svgIndex,
                    UsesCaptionLayout = usesCaption
                });
            }

            foreach (var slide in slides)
            {
                if (slide.SvgIndex is { } svgIndexValue) slide.SvgNumber = images.Count + svgIndexValue;
            }

            var hasNotes = notesCount > 0;
            var hasSvg = svgs.Count > 0;
            var hasCaptionLayout = slides.Any(s => s.UsesCaptionLayout);
            var dark = options.ThemeStyle == PptxThemeStyle.Dark;
            var hasCustom = PptxCustomProperties.HasAny(options.CustomProperties);
            var accent = options.AccentHex != null && HexColor.IsMatch(options.AccentHex) ? options.AccentHex.ToUpperInvariant() : DefaultAccentHex;
            var font = SingleLine(options.LatinFont);
            if (font.Length == 0) font = DefaultFont;
            var created = (options.Created ?? DateTimeOffset.UtcNow).ToUniversalTime();

            var parts = new List<(string Name, XDocument? Xml, byte[]? Bytes, string? ContentType)>();
            void AddXml(string name, XDocument xml, string? contentType) => parts.Add((name, xml, null, contentType));

            var rootRels = new List<(string, string)>
            {
                (RelOfficeDocument, "ppt/presentation.xml"),
                (RelCoreProperties, "docProps/core.xml"),
                (RelExtendedProperties, "docProps/app.xml")
            };
            if (hasCustom) rootRels.Add((PptxCustomProperties.RelationshipType, PptxCustomProperties.PartName));
            AddXml("_rels/.rels", Relationships(rootRels.ToArray()), null);
            AddXml("docProps/core.xml", CorePropertiesXml(deck, created), CtCoreProperties);
            AddXml("docProps/app.xml", AppPropertiesXml(slides.Count), CtExtendedProperties);
            if (hasCustom) AddXml(PptxCustomProperties.PartName, PptxCustomProperties.Build(options.CustomProperties), PptxCustomProperties.ContentType);
            AddXml("ppt/presentation.xml", PresentationXml(slides.Count, hasNotes), CtPresentation);

            var presentationRels = new List<(string, string)> { (RelSlideMaster, "slideMasters/slideMaster1.xml") };
            presentationRels.AddRange(slides.Select(s => (RelSlide, $"slides/slide{s.Number}.xml")));
            if (hasNotes) presentationRels.Add((RelNotesMaster, "notesMasters/notesMaster1.xml"));
            presentationRels.Add((RelPresProps, "presProps.xml"));
            presentationRels.Add((RelViewProps, "viewProps.xml"));
            presentationRels.Add((RelTheme, "theme/theme1.xml"));
            presentationRels.Add((RelTableStyles, "tableStyles.xml"));
            AddXml("ppt/_rels/presentation.xml.rels", Relationships(presentationRels.ToArray()), null);

            AddXml("ppt/presProps.xml", PmlRoot("presentationPr"), CtPresProps);
            AddXml("ppt/viewProps.xml", PmlRoot("viewPr"), CtViewProps);
            AddXml("ppt/tableStyles.xml", TableStylesXml(), CtTableStyles);
            AddXml("ppt/theme/theme1.xml", ThemeXml("MermaidDiagram", accent, font, dark), CtTheme);

            AddXml("ppt/slideMasters/slideMaster1.xml", SlideMasterXml(hasCaptionLayout, dark), CtSlideMaster);
            var masterRels = new List<(string, string)>
            {
                (RelSlideLayout, "../slideLayouts/slideLayout1.xml"),
                (RelSlideLayout, "../slideLayouts/slideLayout2.xml"),
                (RelTheme, "../theme/theme1.xml")
            };
            if (hasCaptionLayout) masterRels.Add((RelSlideLayout, "../slideLayouts/slideLayout3.xml"));
            AddXml("ppt/slideMasters/_rels/slideMaster1.xml.rels", Relationships(masterRels.ToArray()), null);
            AddXml("ppt/slideLayouts/slideLayout1.xml", TitleLayoutXml(), CtSlideLayout);
            AddXml("ppt/slideLayouts/_rels/slideLayout1.xml.rels", Relationships((RelSlideMaster, "../slideMasters/slideMaster1.xml")), null);
            AddXml("ppt/slideLayouts/slideLayout2.xml", TitleOnlyLayoutXml(), CtSlideLayout);
            AddXml("ppt/slideLayouts/_rels/slideLayout2.xml.rels", Relationships((RelSlideMaster, "../slideMasters/slideMaster1.xml")), null);
            if (hasCaptionLayout)
            {
                AddXml("ppt/slideLayouts/slideLayout3.xml", CaptionLayoutXml(), CtSlideLayout);
                AddXml("ppt/slideLayouts/_rels/slideLayout3.xml.rels", Relationships((RelSlideMaster, "../slideMasters/slideMaster1.xml")), null);
            }

            if (hasNotes)
            {
                AddXml("ppt/notesMasters/notesMaster1.xml", NotesMasterXml(), CtNotesMaster);
                AddXml("ppt/notesMasters/_rels/notesMaster1.xml.rels", Relationships((RelTheme, "../theme/theme2.xml")), null);
                AddXml("ppt/theme/theme2.xml", ThemeXml("MermaidDiagram Notes", accent, font), CtTheme);
            }

            foreach (var slide in slides)
            {
                var rels = new List<(string, string)>
                {
                    (RelSlideLayout, slide.IsTitleSlide ? "../slideLayouts/slideLayout1.xml"
                        : slide.UsesCaptionLayout ? "../slideLayouts/slideLayout3.xml" : "../slideLayouts/slideLayout2.xml")
                };
                string? imageRelId = null;
                string? svgRelId = null;
                if (slide.ImageNumber is { } image)
                {
                    rels.Add((RelImage, $"../media/image{image}.png"));
                    imageRelId = "rId" + rels.Count;
                }
                if (slide.SvgNumber is { } svgNumber)
                {
                    rels.Add((RelImage, $"../media/image{svgNumber}.svg"));
                    svgRelId = "rId" + rels.Count;
                }
                if (slide.NotesNumber is { } notesNumber) rels.Add((RelNotesSlide, $"../notesSlides/notesSlide{notesNumber}.xml"));

                var xml = slide.IsTitleSlide
                    ? TitleSlideXml(SingleLine(deck.Title), deck.Subtitle == null ? DefaultSubtitle : SingleLine(deck.Subtitle))
                    : DiagramSlideXml(slide, imageRelId, svgRelId);
                AddXml($"ppt/slides/slide{slide.Number}.xml", xml, CtSlide);
                AddXml($"ppt/slides/_rels/slide{slide.Number}.xml.rels", Relationships(rels.ToArray()), null);
            }

            foreach (var slide in slides.Where(s => s.NotesNumber.HasValue))
            {
                var number = slide.NotesNumber!.Value;
                AddXml($"ppt/notesSlides/notesSlide{number}.xml", NotesSlideXml(slide.Notes!), CtNotesSlide);
                AddXml($"ppt/notesSlides/_rels/notesSlide{number}.xml.rels", Relationships(
                    (RelNotesMaster, "../notesMasters/notesMaster1.xml"),
                    (RelSlide, $"../slides/slide{slide.Number}.xml")), null);
            }

            for (var i = 0; i < images.Count; i++)
            {
                parts.Add(($"ppt/media/image{i + 1}.png", null, images[i], null));
            }
            for (var i = 0; i < svgs.Count; i++)
            {
                parts.Add(($"ppt/media/image{images.Count + i + 1}.svg", null, svgs[i], null));
            }

            var result = new List<(string Name, byte[] Bytes)>
            {
                ("[Content_Types].xml", Serialize(ContentTypesXml(parts.Where(p => p.ContentType != null).Select(p => (p.Name, p.ContentType!)), hasSvg)))
            };
            result.AddRange(parts.Select(p => (p.Name, p.Bytes ?? Serialize(p.Xml!))));
            return result;
        }

        private static byte[] Serialize(XDocument document)
        {
            using var stream = new MemoryStream();
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                Indent = false,
                NewLineHandling = NewLineHandling.Entitize
            };
            using (var writer = XmlWriter.Create(stream, settings))
            {
                document.Save(writer);
            }
            return stream.ToArray();
        }

        private static XDocument Document(XElement root) => new(new XDeclaration("1.0", "UTF-8", "yes"), root);

        private static XDocument ContentTypesXml(IEnumerable<(string Name, string ContentType)> overrides, bool svg = false)
        {
            var root = new XElement(ContentTypesNs + "Types",
                new XElement(ContentTypesNs + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", CtRelationships)),
                new XElement(ContentTypesNs + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(ContentTypesNs + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")));
            if (svg) root.Add(new XElement(ContentTypesNs + "Default", new XAttribute("Extension", "svg"), new XAttribute("ContentType", PptxSvgBlip.ContentType)));
            foreach (var (name, contentType) in overrides)
            {
                root.Add(new XElement(ContentTypesNs + "Override", new XAttribute("PartName", "/" + name), new XAttribute("ContentType", contentType)));
            }
            return Document(root);
        }

        /// <summary>A relationships part; ids are rId1, rId2… in the given order.</summary>
        private static XDocument Relationships(params (string Type, string Target)[] relationships)
        {
            var root = new XElement(PackageRels + "Relationships");
            for (var i = 0; i < relationships.Length; i++)
            {
                root.Add(new XElement(PackageRels + "Relationship",
                    new XAttribute("Id", "rId" + (i + 1)),
                    new XAttribute("Type", relationships[i].Type),
                    new XAttribute("Target", relationships[i].Target)));
            }
            return Document(root);
        }

        #endregion

        #region Document properties and presentation

        private static XDocument CorePropertiesXml(PptxDeckContent deck, DateTimeOffset created)
        {
            var timestamp = created.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            var creator = string.IsNullOrWhiteSpace(deck.Author) ? ApplicationName : SingleLine(deck.Author);
            return Document(new XElement(Cp + "coreProperties",
                new XAttribute(XNamespace.Xmlns + "cp", Cp),
                new XAttribute(XNamespace.Xmlns + "dc", Dc),
                new XAttribute(XNamespace.Xmlns + "dcterms", DcTerms),
                new XAttribute(XNamespace.Xmlns + "dcmitype", DcmiType),
                new XAttribute(XNamespace.Xmlns + "xsi", Xsi),
                new XElement(Dc + "title", SingleLine(deck.Title)),
                new XElement(Dc + "creator", creator),
                new XElement(Cp + "lastModifiedBy", creator),
                new XElement(DcTerms + "created", new XAttribute(Xsi + "type", "dcterms:W3CDTF"), timestamp),
                new XElement(DcTerms + "modified", new XAttribute(Xsi + "type", "dcterms:W3CDTF"), timestamp)));
        }

        private static XDocument AppPropertiesXml(int slideCount) =>
            Document(new XElement(ExtendedProps + "Properties",
                new XAttribute(XNamespace.Xmlns + "vt", Vt),
                new XElement(ExtendedProps + "PresentationFormat", "Widescreen"),
                new XElement(ExtendedProps + "Slides", slideCount.ToString(CultureInfo.InvariantCulture)),
                new XElement(ExtendedProps + "Application", ApplicationName)));

        private static XElement PmlRootElement(string name, params object[] content)
        {
            var root = new XElement(P + name,
                new XAttribute(XNamespace.Xmlns + "a", A),
                new XAttribute(XNamespace.Xmlns + "r", R),
                new XAttribute(XNamespace.Xmlns + "p", P));
            root.Add(content);
            return root;
        }

        private static XDocument PmlRoot(string name, params object[] content) => Document(PmlRootElement(name, content));

        private static XDocument PresentationXml(int slideCount, bool hasNotes)
        {
            var root = PmlRootElement("presentation", new XAttribute("saveSubsetFonts", "1"));
            root.Add(new XElement(P + "sldMasterIdLst",
                new XElement(P + "sldMasterId", new XAttribute("id", MasterId), new XAttribute(R + "id", "rId1"))));
            if (hasNotes)
            {
                root.Add(new XElement(P + "notesMasterIdLst",
                    new XElement(P + "notesMasterId", new XAttribute(R + "id", "rId" + (slideCount + 2)))));
            }
            if (slideCount > 0)
            {
                root.Add(new XElement(P + "sldIdLst",
                    Enumerable.Range(0, slideCount).Select(i => new XElement(P + "sldId",
                        new XAttribute("id", FirstSlideId + i),
                        new XAttribute(R + "id", "rId" + (i + 2))))));
            }
            root.Add(new XElement(P + "sldSz", new XAttribute("cx", SlideWidthEmu), new XAttribute("cy", SlideHeightEmu)));
            root.Add(new XElement(P + "notesSz", new XAttribute("cx", NotesWidthEmu), new XAttribute("cy", NotesHeightEmu)));
            root.Add(new XElement(P + "defaultTextStyle",
                new XElement(A + "defPPr", new XElement(A + "defRPr", new XAttribute("lang", "en-US"))),
                new XElement(A + "lvl1pPr", new XAttribute("marL", 0), new XAttribute("algn", "l"), new XAttribute("defTabSz", 914400),
                    DefRPr(1800, "tx1", "+mn-lt"))));
            return Document(root);
        }

        private static XDocument TableStylesXml() =>
            Document(new XElement(A + "tblStyleLst",
                new XAttribute(XNamespace.Xmlns + "a", A),
                new XAttribute("def", DefaultTableStyleId)));

        #endregion

        #region Theme

        private static XDocument ThemeXml(string name, string accent, string font, bool dark = false)
        {
            XElement Srgb(string slot, string hex) => new(A + slot, new XElement(A + "srgbClr", new XAttribute("val", hex)));
            XElement PhClrFill() => new(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", "phClr")));
            XElement FontSet(string element) => new(A + element,
                new XElement(A + "latin", new XAttribute("typeface", font)),
                new XElement(A + "ea", new XAttribute("typeface", string.Empty)),
                new XElement(A + "cs", new XAttribute("typeface", string.Empty)));
            XElement Line(int width) => new(A + "ln",
                new XAttribute("w", width), new XAttribute("cap", "flat"), new XAttribute("cmpd", "sng"), new XAttribute("algn", "ctr"),
                PhClrFill(),
                new XElement(A + "prstDash", new XAttribute("val", "solid")),
                new XElement(A + "miter", new XAttribute("lim", 800000)));
            XElement Effect() => new(A + "effectStyle", new XElement(A + "effectLst"));

            return Document(new XElement(A + "theme",
                new XAttribute(XNamespace.Xmlns + "a", A),
                new XAttribute("name", name),
                new XElement(A + "themeElements",
                    new XElement(A + "clrScheme", new XAttribute("name", "MermaidDiagram"),
                        Srgb("dk1", dark ? "E6EDF3" : "000000"),
                        Srgb("lt1", dark ? "0D1117" : "FFFFFF"),
                        Srgb("dk2", dark ? "C9D1D9" : "1F2328"),
                        Srgb("lt2", dark ? "161B22" : "F6F8FA"),
                        Srgb("accent1", accent),
                        Srgb("accent2", "1A7F37"),
                        Srgb("accent3", "9A6700"),
                        Srgb("accent4", "8250DF"),
                        Srgb("accent5", "CF222E"),
                        Srgb("accent6", "BC4C00"),
                        Srgb("hlink", "0969DA"),
                        Srgb("folHlink", "8250DF")),
                    new XElement(A + "fontScheme", new XAttribute("name", "MermaidDiagram"),
                        FontSet("majorFont"),
                        FontSet("minorFont")),
                    new XElement(A + "fmtScheme", new XAttribute("name", "MermaidDiagram"),
                        new XElement(A + "fillStyleLst", PhClrFill(), PhClrFill(), PhClrFill()),
                        new XElement(A + "lnStyleLst", Line(6350), Line(12700), Line(19050)),
                        new XElement(A + "effectStyleLst", Effect(), Effect(), Effect()),
                        new XElement(A + "bgFillStyleLst", PhClrFill(), PhClrFill(), PhClrFill()))),
                new XElement(A + "objectDefaults"),
                new XElement(A + "extraClrSchemeLst")));
        }

        #endregion

        #region Masters and layouts

        private static XElement ClrMap() => new(P + "clrMap",
            new XAttribute("bg1", "lt1"), new XAttribute("tx1", "dk1"), new XAttribute("bg2", "lt2"), new XAttribute("tx2", "dk2"),
            new XAttribute("accent1", "accent1"), new XAttribute("accent2", "accent2"), new XAttribute("accent3", "accent3"),
            new XAttribute("accent4", "accent4"), new XAttribute("accent5", "accent5"), new XAttribute("accent6", "accent6"),
            new XAttribute("hlink", "hlink"), new XAttribute("folHlink", "folHlink"));

        private static XElement MasterClrMapOverride() => new(P + "clrMapOvr", new XElement(A + "masterClrMapping"));

        private static XElement DefRPr(int size, string color, string typeface) => new(A + "defRPr",
            new XAttribute("sz", size), new XAttribute("kern", 1200),
            new XElement(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", color))),
            new XElement(A + "latin", new XAttribute("typeface", typeface)),
            new XElement(A + "ea", new XAttribute("typeface", typeface.Replace("-lt", "-ea", StringComparison.Ordinal))),
            new XElement(A + "cs", new XAttribute("typeface", typeface.Replace("-lt", "-cs", StringComparison.Ordinal))));

        /// <summary>The shape tree with its required group properties, then <paramref name="shapes"/>.</summary>
        private static XElement CommonSlideData(string? name, params XElement[] shapes)
        {
            var cSld = new XElement(P + "cSld");
            if (name != null) cSld.Add(new XAttribute("name", name));
            cSld.Add(new XElement(P + "spTree",
                new XElement(P + "nvGrpSpPr",
                    new XElement(P + "cNvPr", new XAttribute("id", 1), new XAttribute("name", string.Empty)),
                    new XElement(P + "cNvGrpSpPr"),
                    new XElement(P + "nvPr")),
                new XElement(P + "grpSpPr",
                    new XElement(A + "xfrm",
                        new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                        new XElement(A + "ext", new XAttribute("cx", 0), new XAttribute("cy", 0)),
                        new XElement(A + "chOff", new XAttribute("x", 0), new XAttribute("y", 0)),
                        new XElement(A + "chExt", new XAttribute("cx", 0), new XAttribute("cy", 0)))),
                shapes));
            return cSld;
        }

        private static XElement Transform(PptxRect rect) => new(A + "xfrm",
            new XElement(A + "off", new XAttribute("x", rect.X), new XAttribute("y", rect.Y)),
            new XElement(A + "ext", new XAttribute("cx", rect.Cx), new XAttribute("cy", rect.Cy)));

        /// <summary>A placeholder shape; <paramref name="rect"/> null = inherit position from the layout/master.</summary>
        private static XElement Placeholder(int id, string name, string type, int? index, PptxRect? rect, XElement? textBody, bool noRotation = false)
        {
            var ph = new XElement(P + "ph", new XAttribute("type", type));
            if (index is { } idx) ph.Add(new XAttribute("idx", idx));

            var locks = new XElement(A + "spLocks", new XAttribute("noGrp", 1));
            if (noRotation)
            {
                locks.Add(new XAttribute("noRot", 1), new XAttribute("noChangeAspect", 1));
            }

            var spPr = new XElement(P + "spPr");
            if (rect is { } r)
            {
                spPr.Add(Transform(r), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")));
            }

            var shape = new XElement(P + "sp",
                new XElement(P + "nvSpPr",
                    new XElement(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", name)),
                    new XElement(P + "cNvSpPr", locks),
                    new XElement(P + "nvPr", ph)),
                spPr);
            if (textBody != null) shape.Add(textBody);
            return shape;
        }

        /// <summary>A text body with one paragraph per entry (an empty paragraph when there are none).</summary>
        private static XElement TextBody(IEnumerable<string> paragraphs, XElement? bodyProperties = null, string? alignment = null, int? size = null)
        {
            var body = new XElement(P + "txBody", bodyProperties ?? new XElement(A + "bodyPr"), new XElement(A + "lstStyle"));
            var any = false;
            foreach (var paragraph in paragraphs)
            {
                any = true;
                body.Add(Paragraph(paragraph, alignment, size));
            }
            if (!any) body.Add(Paragraph(string.Empty, alignment, size));
            return body;
        }

        private static XElement Paragraph(string text, string? alignment, int? size)
        {
            var paragraph = new XElement(A + "p");
            if (alignment != null) paragraph.Add(new XElement(A + "pPr", new XAttribute("algn", alignment)));

            XElement RunProperties(string element)
            {
                var properties = new XElement(A + element, new XAttribute("lang", "en-US"));
                if (size is { } sz) properties.Add(new XAttribute("sz", sz));
                properties.Add(new XAttribute("dirty", 0));
                return properties;
            }

            if (text.Length > 0)
            {
                paragraph.Add(new XElement(A + "r", RunProperties("rPr"), new XElement(A + "t", text)));
            }
            paragraph.Add(RunProperties("endParaRPr"));
            return paragraph;
        }

        private static readonly PptxRect MasterTitleBox = new(457200, 274638, 11277600, 1050925);
        private static readonly PptxRect CenteredTitleBox = new(1524000, 1122363, 9144000, 2387600);
        private static readonly PptxRect SubtitleBox = new(1524000, 3602038, 9144000, 1655762);

        private static XDocument SlideMasterXml(bool captionLayout = false, bool dark = false)
        {
            var title = Placeholder(2, "Title Placeholder 1", "title", null, MasterTitleBox,
                TextBody(new[] { "Click to edit Master title style" },
                    new XElement(A + "bodyPr", new XAttribute("vert", "horz"), new XAttribute("anchor", "ctr"), new XElement(A + "normAutofit"))));
            var body = Placeholder(3, "Text Placeholder 2", "body", 1, ContentBox,
                TextBody(new[] { "Click to edit Master text styles" },
                    new XElement(A + "bodyPr", new XAttribute("vert", "horz"), new XElement(A + "normAutofit"))));

            XElement Level(string element, int size, string color, string typeface, string? align = null)
            {
                var level = new XElement(A + element, new XAttribute("marL", 0), new XAttribute("indent", 0));
                if (align != null) level.Add(new XAttribute("algn", align));
                level.Add(new XElement(A + "buNone"), DefRPr(size, color, typeface));
                return level;
            }

            var commonSlideData = CommonSlideData(null, title, body);
            if (dark)
            {
                // Dark: paint the master background with bg1 (lt1 = 0D1117 in the dark theme)
                commonSlideData.AddFirst(new XElement(P + "bg",
                    new XElement(P + "bgRef", new XAttribute("idx", 1001), new XElement(A + "schemeClr", new XAttribute("val", "bg1")))));
            }
            var layoutIds = new XElement(P + "sldLayoutIdLst",
                new XElement(P + "sldLayoutId", new XAttribute("id", TitleLayoutId), new XAttribute(R + "id", "rId1")),
                new XElement(P + "sldLayoutId", new XAttribute("id", TitleOnlyLayoutId), new XAttribute(R + "id", "rId2")));
            if (captionLayout) layoutIds.Add(new XElement(P + "sldLayoutId", new XAttribute("id", CaptionLayoutId), new XAttribute(R + "id", "rId4")));

            return PmlRoot("sldMaster",
                commonSlideData,
                ClrMap(),
                layoutIds,
                new XElement(P + "txStyles",
                    new XElement(P + "titleStyle", Level("lvl1pPr", 3600, "tx1", "+mj-lt", "l")),
                    new XElement(P + "bodyStyle", Level("lvl1pPr", 2400, "tx1", "+mn-lt")),
                    new XElement(P + "otherStyle",
                        new XElement(A + "defPPr", new XElement(A + "defRPr", new XAttribute("lang", "en-US"))),
                        Level("lvl1pPr", 1800, "tx1", "+mn-lt"))));
        }

        private static XDocument TitleLayoutXml()
        {
            var title = Placeholder(2, "Title 1", "ctrTitle", null, CenteredTitleBox,
                TextBody(new[] { "Click to edit Master title style" }, new XElement(A + "bodyPr", new XAttribute("anchor", "b")), "ctr", 4400));
            var subtitle = Placeholder(3, "Subtitle 2", "subTitle", 1, SubtitleBox,
                TextBody(new[] { "Click to edit Master subtitle style" }, null, "ctr", 2000));
            return PmlRoot("sldLayout",
                new XAttribute("type", "title"), new XAttribute("preserve", 1),
                CommonSlideData("Title Slide", title, subtitle),
                MasterClrMapOverride());
        }

        private static XDocument TitleOnlyLayoutXml()
        {
            var title = Placeholder(2, "Title 1", "title", null, null, TextBody(new[] { "Click to edit Master title style" }));
            return PmlRoot("sldLayout",
                new XAttribute("type", "titleOnly"), new XAttribute("preserve", 1),
                CommonSlideData("Title Only", title),
                MasterClrMapOverride());
        }

        /// <summary>v2.1 layout 3 "Title, Diagram and Caption": a title; the slide adds its subtitle, callout and badge.</summary>
        private static XDocument CaptionLayoutXml()
        {
            var title = Placeholder(2, "Title 1", "title", null, null, TextBody(new[] { "Click to edit Master title style" }));
            return PmlRoot("sldLayout",
                new XAttribute("type", "cust"), new XAttribute("preserve", 1),
                CommonSlideData("Title, Diagram and Caption", title),
                MasterClrMapOverride());
        }

        private static XDocument NotesMasterXml()
        {
            var image = Placeholder(2, "Slide Image Placeholder 1", "sldImg", 2, new PptxRect(685800, 1143000, 5486400, 3086100), null, noRotation: true);
            var body = Placeholder(3, "Notes Placeholder 2", "body", 3, new PptxRect(685800, 4400550, 5486400, 3600450),
                TextBody(new[] { "Click to edit Master text styles" }));
            return PmlRoot("notesMaster",
                CommonSlideData(null, image, body),
                ClrMap(),
                new XElement(P + "notesStyle",
                    new XElement(A + "lvl1pPr", new XAttribute("marL", 0), new XAttribute("algn", "l"), DefRPr(1200, "tx1", "+mn-lt"))));
        }

        #endregion

        #region Slides

        private static XDocument TitleSlideXml(string title, string subtitle)
        {
            var titleShape = Placeholder(2, "Title 1", "ctrTitle", null, null, TextBody(new[] { title }));
            var subtitleShape = Placeholder(3, "Subtitle 2", "subTitle", 1, null, TextBody(new[] { subtitle }));
            return PmlRoot("sld", CommonSlideData(null, titleShape, subtitleShape), MasterClrMapOverride());
        }

        private static XDocument DiagramSlideXml(SlidePlan slide, string? imageRelId, string? svgRelId = null)
        {
            var content = slide.Content!;
            var title = SingleLine(content.Title);
            var titleShape = Placeholder(2, "Title 1", "title", null, null, TextBody(new[] { title }));

            XElement body;
            if (imageRelId != null)
            {
                var alt = SingleLine(string.IsNullOrWhiteSpace(content.AltText) ? content.Title : content.AltText);
                body = new XElement(P + "pic",
                    new XElement(P + "nvPicPr",
                        new XElement(P + "cNvPr", new XAttribute("id", 3), new XAttribute("name", $"Diagram {slide.ImageNumber}"), new XAttribute("descr", alt)),
                        new XElement(P + "cNvPicPr", new XElement(A + "picLocks", new XAttribute("noChangeAspect", 1))),
                        new XElement(P + "nvPr")),
                    new XElement(P + "blipFill",
                        svgRelId == null
                            ? new XElement(A + "blip", new XAttribute(R + "embed", imageRelId))
                            : new XElement(A + "blip", new XAttribute(R + "embed", imageRelId), PptxSvgBlip.BuildExtensionList(svgRelId)),
                        new XElement(A + "stretch", new XElement(A + "fillRect"))),
                    new XElement(P + "spPr",
                        Transform(slide.PictureBox),
                        new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
            }
            else if (!string.IsNullOrWhiteSpace(content.SourceText))
            {
                body = SourceTextShape(content.SourceText!, string.IsNullOrWhiteSpace(content.Subtitle) ? ContentBox : SubtitledContentBox);
            }
            else
            {
                var fallback = string.IsNullOrWhiteSpace(content.FallbackText) ? DefaultFallbackText : content.FallbackText;
                body = new XElement(P + "sp",
                    new XElement(P + "nvSpPr",
                        new XElement(P + "cNvPr", new XAttribute("id", 3), new XAttribute("name", "Fallback Text 2")),
                        new XElement(P + "cNvSpPr", new XAttribute("txBox", 1)),
                        new XElement(P + "nvPr")),
                    new XElement(P + "spPr",
                        Transform(ContentBox),
                        new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")),
                        new XElement(A + "noFill")),
                    TextBody(SplitParagraphs(fallback),
                        new XElement(A + "bodyPr", new XAttribute("wrap", "square"), new XAttribute("anchor", "ctr")), "ctr", 2400));
            }

            var shapes = new List<XElement> { titleShape, body };
            if (!string.IsNullOrWhiteSpace(content.Subtitle))
            {
                shapes.Add(new XElement(P + "sp",
                    new XElement(P + "nvSpPr",
                        new XElement(P + "cNvPr", new XAttribute("id", 4), new XAttribute("name", "Subtitle 3")),
                        new XElement(P + "cNvSpPr", new XAttribute("txBox", 1)),
                        new XElement(P + "nvPr")),
                    new XElement(P + "spPr",
                        Transform(SubtitleBand),
                        new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")),
                        new XElement(A + "noFill")),
                    TextBody(new[] { SingleLine(content.Subtitle) },
                        new XElement(A + "bodyPr", new XAttribute("wrap", "square"), new XAttribute("anchor", "t")), "l", 1600)));
            }
            if (content.Callout != null && imageRelId != null && !string.IsNullOrWhiteSpace(content.Callout.Text))
            {
                shapes.Add(PptxCalloutWriter.BuildCallout(5, content.Callout, slide.PictureBox));
            }
            if (!string.IsNullOrWhiteSpace(content.StepBadge))
            {
                shapes.Add(PptxCalloutWriter.BuildStepBadge(6, content.StepBadge!));
            }

            return PmlRoot("sld", CommonSlideData(null, shapes.ToArray()), MasterClrMapOverride());
        }

        /// <summary>v2.1: monospace text box with the Mermaid source (no rendered image available).</summary>
        private static XElement SourceTextShape(string source, PptxRect box)
        {
            var body = new XElement(P + "txBody",
                new XElement(A + "bodyPr", new XAttribute("wrap", "square"), new XAttribute("anchor", "t"), new XElement(A + "normAutofit")),
                new XElement(A + "lstStyle"));
            var lines = NormalizeNewlines(SanitizeXmlText(source)).Trim('\n').Split('\n').Take(200).ToList();
            foreach (var line in lines)
            {
                var text = line.TrimEnd().Replace("\t", "    ", StringComparison.Ordinal);
                var paragraph = new XElement(A + "p");
                if (text.Length > 0)
                {
                    paragraph.Add(new XElement(A + "r",
                        new XElement(A + "rPr", new XAttribute("lang", "en-US"), new XAttribute("sz", 1200), new XAttribute("dirty", 0),
                            new XElement(A + "latin", new XAttribute("typeface", SourceFont))),
                        new XElement(A + "t", text)));
                }
                paragraph.Add(new XElement(A + "endParaRPr", new XAttribute("lang", "en-US"), new XAttribute("sz", 1200), new XAttribute("dirty", 0)));
                body.Add(paragraph);
            }
            if (lines.Count == 0) body.Add(new XElement(A + "p", new XElement(A + "endParaRPr", new XAttribute("lang", "en-US"), new XAttribute("dirty", 0))));

            return new XElement(P + "sp",
                new XElement(P + "nvSpPr",
                    new XElement(P + "cNvPr", new XAttribute("id", 3), new XAttribute("name", "Source Text 2"), new XAttribute("descr", "Mermaid source")),
                    new XElement(P + "cNvSpPr", new XAttribute("txBox", 1)),
                    new XElement(P + "nvPr")),
                new XElement(P + "spPr",
                    Transform(box),
                    new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")),
                    new XElement(A + "noFill")),
                body);
        }

        private static XDocument NotesSlideXml(string notes)
        {
            var image = Placeholder(2, "Slide Image Placeholder 1", "sldImg", null, null, null, noRotation: true);
            var body = Placeholder(3, "Notes Placeholder 2", "body", 1, null, TextBody(notes.Split('\n').Select(line => line.TrimEnd())));
            return PmlRoot("notes", CommonSlideData(null, image, body), MasterClrMapOverride());
        }

        #endregion

        #region Text helpers

        private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

        /// <summary>Sanitized text on one line (titles, names, attribute values).</summary>
        private static string SingleLine(string? text)
        {
            var clean = NormalizeNewlines(SanitizeXmlText(text)).Replace('\n', ' ').Replace('\t', ' ');
            return Regex.Replace(clean, " {2,}", " ").Trim();
        }

        private static IEnumerable<string> SplitParagraphs(string? text) =>
            NormalizeNewlines(SanitizeXmlText(text)).Trim('\n').Split('\n').Select(line => line.TrimEnd());

        #endregion
    }
}
