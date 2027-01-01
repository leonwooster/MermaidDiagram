// MainWindow.CanvasHybrid.cs
// Partial class for MainWindow: the v2.0 Hybrid Visual Canvas (spec §6). The page (UnifiedRenderer.html)
// posts canvasRenameLabel (inline double-click / F2 edit), canvasAddConnectedNode, canvasMoveToSubgraph
// (drag onto a cluster or the context menu), canvasAddSubgraph, canvasSetEdgeStyle and the state-family
// canvasState* messages. Each one is read from the RAW JSON by HybridCanvasWebMessages (capped readers),
// checked against the active tab (IsCanvasMessageForActiveTab) and the co-edit read-only flag
// (CodeEditor.IsReadonly), recomputed against the CURRENT editor text by the pure services and applied as
// ONE undoable edit through ApplyCanvasEdit → TryApplySourceEdit. Every applied canvas / AI / import edit is
// recorded in a per-tab CanvasEditJournal (C12) so page Ctrl+Z / Ctrl+Y undo exactly that edit even after a
// tab switch (TextControlBox has one undo stack shared by all tabs). The render payload's canvasMap gains
// state-family entries and flowchart subgraphs/membership (makeUniq rule, FlowchartSubgraphIndex.Membership).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Hybrid canvas (v2.0)

        internal const string CanvasReadOnlyMessage = "This document is read-only while co-editing.";

        private readonly CanvasEditJournal _canvasJournal = ResolveAppService<CanvasEditJournal>() ?? new CanvasEditJournal();
        private bool _canvasJournalHooked;

        /// <summary>Selection the page restores after the next successful canvas edit (canvasEditResult.select).</summary>
        private Dictionary<string, object?>? _pendingCanvasSelect;

        /// <summary>The 9 v2.0 canvas messages (HandleWebMessage passes the raw JSON; the readers need nested objects).</summary>
        private void HandleHybridCanvasWebMessage(string type, string? json)
        {
            try
            {
                switch (type)
                {
                    case WebMessageTypes.CanvasRenameLabel: HandleCanvasRenameLabel(HybridCanvasWebMessages.ReadRenameLabel(json)); break;
                    case WebMessageTypes.CanvasAddConnectedNode: HandleCanvasAddConnectedNode(HybridCanvasWebMessages.ReadAddConnectedNode(json)); break;
                    case WebMessageTypes.CanvasMoveToSubgraph: HandleCanvasMoveToSubgraph(HybridCanvasWebMessages.ReadMoveToSubgraph(json)); break;
                    case WebMessageTypes.CanvasAddSubgraph: HandleCanvasAddSubgraph(HybridCanvasWebMessages.ReadAddSubgraph(json)); break;
                    case WebMessageTypes.CanvasSetEdgeStyle: HandleCanvasSetEdgeStyle(HybridCanvasWebMessages.ReadSetEdgeStyle(json)); break;
                    case WebMessageTypes.CanvasStateAdd: HandleCanvasStateAdd(HybridCanvasWebMessages.ReadStateAdd(json)); break;
                    case WebMessageTypes.CanvasStateConnect: HandleCanvasStateConnect(HybridCanvasWebMessages.ReadStateConnect(json)); break;
                    case WebMessageTypes.CanvasStateDelete: HandleCanvasStateDelete(HybridCanvasWebMessages.ReadStateDelete(json)); break;
                    case WebMessageTypes.CanvasStateDeleteTransition: HandleCanvasStateDeleteTransition(HybridCanvasWebMessages.ReadStateDeleteTransition(json)); break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Canvas edit '{type}' failed: {ex.Message}", ex);
                PostCanvasEditResult(false, "The change could not be applied.");
            }
        }

        /// <summary>
        /// Guard for every v2.0 canvas message: the docId is the active tab (IsCanvasMessageForActiveTab) and the
        /// editor is writable (a co-edit guest's document is read-only; the page is told why).
        /// </summary>
        private bool IsHybridCanvasMessageAllowed(HybridCanvasMessage? message)
        {
            if (message == null || !IsCanvasMessageForActiveTab(message.DocId)) return false;
            if (CodeEditor.IsReadonly)
            {
                PostCanvasEditResult(false, CanvasReadOnlyMessage);
                return false;
            }
            return true;
        }

        private string CurrentEditorText() => string.Join("\n", CodeEditor.Lines);

        private void HandleCanvasRenameLabel(CanvasRenameLabelMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            var target = msg!.Target;
            var result = msg.Family == "state"
                ? MermaidStateCanvasEditService.RenameLabel(CurrentEditorText(), msg.DiagramIndex, target, msg.Label, IsMarkdownContent(_currentContentType))
                : MermaidLabelEditService.RenameLabel(CurrentEditorText(), msg.DiagramIndex, target, msg.Label, IsMarkdownContent(_currentContentType));
            _pendingCanvasSelect = SelectFor(target);
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasAddConnectedNode(CanvasAddConnectedNodeMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            if (!MermaidCanvasEditService.TryParseShape(msg!.Shape, out var shape))
            {
                PostCanvasEditResult(false, "Unknown shape");
                return;
            }
            if (!MermaidCanvasEditService.TryParseEdgeStyle(msg.EdgeStyle, out var style)) style = CanvasEdgeStyle.Arrow;
            var result = MermaidSubgraphEditService.AddConnectedNode(CurrentEditorText(), msg.DiagramIndex, msg.FromId, msg.Label, shape, style,
                string.IsNullOrWhiteSpace(msg.EdgeLabel) ? null : msg.EdgeLabel, IsMarkdownContent(_currentContentType));
            if (result.Success && !string.IsNullOrEmpty(result.NodeId)) _pendingCanvasSelect = new() { ["kind"] = "node", ["id"] = result.NodeId };
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasMoveToSubgraph(CanvasMoveToSubgraphMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            var result = msg!.Family == "state"
                ? MermaidSubgraphEditService.MoveToComposite(CurrentEditorText(), msg.DiagramIndex, msg.NodeId, msg.SubgraphId, IsMarkdownContent(_currentContentType))
                : MermaidSubgraphEditService.MoveToSubgraph(CurrentEditorText(), msg.DiagramIndex, msg.NodeId, msg.SubgraphId, IsMarkdownContent(_currentContentType));
            _pendingCanvasSelect = new() { ["kind"] = msg.Family == "state" ? "state" : "node", ["id"] = msg.NodeId };
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasAddSubgraph(CanvasAddSubgraphMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            var result = MermaidSubgraphEditService.AddSubgraph(CurrentEditorText(), msg!.DiagramIndex, msg.Title, msg.NodeIds, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasSetEdgeStyle(CanvasSetEdgeStyleMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            if (!MermaidCanvasEditService.TryParseEdgeStyle(msg!.EdgeStyle, out var style))
            {
                PostCanvasEditResult(false, "Unknown edge style");
                return;
            }
            var result = MermaidSubgraphEditService.SetEdgeStyle(CurrentEditorText(), msg.DiagramIndex, msg.From, msg.To, msg.Occurrence, style, IsMarkdownContent(_currentContentType));
            _pendingCanvasSelect = new() { ["kind"] = "edge", ["from"] = msg.From, ["to"] = msg.To, ["occ"] = msg.Occurrence };
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasStateAdd(CanvasStateAddMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            var result = MermaidStateCanvasEditService.AddState(CurrentEditorText(), msg!.DiagramIndex, msg.Label, msg.ParentId, IsMarkdownContent(_currentContentType));
            if (result.Success && !string.IsNullOrEmpty(result.NodeId)) _pendingCanvasSelect = new() { ["kind"] = "state", ["id"] = result.NodeId };
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasStateConnect(CanvasStateConnectMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            var result = MermaidStateCanvasEditService.ConnectStates(CurrentEditorText(), msg!.DiagramIndex, msg.FromId, msg.ToId,
                string.IsNullOrWhiteSpace(msg.Label) ? null : msg.Label, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasStateDelete(CanvasStateDeleteMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            var result = MermaidStateCanvasEditService.DeleteState(CurrentEditorText(), msg!.DiagramIndex, msg.StateId, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        private void HandleCanvasStateDeleteTransition(CanvasStateDeleteTransitionMessage? msg)
        {
            if (!IsHybridCanvasMessageAllowed(msg)) return;
            var result = MermaidStateCanvasEditService.DeleteTransition(CurrentEditorText(), msg!.DiagramIndex, msg.From, msg.To, msg.Occurrence, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        /// <summary>The page selection to restore after a label edit: edges keep from/to/occ, the rest their id.</summary>
        private static Dictionary<string, object?>? SelectFor(CanvasLabelTarget target) => target.Kind switch
        {
            CanvasLabelTargetKind.Edge => new() { ["kind"] = "edge", ["from"] = target.From, ["to"] = target.To, ["occ"] = target.Occurrence },
            CanvasLabelTargetKind.Message => new() { ["kind"] = "message", ["index"] = target.Index },
            _ when !string.IsNullOrEmpty(target.Id) => new() { ["kind"] = target.Kind.ToString().ToLowerInvariant(), ["id"] = target.Id },
            _ => null
        };

        #region Journal (C12)

        private string? ActiveJournalTabId => _tabService.ActiveTab?.Id.ToString("N");

        private void EnsureCanvasJournalHooks()
        {
            if (_canvasJournalHooked) return;
            _canvasJournalHooked = true;
            _tabService.TabClosed += (_, e) =>
            {
                try
                {
                    if (e?.Tab != null) _canvasJournal.RemoveTab(e.Tab.Id.ToString("N"));
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"Canvas journal tab removal failed: {ex.Message}");
                }
            };
        }

        /// <summary>
        /// Records an applied edit for the active tab (contract for AI apply, import refresh and PlantUML re-import):
        /// call right after a successful <see cref="TryApplySourceEdit"/> with the editor lines captured before it.
        /// </summary>
        private void RecordSourceEditInJournal(SourceEdit edit, IReadOnlyList<string> linesBefore)
        {
            try
            {
                EnsureCanvasJournalHooks();
                var tabId = ActiveJournalTabId;
                if (tabId == null || edit == null || linesBefore == null) return;
                _canvasJournal.Record(tabId, edit, linesBefore);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Canvas journal record failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Page Ctrl+Z / Ctrl+Y: applies the active tab's journal entry through TryApplySourceEdit (one editor step).
        /// False when the journal has nothing for this tab or the text changed underneath (the journal is then
        /// cleared) — the caller falls back to the editor's own Undo/Redo.
        /// </summary>
        private bool TryCanvasJournalStep(bool undo)
        {
            try
            {
                var tabId = ActiveJournalTabId;
                if (tabId == null || CodeEditor.IsReadonly) return false;
                var lines = CodeEditor.Lines.ToList();
                SourceEdit? edit;
                var ok = undo ? _canvasJournal.TryUndo(tabId, lines, out edit) : _canvasJournal.TryRedo(tabId, lines, out edit);
                if (!ok || edit == null) return false;
                if (!TryApplySourceEdit(edit, out var error))
                {
                    _canvasJournal.Clear(tabId);
                    ShowToast(error ?? CanvasStaleEditMessage);
                    return true;
                }
                RevealSourceLine(System.Math.Max(1, edit.StartLine));
                ShowToast(undo ? "Canvas edit undone" : "Canvas edit redone");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Canvas journal step failed: {ex.Message}");
                return false;
            }
        }

        #endregion

        #region canvasMap extensions

        /// <summary>
        /// Appends the state-family entries (MermaidStateCanvasEditService.SerializeStateCanvasMap) and one flowchart
        /// entry per flowchart with subgraphs <c>{d, family:"flowchart", subgraphs:[{id,title,parent}], membership:{node: subgraph}}</c>
        /// to the v1.7 map. Returns the v1.7 map unchanged on any failure.
        /// </summary>
        private string MergeHybridCanvasMap(string extendedJson, string content, bool isMarkdown)
        {
            try
            {
                var merged = JsonNode.Parse(extendedJson) as JsonArray ?? new JsonArray();
                if (JsonNode.Parse(MermaidStateCanvasEditService.SerializeStateCanvasMap(content, isMarkdown)) is JsonArray states)
                {
                    foreach (var item in states.ToList())
                    {
                        states.Remove(item);
                        merged.Add(item);
                    }
                }

                var lines = MarkdownFenceScanner.SplitLines(content);
                foreach (var block in MermaidElementLocator.EnumerateBlocks(content, isMarkdown))
                {
                    var model = FlowchartStatementParser.Parse(lines, block);
                    if (model == null) continue;
                    var index = FlowchartSubgraphIndex.Build(model, lines);
                    var subgraphs = new JsonArray();
                    foreach (var span in index.Subgraphs)
                    {
                        subgraphs.Add(new JsonObject { ["id"] = span.Id, ["title"] = span.Title, ["parent"] = span.ParentId });
                    }
                    var membership = new JsonObject();
                    foreach (var pair in index.Membership.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        if (pair.Value != null) membership[pair.Key] = pair.Value;
                    }
                    merged.Add(new JsonObject
                    {
                        ["d"] = block.Index,
                        ["family"] = "flowchart",
                        ["subgraphs"] = subgraphs,
                        ["membership"] = membership
                    });
                }
                return merged.ToJsonString();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Hybrid canvas map not built: {ex.Message}");
                return extendedJson;
            }
        }

        #endregion

        #region Inspector: Move to subgraph (§6.8)

        /// <summary>Fills the Inspector's "Move to subgraph" flyout from the source (subgraphs + "Top level").</summary>
        private void InspectorMoveToSubgraphFlyout_Opening(object sender, object e)
        {
            try
            {
                InspectorMoveToSubgraphFlyout.Items.Clear();
                if (_inspectorLocation is not { } location) return;
                var text = CurrentEditorText();
                var lines = MarkdownFenceScanner.SplitLines(text);
                var blocks = MermaidElementLocator.EnumerateBlocks(text, IsMarkdownContent(_currentContentType));
                if (_inspectorDiagramIndex < 0 || _inspectorDiagramIndex >= blocks.Count) return;
                var model = FlowchartStatementParser.Parse(lines, blocks[_inspectorDiagramIndex]);
                if (model == null) return;
                var index = FlowchartSubgraphIndex.Build(model, lines);
                var current = index.SubgraphOf(location.Id);

                var top = new Microsoft.UI.Xaml.Controls.MenuFlyoutItem { Text = "Top level", Tag = string.Empty, IsEnabled = current != null };
                top.Click += InspectorMoveToSubgraphItem_Click;
                InspectorMoveToSubgraphFlyout.Items.Add(top);
                if (index.Subgraphs.Count > 0) InspectorMoveToSubgraphFlyout.Items.Add(new Microsoft.UI.Xaml.Controls.MenuFlyoutSeparator());
                foreach (var span in index.Subgraphs)
                {
                    var label = string.IsNullOrWhiteSpace(span.Title) || span.Title == span.Id ? span.Id : $"{span.Title} ({span.Id})";
                    var item = new Microsoft.UI.Xaml.Controls.MenuFlyoutItem
                    {
                        Text = new string(' ', System.Math.Max(0, span.Depth) * 2) + label,
                        Tag = span.Id,
                        IsEnabled = !string.Equals(current, span.Id, StringComparison.Ordinal)
                    };
                    item.Click += InspectorMoveToSubgraphItem_Click;
                    InspectorMoveToSubgraphFlyout.Items.Add(item);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Move-to-subgraph list not built: {ex.Message}");
            }
        }

        private void InspectorMoveToSubgraphItem_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (_inspectorLocation is not { } location) return;
            try
            {
                if (CodeEditor.IsReadonly)
                {
                    ShowInspectorError(CanvasReadOnlyMessage);
                    return;
                }
                var tag = (sender as Microsoft.UI.Xaml.FrameworkElement)?.Tag as string;
                var target = string.IsNullOrEmpty(tag) ? null : tag;
                var linesBefore = CodeEditor.Lines.ToList();
                var result = MermaidSubgraphEditService.MoveToSubgraph(CurrentEditorText(), _inspectorDiagramIndex, location.Id, target, IsMarkdownContent(_currentContentType));
                if (result.Success && result.Edit != null)
                {
                    if (!ApplyInspectorEdit(result.Edit)) return;
                    RecordSourceEditInJournal(result.Edit, linesBefore);
                    DiagramInspectorFlyout.Hide();
                    ShowToast(result.Summary);
                    return;
                }
                ApplyInspectorCanvasResult(result);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Inspector move failed: {ex.Message}", ex);
                ShowInspectorError("The change could not be applied.");
            }
        }

        #endregion

        #endregion
    }
}
