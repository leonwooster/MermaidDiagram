using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Smart Layout presets for flowcharts (spec §3.2.6): seven recipes of <c>layout</c>,
    /// <c>flowchart.nodeSpacing</c>, <c>flowchart.rankSpacing</c>, <c>flowchart.diagramPadding</c>,
    /// <c>flowchart.curve</c> and the header direction (all keys exist in the Mermaid 13 schema;
    /// C4/C22). A null preset value means "engine default": the key is removed when the preset is
    /// applied and must be absent for the preset to be detected. ELK Hierarchical writes only
    /// <c>layout: elk</c> + spacing + direction (never ELK-only keys) and is flagged
    /// <see cref="LayoutPreset.RequiresElk"/> because ELK isn't bundled (C4). Swimlane is a dagre
    /// recipe, not Mermaid's <c>swimlane</c> layout (C5). Every change is one <see cref="SourceEdit"/>.
    /// </summary>
    public static class MermaidLayoutPresetService
    {
        public const string NotFlowchartMessage = "Smart Layout presets support flowcharts in this version";
        public const string StaleDiagramMessage = MermaidCanvasEditService.StaleDiagramMessage;
        public const string UnknownPresetMessage = "Pick a layout preset";

        /// <summary>The page / menu id that means "Remove Layout Settings".</summary>
        public const string RemoveId = "remove";

        /// <summary>UI note for presets that need ELK (previewed with Mermaid's fallback engine).</summary>
        public const string ElkPreviewNote = "Previewed with the built-in layout (ELK isn't bundled)";

        /// <summary>Numbers match within this tolerance when detecting the active preset.</summary>
        public const double DetectTolerance = 0.5;

        private static readonly LayoutPreset[] Presets =
        {
            new("compact", "Compact", "Tight spacing for dense diagrams", null, "dagre", 24, 32, 8, "basis", false),
            new("balanced", "Balanced", "Comfortable default spacing", null, "dagre", 50, 50, 16, "basis", false),
            new("spacious", "Spacious", "Generous spacing for presentations", null, "dagre", 90, 110, 24, "basis", false),
            new("swimlane", "Swimlane", "Left to right with stepped edges; top-level subgraphs read as lanes", "LR", "dagre", 30, 80, 16, "step", false),
            new("elk-hierarchical", "ELK Hierarchical", "Layered top-down layout for renderers with ELK", "TB", "elk", 50, 60, 16, null, true),
            new("dagre-tb", "Dagre TB", "Plain dagre, top to bottom", "TB", "dagre", 50, 50, null, null, false),
            new("dagre-lr", "Dagre LR", "Plain dagre, left to right", "LR", "dagre", 50, 50, null, null, false)
        };

        /// <summary>The seven presets, in menu order.</summary>
        public static IReadOnlyList<LayoutPreset> GetPresets() => Array.AsReadOnly(Presets);

        /// <summary>The preset with id <paramref name="id"/> (case-insensitive, trimmed); null when unknown.</summary>
        public static LayoutPreset? Find(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            var key = id.Trim();
            return Presets.FirstOrDefault(p => string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The id of the preset whose managed keys and direction all match the diagram (numbers
        /// within <see cref="DetectTolerance"/>, <c>TD</c> = <c>TB</c>, a preset without direction
        /// matches any); null for custom settings, none, or a non-flowchart.
        /// </summary>
        public static string? DetectPreset(string? text, bool isMarkdown, int diagramIndex)
        {
            if (!TryPrepare(text, isMarkdown, diagramIndex, out var lines, out var block, out _)) return null;
            var settings = MermaidConfigBlockEditor.ReadSettings(lines, block);
            var direction = MermaidConfigBlockEditor.ReadDirection(lines[block.HeaderLine - 1]) ?? "TB";

            foreach (var preset in Presets)
            {
                if (!string.Equals(settings.Layout, preset.Layout, StringComparison.Ordinal)) continue;
                if (!Near(settings.NodeSpacing, preset.NodeSpacing) || !Near(settings.RankSpacing, preset.RankSpacing)) continue;
                if (!NearOrAbsent(settings, "diagramPadding", settings.DiagramPadding, preset.DiagramPadding)) continue;
                if (!string.Equals(settings.Curve, preset.Curve, StringComparison.Ordinal)) continue;
                if (preset.Direction != null && preset.Direction != direction) continue;
                return preset.Id;
            }
            return null;
        }

        private static bool Near(double? actual, double expected) => actual != null && System.Math.Abs(actual.Value - expected) <= DetectTolerance;

        private static bool NearOrAbsent(ManagedLayoutSettings settings, string key, double? actual, double? expected) =>
            expected == null ? !settings.Raw.ContainsKey(key) : Near(actual, expected.Value);

        /// <summary>
        /// Where the diagram's layout config lives: <c>FrontMatterConfig</c>, <c>FrontMatterNoConfig</c>,
        /// <c>InitDirective</c>, <c>None</c> or <c>Unsupported</c> with the reason (also for a missing diagram).
        /// </summary>
        public static LayoutConfigLocation FindConfig(string? text, bool isMarkdown, int diagramIndex)
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (diagramIndex < 0 || diagramIndex >= blocks.Count) return new LayoutConfigLocation(LayoutConfigKind.Unsupported, 0, 0, StaleDiagramMessage);
            return MermaidConfigBlockEditor.Locate(lines, blocks[diagramIndex]);
        }

        /// <summary>
        /// Applies preset <paramref name="presetId"/> (flowchart/graph only): writes its keys into front
        /// matter <c>config:</c> or an existing <c>%%{init}%%</c> (creating front matter when there is
        /// neither), removes the keys it leaves to the engine, and sets the header direction — one
        /// <see cref="SourceEdit"/>. Already applied → success without an edit.
        /// <paramref name="presetId"/> <see cref="RemoveId"/> is <see cref="RemoveLayoutSettings"/>.
        /// </summary>
        public static CanvasEditResult ApplyPreset(string? text, bool isMarkdown, int diagramIndex, string presetId)
        {
            if (string.Equals(presetId?.Trim(), RemoveId, StringComparison.OrdinalIgnoreCase)) return RemoveLayoutSettings(text, isMarkdown, diagramIndex);
            var preset = Find(presetId);
            if (preset == null) return CanvasEditResult.Fail(text, UnknownPresetMessage);
            if (!TryPrepare(text, isMarkdown, diagramIndex, out var lines, out var block, out var failure)) return failure!;

            var desired = new Dictionary<string, ManagedConfigValue?>(StringComparer.Ordinal)
            {
                [MermaidConfigBlockEditor.LayoutKey] = ManagedConfigValue.String(preset.Layout),
                ["nodeSpacing"] = ManagedConfigValue.Number(preset.NodeSpacing),
                ["rankSpacing"] = ManagedConfigValue.Number(preset.RankSpacing),
                ["diagramPadding"] = preset.DiagramPadding is double padding ? ManagedConfigValue.Number(padding) : null,
                ["curve"] = preset.Curve is string curve ? ManagedConfigValue.String(curve) : null
            };

            var plan = new SingleSourceEditPlan(lines);
            if (!MermaidConfigBlockEditor.TryPlanSettings(lines, block, desired, plan, out var warning, out var error)) return CanvasEditResult.Fail(text, error ?? "The layout config can't be changed safely.");
            MermaidConfigBlockEditor.TryPlanDirection(lines, block, preset.Direction, plan);

            return Finish(text, plan, $"Applied the {preset.DisplayName} layout", $"The {preset.DisplayName} layout is already applied", warning);
        }

        /// <summary>
        /// Removes only the managed keys (and a <c>flowchart:</c> / <c>config:</c> mapping, front matter or
        /// <c>%%{init}%%</c> they leave empty); the direction is unchanged. Nothing to remove → success without an edit.
        /// </summary>
        public static CanvasEditResult RemoveLayoutSettings(string? text, bool isMarkdown, int diagramIndex)
        {
            if (!TryPrepare(text, isMarkdown, diagramIndex, out var lines, out var block, out var failure)) return failure!;
            var desired = new Dictionary<string, ManagedConfigValue?>(StringComparer.Ordinal) { [MermaidConfigBlockEditor.LayoutKey] = null };
            foreach (var key in MermaidConfigBlockEditor.FlowchartKeys) desired[key] = null;

            var plan = new SingleSourceEditPlan(lines);
            if (!MermaidConfigBlockEditor.TryPlanSettings(lines, block, desired, plan, out var warning, out var error)) return CanvasEditResult.Fail(text, error ?? "The layout config can't be changed safely.");
            return Finish(text, plan, "Removed the layout settings", "There are no layout settings to remove", warning);
        }

        private static bool TryPrepare(string? text, bool isMarkdown, int diagramIndex, out string[] lines, out DiagramBlock block, out CanvasEditResult? failure)
        {
            lines = MarkdownFenceScanner.SplitLines(text);
            block = null!;
            failure = null;
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (diagramIndex < 0 || diagramIndex >= blocks.Count)
            {
                failure = CanvasEditResult.Fail(text, StaleDiagramMessage);
                return false;
            }
            block = blocks[diagramIndex];
            if (block.Type != "flowchart" || block.HeaderLine <= 0)
            {
                failure = CanvasEditResult.Fail(text, NotFlowchartMessage);
                return false;
            }
            return true;
        }

        private static CanvasEditResult Finish(string? text, SingleSourceEditPlan plan, string summary, string noChangeSummary, string? warning)
        {
            var source = text ?? string.Empty;
            var edit = plan.BuildEdit();
            var warnings = warning != null ? new[] { warning } : Array.Empty<string>();
            if (edit == null) return new CanvasEditResult(true, source, 0, noChangeSummary, null) { Warnings = warnings };
            if (!MermaidSourceEditService.TryApply(source, edit, out var updated)) return CanvasEditResult.Fail(source, StaleDiagramMessage);
            var fullSummary = warning != null ? summary + " (" + warning + ")" : summary;
            return new CanvasEditResult(true, updated, edit.StartLine, fullSummary, null) { Edit = edit, Warnings = warnings };
        }
    }
}
