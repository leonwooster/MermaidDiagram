using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Walkthrough state (Alt+F5, spec §5.5), mirroring <see cref="PresentationModeController"/>: the
    /// walkthrough being shown, the current step, and whether starting it entered Focus Mode (so
    /// stopping it leaves Focus Mode again). Pure; the window drives the page and reports step changes
    /// through <see cref="OnStateMessage(int, int, int)"/>.
    /// </summary>
    public sealed class WalkthroughController
    {
        private int _lineOffset;

        public bool IsActive { get; private set; }

        /// <summary>True when <see cref="Start(WalkthroughDocument, int, bool)"/> had to enter Focus Mode.</summary>
        public bool EnteredFocusMode { get; private set; }

        /// <summary>0-based current step.</summary>
        public int Index { get; private set; }

        public int Total => Document?.Steps.Count ?? 0;

        public WalkthroughDocument? Document { get; private set; }

        /// <summary>Unresolved targets of the current step, as last reported by the page.</summary>
        public int Missing { get; private set; }

        /// <summary>Whether the speaker notes drawer is open (as last reported by the page or set by the host).</summary>
        public bool NotesVisible { get; set; }

        /// <summary>Raised when the walkthrough starts, stops or changes step.</summary>
        public event EventHandler? StateChanged;

        /// <summary>Starts <paramref name="document"/> at <paramref name="startIndex"/> (clamped). False (and nothing changes) without steps.</summary>
        public bool Start(WalkthroughDocument document, int startIndex, bool focusAlreadyActive) =>
            Start(document, startIndex, focusAlreadyActive, 1);

        /// <summary>
        /// As <see cref="Start(WalkthroughDocument, int, bool)"/>; <paramref name="diagramFirstLine"/> is the 1-based
        /// document line of the diagram source's first line, so <see cref="Stop"/> can report document lines.
        /// </summary>
        public bool Start(WalkthroughDocument document, int startIndex, bool focusAlreadyActive, int diagramFirstLine)
        {
            if (document == null || document.Steps.Count == 0) return false;

            Document = document;
            IsActive = true;
            EnteredFocusMode = !focusAlreadyActive;
            Index = Clamp(startIndex);
            Missing = 0;
            _lineOffset = System.Math.Max(1, diagramFirstLine) - 1;
            OnStateChanged();
            return true;
        }

        /// <summary>Moves by <paramref name="delta"/> steps (clamped); returns the new index.</summary>
        public int Step(int delta)
        {
            if (!IsActive) return Index;
            GoTo(Index + delta);
            return Index;
        }

        /// <summary>Goes to step <paramref name="index"/> (clamped). True when the step changed.</summary>
        public bool GoTo(int index)
        {
            if (!IsActive) return false;
            var target = Clamp(index);
            if (target == Index) return false;
            Index = target;
            Missing = 0;
            OnStateChanged();
            return true;
        }

        /// <summary>The page's <c>walkthroughState</c> message; ignored when not active.</summary>
        public void OnStateMessage(int index, int total, int missing)
        {
            if (!IsActive) return;
            var target = Clamp(index);
            var changed = target != Index;
            Index = target;
            Missing = System.Math.Max(0, missing);
            if (changed) OnStateChanged();
        }

        /// <summary>The typed <c>walkthroughState</c> message; an inactive state or another diagram is ignored.</summary>
        public void OnStateMessage(WalkthroughStateMessage? message)
        {
            if (message == null || !message.Active || Document == null || message.DiagramIndex != Document.DiagramIndex) return;
            OnStateMessage(message.Index, message.Total, message.Missing);
        }

        /// <summary>
        /// Stops. <c>ExitFocusMode</c> is true when starting entered Focus Mode; <c>JumpLine</c> is the document
        /// line of the current step's <c>%% @step</c> (null for generated steps). (false, null) when not active.
        /// </summary>
        public (bool ExitFocusMode, int? JumpLine) Stop()
        {
            if (!IsActive) return (false, null);

            int? jumpLine = null;
            if (Document != null && Index >= 0 && Index < Document.Steps.Count && Document.Steps[Index].SourceLine > 0)
            {
                jumpLine = Document.Steps[Index].SourceLine + _lineOffset;
            }
            var exitFocus = EnteredFocusMode;

            IsActive = false;
            EnteredFocusMode = false;
            Index = 0;
            Missing = 0;
            Document = null;
            _lineOffset = 0;
            OnStateChanged();
            return (exitFocus, jumpLine);
        }

        /// <summary>
        /// The <c>window.enterWalkthrough(payload)</c> argument:
        /// <c>{diagramIndex, source, theme, preset, title, introNotes, steps:[{title, notes, visible, focus, zoom}], startIndex, notesVisible}</c>,
        /// serialised with the default System.Text.Json encoder (so it can be spliced in as a JS literal),
        /// theme and preset exactly as <see cref="PresentationModeController.BuildEnterPayloadJson"/>.
        /// </summary>
        public static string BuildEnterPayloadJson(WalkthroughDocument doc, string diagramSource, string theme, MermaidThemeConfig? preset, bool notesVisible) =>
            BuildEnterPayloadJson(doc, diagramSource, theme, preset, notesVisible, 0);

        /// <summary>As the 5-argument overload, starting at <paramref name="startIndex"/> (clamped).</summary>
        public static string BuildEnterPayloadJson(WalkthroughDocument doc, string diagramSource, string theme, MermaidThemeConfig? preset, bool notesVisible, int startIndex)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            object? presetValue = null;
            if (preset != null)
            {
                using var document = JsonDocument.Parse(preset.ToJson());
                presetValue = document.RootElement.Clone();
            }

            var clamped = doc.Steps.Count == 0 ? 0 : System.Math.Clamp(startIndex, 0, doc.Steps.Count - 1);
            return JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["diagramIndex"] = doc.DiagramIndex,
                ["source"] = diagramSource ?? string.Empty,
                ["theme"] = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light",
                ["preset"] = presetValue,
                ["title"] = doc.Title,
                ["introNotes"] = doc.IntroNotes,
                ["steps"] = StepsPayload(doc.Steps, includeNotes: true),
                ["startIndex"] = clamped,
                ["notesVisible"] = notesVisible
            });
        }

        /// <summary><c>[{title, notes, visible:[target], focus:[target], zoom}]</c>; shared with the presentation and HTML payloads.</summary>
        internal static List<Dictionary<string, object?>> StepsPayload(IEnumerable<WalkthroughStep> steps, bool includeNotes)
        {
            return steps.Select(step =>
            {
                var item = new Dictionary<string, object?>
                {
                    ["title"] = step.Title,
                    ["notes"] = includeNotes ? step.Notes : null,
                    ["visible"] = step.Visible.Select(TargetPayload).ToList(),
                    ["focus"] = step.Focus.Select(TargetPayload).ToList(),
                    ["zoom"] = step.Zoom
                };
                return item;
            }).ToList();
        }

        /// <summary><c>{kind, id, occurrence}</c> plus <c>from</c>/<c>to</c> for edges.</summary>
        internal static Dictionary<string, object?> TargetPayload(WalkthroughTarget target)
        {
            var item = new Dictionary<string, object?>
            {
                ["kind"] = target.Kind,
                ["id"] = target.Id
            };
            if (target.Kind == WalkthroughTargetKinds.Edge)
            {
                item["from"] = target.From;
                item["to"] = target.To;
            }
            item["occurrence"] = target.Occurrence;
            return item;
        }

        private int Clamp(int index) => Total == 0 ? 0 : System.Math.Clamp(index, 0, Total - 1);

        private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
