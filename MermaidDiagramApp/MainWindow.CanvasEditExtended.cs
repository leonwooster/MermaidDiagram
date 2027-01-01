// MainWindow.CanvasEditExtended.cs
// Partial class for MainWindow: the v1.7 Canvas Edit tools for sequence, ER and class diagrams.
// Each canvasSeq* / canvasEr* / canvasClass* page message is read by its typed, capped reader
// (ExtendedCanvasWebMessages), checked against the active tab (IsCanvasMessageForActiveTab),
// recomputed against the CURRENT editor text by MermaidExtendedCanvasEditService and applied as ONE
// undoable selection replacement through the v1.6 ApplyCanvasEdit / TryApplySourceEdit path.
// Delete* edits append ". Press Ctrl+Z to undo." to the status (the service summaries don't carry it).

using System;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Canvas Edit (sequence / ER / class)

        private void HandleCanvasSeqAddParticipant(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadSeqAddParticipant(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.AddParticipant(text, msg.DiagramIndex, msg.Id, msg.Alias, msg.Kind, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasSeqAddMessage(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadSeqAddMessage(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.AddSequenceMessage(text, msg.DiagramIndex, msg.FromId, msg.ToId, msg.Arrow, msg.Label, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasSeqEditMessage(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadSeqEditMessage(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.EditSequenceMessageLabel(text, msg.DiagramIndex, msg.MessageIndex, msg.Label, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasSeqDeleteParticipant(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadSeqDeleteParticipant(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.DeleteParticipant(text, msg.DiagramIndex, msg.Id, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        private void HandleCanvasSeqDeleteMessage(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadSeqDeleteMessage(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.DeleteSequenceMessage(text, msg.DiagramIndex, msg.MessageIndex, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        private void HandleCanvasErAddEntity(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadErAddEntity(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.AddEntity(text, msg.DiagramIndex, msg.Name, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasErAddAttribute(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadErAddAttribute(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.AddEntityAttribute(text, msg.DiagramIndex, msg.Entity, msg.DataType, msg.Name, msg.KeyType, msg.Comment, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasErConnect(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadErConnect(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.ConnectEntities(text, msg.DiagramIndex, msg.Left, msg.Right, msg.LeftCardinality, msg.RightCardinality, msg.Identifying, msg.Label, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasErDeleteEntity(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadErDeleteEntity(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.DeleteEntity(text, msg.DiagramIndex, msg.Name, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        private void HandleCanvasErDeleteRelationship(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadErDeleteRelationship(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.DeleteErRelationship(text, msg.DiagramIndex, msg.Left, msg.Right, msg.Occurrence, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        private void HandleCanvasClassAdd(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadClassAdd(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.AddClass(text, msg.DiagramIndex, msg.Name, msg.Stereotype, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasClassAddMember(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadClassAddMember(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.AddClassMember(text, msg.DiagramIndex, msg.ClassName, msg.Visibility, msg.Signature, msg.IsMethod, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasClassConnect(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadClassConnect(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.ConnectClasses(text, msg.DiagramIndex, msg.FromClass, msg.ToClass, msg.Relation, msg.Label, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result);
        }

        private void HandleCanvasClassDelete(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadClassDelete(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.DeleteClass(text, msg.DiagramIndex, msg.Name, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        private void HandleCanvasClassDeleteRelationship(WebMessage message)
        {
            var msg = ExtendedCanvasWebMessages.ReadClassDeleteRelationship(message);
            var docId = msg?.DocId;
            if (msg == null || !IsCanvasMessageForActiveTab(docId)) return;
            var text = string.Join("\n", CodeEditor.Lines);
            var result = MermaidExtendedCanvasEditService.DeleteClassRelationship(text, msg.DiagramIndex, msg.FromClass, msg.ToClass, msg.Occurrence, IsMarkdownContent(_currentContentType));
            ApplyCanvasEdit(result, undoHint: true);
        }

        /// <summary>
        /// The render payload's canvasMap (sequence participants/messages, ER entities/relationships,
        /// class classes/relations per diagram); "[]" while Canvas Edit is off or on any failure.
        /// </summary>
        private string BuildCanvasMapJson(string content, bool isMarkdown)
        {
            if (!_isCanvasEditEnabled) return "[]";
            try
            {
                var extended = MermaidExtendedCanvasEditService.SerializeCanvasMap(content, isMarkdown);
                // v2.0 (§6.2/§6.6): state family entries + flowchart subgraphs/membership (MainWindow.CanvasHybrid.cs)
                return MergeHybridCanvasMap(extended, content, isMarkdown);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Canvas map not built: {ex.Message}");
                return "[]";
            }
        }

        /// <summary>The v1.7 fields of canvasPreferences (arrow, cardinalities, identifying, relation).</summary>
        private void HandleExtendedCanvasPreferences(WebMessage message)
        {
            var prefs = ExtendedCanvasWebMessages.ReadPreferences(message);
            if (prefs == null) return;
            if (prefs.SeqArrow != null) _canvasSettings.SaveSeqArrow(prefs.SeqArrow);
            if (prefs.ErLeft is { } left) _canvasSettings.SaveErLeft(left);
            if (prefs.ErRight is { } right) _canvasSettings.SaveErRight(right);
            if (prefs.ErIdentifying is { } identifying) _canvasSettings.SaveErIdentifying(identifying);
            if (prefs.ClassRelation is { } relation) _canvasSettings.SaveClassRelation(relation);
        }

        #endregion
    }
}
