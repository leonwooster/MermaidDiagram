using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>One rendered walkthrough frame: PNG (+ optional SVG) and the spotlight box in frame pixels.</summary>
    public sealed record WalkthroughPptxFrame(int StepIndex, byte[] Png, int PixelWidth, int PixelHeight, string? Svg, PptxFocusBox? Focus);

    /// <summary>A spotlight box in frame pixels.</summary>
    public sealed record PptxFocusBox(double X, double Y, double Width, double Height);

    public sealed record WalkthroughPptxOptions(string? Subtitle, string? Author, bool IncludeIntroSlide = true, bool IncludeCallouts = true,
        bool IncludeStepBadges = true, bool IncludeSourceInNotes = false, bool EmbedSvg = true, PptxThemeStyle Theme = PptxThemeStyle.Light)
    {
        /// <summary>Workspace-relative path of the document ('/' separators): <c>mdd.source.file</c> and the diagram id hash.</summary>
        public string? DocumentRelativePath { get; init; }

        /// <summary>Fixed timestamp for reproducible decks (null = now).</summary>
        public DateTimeOffset? Created { get; init; }

        /// <summary><c>mdd.app.version</c>; null = <see cref="AppVersionInfo.GetInstalledVersion"/>.</summary>
        public string? AppVersion { get; init; }
    }

    /// <summary>
    /// v2.1 walkthrough → PowerPoint planning (§5.2): a title slide, an optional intro slide, then one slide per
    /// step with the frame PNG (+ SVG blip), a callout at the spotlight (first sentence of the step notes, ≤ 140
    /// characters), an "n / N" badge and the full step notes as speaker notes. Pure: the host renders frames.
    /// </summary>
    public static class WalkthroughPptxPlanner
    {
        public const int MaxCalloutChars = 140;
        public const int MaxNotesChars = PptxDeckPlanner.MaxNotesLength;
        public const int MaxSourceInNotesChars = 20000;
        public const string MissingFrameText = "Step frame could not be rendered";

        public static PptxDeckContent Plan(WalkthroughDocument doc, string diagramSource, IReadOnlyList<WalkthroughPptxFrame> frames,
            WalkthroughPptxOptions options, out PptxDeckOptions deckOptions) =>
            Plan(doc, diagramSource, frames, options, out deckOptions, out _);

        /// <summary>As <see cref="Plan(WalkthroughDocument, string, IReadOnlyList{WalkthroughPptxFrame}, WalkthroughPptxOptions, out PptxDeckOptions)"/>, with warnings (missing frames, dropped SVGs).</summary>
        public static PptxDeckContent Plan(WalkthroughDocument doc, string diagramSource, IReadOnlyList<WalkthroughPptxFrame> frames,
            WalkthroughPptxOptions options, out PptxDeckOptions deckOptions, out IReadOnlyList<string> warnings)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            options ??= new WalkthroughPptxOptions(null, null);
            frames ??= Array.Empty<WalkthroughPptxFrame>();
            var warningList = new List<string>();
            var total = doc.Steps.Count;
            var byStep = new Dictionary<int, WalkthroughPptxFrame>();
            foreach (var frame in frames)
            {
                if (frame != null && !byStep.ContainsKey(frame.StepIndex)) byStep[frame.StepIndex] = frame;
            }

            var slides = new List<PptxSlideContent>();
            for (var i = 0; i < total; i++)
            {
                var step = doc.Steps[i];
                var number = i + 1;
                var title = string.IsNullOrWhiteSpace(step.Title) ? $"Step {number}" : step.Title.Trim();
                var notes = Truncate(step.Notes?.Trim() ?? string.Empty, MaxNotesChars);
                if (options.IncludeSourceInNotes && !string.IsNullOrWhiteSpace(diagramSource))
                {
                    var source = Truncate(diagramSource.Replace("\r\n", "\n").Trim('\n'), MaxSourceInNotesChars);
                    notes = notes.Length == 0 ? "Source\n" + source : notes + "\n\nSource\n" + source;
                }
                var firstSentence = FirstSentence(step.Notes, MaxCalloutChars);
                var alt = AltText(number, title, step);
                var badge = options.IncludeStepBadges ? $"{number} / {total}" : null;

                if (!byStep.TryGetValue(step.Index, out var frame) || frame.Png is not { Length: > 0 })
                {
                    warningList.Add($"Step {number}: the frame could not be rendered.");
                    slides.Add(new PptxSlideContent(title, null, 0, 0)
                    {
                        Notes = notes.Length == 0 ? null : notes,
                        AltText = alt,
                        FallbackText = MissingFrameText,
                        StepBadge = badge,
                        Subtitle = firstSentence.Length == 0 ? null : firstSentence
                    });
                    continue;
                }

                string? svg = null;
                if (options.EmbedSvg && !string.IsNullOrWhiteSpace(frame.Svg))
                {
                    if (PptxSvgBlip.IsSafe(frame.Svg, out var reason)) svg = frame.Svg;
                    else warningList.Add($"Step {number}: the SVG was not embedded ({reason}); the PNG is used.");
                }

                PptxCallout? callout = null;
                if (options.IncludeCallouts && firstSentence.Length > 0 && frame.Focus != null && frame.PixelWidth > 0 && frame.PixelHeight > 0)
                {
                    callout = ToCallout(frame.Focus, frame.PixelWidth, frame.PixelHeight, firstSentence);
                }

                slides.Add(new PptxSlideContent(title, frame.Png, frame.PixelWidth, frame.PixelHeight)
                {
                    Notes = notes.Length == 0 ? null : notes,
                    AltText = alt,
                    Svg = svg,
                    Callout = callout,
                    StepBadge = badge,
                    // the first sentence goes in the callout when there is one, else under the title
                    Subtitle = callout == null && firstSentence.Length > 0 ? firstSentence : null
                });
            }

            var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                [PptxCustomProperties.AppVersion] = options.AppVersion ?? AppVersionInfo.GetInstalledVersion(),
                [PptxCustomProperties.DiagramId] = WikiRoundTripHeader.ComputeDiagramId(diagramSource, options.DocumentRelativePath, doc.DiagramIndex + 1),
                [PptxCustomProperties.SourceSha256] = PublishContentHasher.Hash(diagramSource),
                [PptxCustomProperties.WalkthroughSteps] = total.ToString(CultureInfo.InvariantCulture)
            };
            if (!string.IsNullOrWhiteSpace(options.DocumentRelativePath))
                properties[PptxCustomProperties.SourceFile] = options.DocumentRelativePath.Replace('\\', '/');

            var intro = options.IncludeIntroSlide && !string.IsNullOrWhiteSpace(doc.IntroNotes) ? doc.IntroNotes!.Trim() : null;
            deckOptions = new PptxDeckOptions
            {
                IncludeTitleSlide = true,
                Created = options.Created,
                ThemeStyle = options.Theme,
                CustomProperties = properties,
                IntroTitle = intro == null ? null : PptxDeckBuilderService.DefaultIntroTitle,
                IntroNotes = intro == null ? null : Truncate(intro, MaxNotesChars)
            };

            warnings = warningList;
            var deckTitle = string.IsNullOrWhiteSpace(doc.Title) ? "Walkthrough" : doc.Title.Trim();
            var subtitle = options.Subtitle ?? $"Walkthrough · {total} {(total == 1 ? "step" : "steps")}";
            return new PptxDeckContent(deckTitle, slides) { Subtitle = subtitle, Author = options.Author };
        }

        /// <summary>The focus box as fractions of the frame (clamped to 0..1).</summary>
        public static PptxCallout ToCallout(PptxFocusBox focus, int pixelWidth, int pixelHeight, string text)
        {
            static double C(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : System.Math.Clamp(v, 0, 1);
            var x = C(focus.X / pixelWidth);
            var y = C(focus.Y / pixelHeight);
            var w = System.Math.Min(C(focus.Width / pixelWidth), 1 - x);
            var h = System.Math.Min(C(focus.Height / pixelHeight), 1 - y);
            return new PptxCallout(x, y, w, h, text);
        }

        /// <summary>The first sentence of <paramref name="notes"/> on one line, at most <paramref name="max"/> characters (ellipsis).</summary>
        public static string FirstSentence(string? notes, int max = MaxCalloutChars)
        {
            if (string.IsNullOrWhiteSpace(notes)) return string.Empty;
            var text = string.Join(" ", notes.Replace("\r", " ").Replace("\n", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
            var end = -1;
            for (var i = 0; i < text.Length; i++)
            {
                if ((text[i] == '.' || text[i] == '!' || text[i] == '?') && (i + 1 == text.Length || text[i + 1] == ' '))
                {
                    end = i + 1;
                    break;
                }
            }
            var sentence = end > 0 ? text.Substring(0, end) : text;
            return Truncate(sentence, max);
        }

        /// <summary>"Step n: title. Focus: A, B→C."</summary>
        public static string AltText(int number, string title, WalkthroughStep step)
        {
            var focus = step.Focus
                .Where(t => t.Kind != WalkthroughTargetKinds.All)
                .Select(t => t.Kind switch
                {
                    WalkthroughTargetKinds.Edge => $"{t.From}→{t.To}",
                    WalkthroughTargetKinds.Message => "message " + t.Occurrence.ToString(CultureInfo.InvariantCulture),
                    _ => t.Id
                })
                .ToList();
            var baseText = $"Step {number}: {title.TrimEnd('.')}.";
            return focus.Count == 0 ? baseText : baseText + " Focus: " + string.Join(", ", focus) + ".";
        }

        /// <summary><c>&lt;stem&gt;-walkthrough.pptx</c>, or <c>&lt;stem&gt;-d&lt;n&gt;-walkthrough.pptx</c> for the n-th (1-based) diagram after the first.</summary>
        public static string SuggestFileName(string documentPath, int diagramIndex)
        {
            var stem = Path.GetFileNameWithoutExtension(documentPath ?? string.Empty);
            var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToHashSet();
            var clean = new string(stem.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
            if (clean.Length == 0) clean = "diagram";
            return diagramIndex > 0
                ? $"{clean}-d{(diagramIndex + 1).ToString(CultureInfo.InvariantCulture)}-walkthrough.pptx"
                : clean + "-walkthrough.pptx";
        }

        private static string Truncate(string text, int max)
        {
            if (text.Length <= max) return text;
            var cut = text.Substring(0, System.Math.Max(0, max - 1));
            var space = cut.LastIndexOf(' ');
            if (space > max / 2) cut = cut.Substring(0, space);
            return cut.TrimEnd() + "…";
        }
    }
}
