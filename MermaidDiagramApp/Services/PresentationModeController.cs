using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Presentation Mode state (F5 / Shift+F5): the deck being shown, the current slide, and
    /// whether starting it entered Focus Mode (so stopping it leaves Focus Mode again). Pure; the
    /// window drives the page and reports slide changes through <see cref="OnStateMessage"/>.
    /// </summary>
    public sealed class PresentationModeController
    {
        private int? _lastStartLine;

        public bool IsActive { get; private set; }

        /// <summary>True when <see cref="Start"/> had to enter Focus Mode (it wasn't active already).</summary>
        public bool EnteredFocusMode { get; private set; }

        /// <summary>0-based current slide.</summary>
        public int Index { get; private set; }

        public int Total => Deck?.Slides.Count ?? 0;

        public SlideDeck? Deck { get; private set; }

        /// <summary>Start line (1-based) of the current slide as last reported by the page; null until reported.</summary>
        public int? LastStartLine => _lastStartLine;

        /// <summary>
        /// v2.0 fragments: 0-based walkthrough step of the current slide as last reported by the page;
        /// null when the slide has no steps (or nothing was reported).
        /// </summary>
        public int? FragmentStep { get; private set; }

        /// <summary>v2.0 fragments: number of walkthrough steps on the current slide; null when it has none.</summary>
        public int? FragmentStepTotal { get; private set; }

        /// <summary>Raised when the presentation starts, stops or changes slide.</summary>
        public event EventHandler? StateChanged;

        /// <summary>
        /// Starts presenting <paramref name="deck"/> at <paramref name="startIndex"/> (clamped). False
        /// (and nothing changes) for an empty deck.
        /// </summary>
        public bool Start(SlideDeck deck, int startIndex, bool focusModeAlreadyActive)
        {
            if (deck == null || deck.Slides.Count == 0) return false;

            Deck = deck;
            IsActive = true;
            EnteredFocusMode = !focusModeAlreadyActive;
            Index = Clamp(startIndex);
            _lastStartLine = null;
            FragmentStep = null;
            FragmentStepTotal = null;
            OnStateChanged();
            return true;
        }

        /// <summary>Moves by <paramref name="delta"/> slides (clamped); returns the new index.</summary>
        public int Step(int delta)
        {
            if (!IsActive) return Index;
            GoTo(Index + delta);
            return Index;
        }

        /// <summary>Goes to slide <paramref name="index"/> (clamped). True when the slide changed.</summary>
        public bool GoTo(int index)
        {
            if (!IsActive) return false;
            var target = Clamp(index);
            if (target == Index) return false;

            Index = target;
            _lastStartLine = null;
            FragmentStep = null;
            FragmentStepTotal = null;
            OnStateChanged();
            return true;
        }

        /// <summary>The page's <c>presentationState</c> message; ignored when not presenting.</summary>
        public void OnStateMessage(int index, int total, int startLine)
        {
            if (!IsActive) return;
            var target = Clamp(index);
            var changed = target != Index;
            Index = target;
            _lastStartLine = startLine > 0 ? startLine : null;
            FragmentStep = null;
            FragmentStepTotal = null;
            if (changed) OnStateChanged();
        }

        /// <summary>
        /// v2.0: a <c>presentationState</c> message that may carry the fragment fields <c>step</c>/<c>stepTotal</c>
        /// (sent only for slides with walkthrough steps). Invalid or absent fragment fields clear them.
        /// A step change alone raises <see cref="StateChanged"/>.
        /// </summary>
        public void OnStateMessage(int index, int total, int startLine, int? step, int? stepTotal)
        {
            if (!IsActive) return;
            var target = Clamp(index);
            var changed = target != Index;
            Index = target;
            _lastStartLine = startLine > 0 ? startLine : null;

            int? newStep = null;
            int? newTotal = null;
            if (step is int s && stepTotal is int t && t >= 1 && t <= WalkthroughDirectiveParser.MaxSteps && s >= 0 && s < t)
            {
                newStep = s;
                newTotal = t;
            }
            var stepChanged = newStep != FragmentStep || newTotal != FragmentStepTotal;
            FragmentStep = newStep;
            FragmentStepTotal = newTotal;
            if (changed || stepChanged) OnStateChanged();
        }

        /// <summary>
        /// Stops presenting. <c>ExitFocusMode</c> is true when starting entered Focus Mode;
        /// <c>JumpLine</c> is the current slide's start line for the editor. (false, null) when not presenting.
        /// </summary>
        public (bool ExitFocusMode, int? JumpLine) Stop()
        {
            if (!IsActive) return (false, null);

            int? jumpLine = _lastStartLine;
            if (jumpLine == null && Deck != null && Index >= 0 && Index < Deck.Slides.Count)
            {
                jumpLine = Deck.Slides[Index].StartLine;
            }
            var exitFocus = EnteredFocusMode;

            IsActive = false;
            EnteredFocusMode = false;
            Index = 0;
            Deck = null;
            _lastStartLine = null;
            FragmentStep = null;
            FragmentStepTotal = null;
            OnStateChanged();
            return (exitFocus, jumpLine);
        }

        /// <summary>
        /// The <c>window.enterPresentation(payload)</c> argument:
        /// <c>{slides:[{markdown,startLine,title}], startIndex, title, theme, baseFilePath, preset}</c>,
        /// serialised with the default System.Text.Json encoder so it can be spliced in as a JS literal.
        /// </summary>
        public static string BuildEnterPayloadJson(SlideDeck deck, int startIndex, string theme, string? baseFilePath, MermaidThemeConfig? preset)
        {
            if (deck == null) throw new ArgumentNullException(nameof(deck));

            var slides = deck.Slides.Select(s =>
            {
                var slide = new Dictionary<string, object?>
                {
                    ["markdown"] = s.Markdown,
                    ["startLine"] = s.StartLine,
                    ["title"] = s.Title
                };
                // v2.0 (C14): only when present, so decks without notes / steps serialise byte-identically
                if (!string.IsNullOrWhiteSpace(s.Notes)) slide["notes"] = s.Notes;
                var walkthroughs = BuildSlideWalkthroughs(s.Markdown);
                if (walkthroughs.Count > 0) slide["walkthroughs"] = walkthroughs;
                return slide;
            }).ToList();

            object? presetValue = null;
            if (preset != null)
            {
                using var document = JsonDocument.Parse(preset.ToJson());
                presetValue = document.RootElement.Clone();
            }

            var clamped = deck.Slides.Count == 0 ? 0 : System.Math.Clamp(startIndex, 0, deck.Slides.Count - 1);
            return JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["slides"] = slides,
                ["startIndex"] = clamped,
                ["title"] = deck.Title,
                ["theme"] = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light",
                ["baseFilePath"] = baseFilePath,
                ["preset"] = presetValue
            });
        }

        /// <summary>
        /// <c>[{diagramOrdinal, steps}]</c> for the slide's Mermaid fences that have <c>%% @step</c> lines
        /// (<c>diagramOrdinal</c> is 0-based within the slide); empty when none has steps.
        /// </summary>
        internal static List<Dictionary<string, object?>> BuildSlideWalkthroughs(string? markdown)
        {
            var result = new List<Dictionary<string, object?>>();
            if (string.IsNullOrEmpty(markdown) || markdown.IndexOf("@step", StringComparison.Ordinal) < 0) return result;

            var blocks = MarkdownFenceScanner.Scan(MarkdownFenceScanner.SplitLines(markdown)).Where(b => b.IsMermaid).ToList();
            for (var ordinal = 0; ordinal < blocks.Count; ordinal++)
            {
                var code = blocks[ordinal].Content;
                if (!WalkthroughDirectiveParser.HasSteps(code)) continue;
                var walkthrough = WalkthroughDirectiveParser.Parse(code, ordinal);
                if (walkthrough.Steps.Count == 0) continue;
                result.Add(new Dictionary<string, object?>
                {
                    ["diagramOrdinal"] = ordinal,
                    ["steps"] = WalkthroughController.StepsPayload(walkthrough.Steps, includeNotes: true)
                });
            }
            return result;
        }

        private int Clamp(int index) => Total == 0 ? 0 : System.Math.Clamp(index, 0, Total - 1);

        private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
