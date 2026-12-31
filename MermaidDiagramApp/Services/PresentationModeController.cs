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
            if (changed) OnStateChanged();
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

            var slides = deck.Slides.Select(s => new Dictionary<string, object?>
            {
                ["markdown"] = s.Markdown,
                ["startLine"] = s.StartLine,
                ["title"] = s.Title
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

        private int Clamp(int index) => Total == 0 ? 0 : System.Math.Clamp(index, 0, Total - 1);

        private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
