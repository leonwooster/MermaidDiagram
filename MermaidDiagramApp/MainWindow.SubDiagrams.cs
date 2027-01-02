// MainWindow.SubDiagrams.cs
// Partial class for MainWindow containing the v1.8 sub-diagram drill-down. Nodes link to child
// diagrams with `click Id "child.mmd"`, `%% @link Id -> child.mmd "Title"` or the front matter
// `subdiagrams:` map (SubDiagramNavigationService). The render payload carries the drill map (badges
// in the page, no paths); a drill request (badge, double-click, Inspector "Drill In", a clicked
// Mermaid link to a diagram file) is re-derived from the current editor text, resolved inside the
// workspace (CrossFileLinkResolverService) and opens the child in a tab, which receives the parent's
// trail plus the new crumb (TabState.DrillTrail, in memory only). Back / Forward / Up / breadcrumb
// jumps (Alt+Left / Alt+Right / Alt+Up, View > Sub-Diagrams, the page's breadcrumb bar) move along the
// trail. Create & Link Sub-Diagram… writes a starter child file (never overwriting) and links the node
// as one undoable edit.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Sub-diagram drill-down

        private SubDiagramSettingsService? _subDiagramSettings;
        private bool _showDrillBadges = true;
        private bool _isDrilling;

        /// <summary>The node the Create &amp; Link dialog is open for.</summary>
        private (int DiagramIndex, string NodeId, string Label)? _createSubDiagramNode;
        private bool _isPopulatingCreateSubDiagram;
        private SubDiagramCreationPlan? _lastCreatePlan;

        private SubDiagramSettingsService SubDiagramSettings =>
            _subDiagramSettings ??= ResolveAppService<SubDiagramSettingsService>() ?? new SubDiagramSettingsService();

        /// <summary>The active tab's drill trail (TabState.DrillTrail), or null.</summary>
        private SubDiagramNavigationStack? _activeTrail => _tabService.ActiveTab?.DrillTrail;

        /// <summary>Called once from MainWindow_Loaded (before the WebView2 init): settings, drawer state, subscriptions.</summary>
        private void InitializeSubDiagramsAndStyle()
        {
            try
            {
                _showDrillBadges = SubDiagramSettings.LoadShowBadges();
                DrillBadgesMenuItem.IsChecked = _showDrillBadges;
                _tabService.ActiveTabChanged += V180Tab_ActiveTabChanged;
                InitializeToolDrawer();
                InitializeStyleInspector();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Sub-diagram / style initialisation failed: {ex.Message}", ex);
            }
        }

        private void V180Tab_ActiveTabChanged(object? sender, TabChangedEventArgs e)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed) return;
                PushDrillPageState();
                OnStyleDocumentChanged();
            });
        }

        /// <summary>
        /// Render payload "drillMap" (SubDiagramNavigationService.BuildDrillMapJson; "[]" on error). Also
        /// queues the trail / badge / layout pill state for the page, so it follows every render.
        /// </summary>
        private string BuildDrillMapJson(string content, bool isMarkdown)
        {
            var json = "[]";
            try
            {
                var path = string.IsNullOrEmpty(_currentFilePath) ? null : _currentFilePath;
                json = SubDiagramNavigation.BuildDrillMapJson(content, isMarkdown, path, _workspaceRoot);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Drill map not built: {ex.Message}");
            }

            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_isClosed) return;
                PushDrillPageState();
                PushLayoutPresetState();
            });
            return json;
        }

        /// <summary>
        /// false while presenting: the page hides the breadcrumb bar and drill badges. Outside a
        /// presentation, hidden badges (Drill.ShowBadges off) keep an active trail bar visible.
        /// </summary>
        private void SetDrillChromeVisible(bool visible)
        {
            CallPageFunction("setDrillBadgesVisible", V180Display.DrillBadgesPageArguments(_showDrillBadges, presenting: !visible));
            if (visible) PushDrillTrail();
        }

        private void PushDrillPageState()
        {
            CallPageFunction("setDrillBadgesVisible", V180Display.DrillBadgesPageArguments(_showDrillBadges, _presentation.IsActive));
            PushDrillTrail();
        }

        /// <summary>
        /// <c>window.setDrillTrail({active, canBack, canForward, canUp, current, items:[{title, depth}]})</c>
        /// for the active tab. Without a trail the root item is the active diagram's title (the page
        /// shows the collapsed root chip when the document has sub-diagram links).
        /// </summary>
        private void PushDrillTrail()
        {
            try
            {
                var trail = _activeTrail;
                var items = new List<Dictionary<string, object>>();
                if (trail != null && trail.Items.Count > 0)
                {
                    items.AddRange(trail.Items.Select(i => new Dictionary<string, object> { ["title"] = i.Title, ["depth"] = i.Depth }));
                }
                else if (_tabService.ActiveTab != null)
                {
                    var index = System.Math.Max(0, GetDiagramIndexAtCaret());
                    items.Add(new Dictionary<string, object>
                    {
                        ["title"] = SubDiagramNavigation.DeriveTitle(GetEditorText(), IsActiveDocumentMarkdown(), index, _tabService.ActiveTab.FilePath),
                        ["depth"] = 0
                    });
                }

                var state = new Dictionary<string, object>
                {
                    ["active"] = trail?.IsActive == true,
                    ["canBack"] = trail?.CanBack == true,
                    ["canForward"] = trail?.CanForward == true,
                    ["canUp"] = trail?.CanUp == true,
                    ["current"] = System.Math.Max(0, items.Count - 1),
                    ["items"] = items
                };
                CallPageFunction("setDrillTrail", JsonSerializer.Serialize(state));
                UpdateDrillMenuState();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Drill trail not pushed: {ex.Message}");
            }
        }

        private void UpdateDrillMenuState()
        {
            var trail = _activeTrail;
            DrillBackMenuItem.IsEnabled = trail?.CanBack == true;
            DrillForwardMenuItem.IsEnabled = trail?.CanForward == true;
            DrillUpMenuItem.IsEnabled = trail?.CanUp == true || trail == null || !trail.IsActive;
            CloseDrillTabsMenuItem.IsEnabled = _tabService.Tabs.Any(t => t.OpenedByDrill);
        }

        /// <summary>drillRequest {docId, diagramIndex, nodeId} from a badge click / Enter or a double-click on a linked node.</summary>
        private void HandleDrillRequest(WebMessage message)
        {
            var request = V180WebMessages.ReadDrillRequest(message);
            if (request == null) return;
            var docId = request.DocId;
            if (!IsV180MessageForActiveTab(docId))
            {
                CallPageFunction("cancelDrillTransition", null);
                return;
            }

            // The page only names "node X of diagram N": the target is re-derived from the editor text
            var text = GetEditorText();
            var isMarkdown = IsActiveDocumentMarkdown();
            var link = SubDiagramNavigation.ParseLinks(text, isMarkdown)
                .FirstOrDefault(l => l.DiagramIndex == request.DiagramIndex && string.Equals(l.NodeId, request.NodeId, StringComparison.Ordinal));
            if (link == null)
            {
                RefuseDrill("This node has no sub-diagram link. The source may have changed.");
                return;
            }

            var resolution = SubDiagramNavigation.Resolve(link, NullIfEmpty(_currentFilePath), _workspaceRoot);
            if (resolution.State != SubDiagramLinkState.Ok || string.IsNullOrEmpty(resolution.FullPath))
            {
                RefuseDrill(DescribeUnresolvedLink(resolution));
                return;
            }

            _logger.LogInformation($"Drill request: node '{LogSanitizer.Sanitize(request.NodeId, 80)}' in diagram {request.DiagramIndex}");
            _ = DrillIntoAsync(resolution.FullPath, resolution.TargetDiagramIndex, link.Title, link.NodeId, link.DiagramIndex, pageAnimated: true);
        }

        /// <summary>drillNavigate {docId, action: back|forward|up|jump, index?} from the page's breadcrumb bar.</summary>
        private void HandleDrillNavigate(WebMessage message)
        {
            var navigate = V180WebMessages.ReadDrillNavigate(message);
            if (navigate == null || !IsV180MessageForActiveTab(navigate.DocId)) return;
            _ = DrillNavigateAsync(navigate.Action, navigate.Index);
        }

        /// <summary>createSubDiagramRequest {docId, diagramIndex, nodeId} from the canvas bar's Sub-diagram tool.</summary>
        private void HandleCreateSubDiagramRequest(WebMessage message)
        {
            var request = V180WebMessages.ReadCreateSubDiagramRequest(message);
            if (request == null || !IsV180MessageForActiveTab(request.DocId)) return;
            _ = ShowCreateSubDiagramDialogAsync(request.DiagramIndex, request.NodeId);
        }

        /// <summary>
        /// Opens the child diagram <paramref name="fullPath"/> (already resolved inside the workspace) in a
        /// tab and hands it the active tab's trail plus the new crumb. Same diagram, depth limit and a
        /// failed open are refused with a toast (and the page's zoom transition is cancelled).
        /// </summary>
        private async Task DrillIntoAsync(string fullPath, int? targetDiagramIndex, string? title, string? sourceNodeId, int sourceDiagramIndex, bool pageAnimated = false)
        {
            if (_presentation.IsActive || _walkthrough.IsActive || _isClosed || _isDrilling) return;
            var parentTab = _tabService.ActiveTab;
            if (parentTab == null || string.IsNullOrEmpty(fullPath)) return;

            _isDrilling = true;
            try
            {
                var comparison = SubDiagramNavigation.PathComparison;
                var diagramIndex = System.Math.Max(0, targetDiagramIndex ?? 0);

                // The parent's trail, or a new one rooted at the active diagram
                var trail = parentTab.DrillTrail;
                if (trail == null || trail.Current == null
                    || !string.Equals(NormalizePathOrSelf(trail.Current.FilePath), NormalizePathOrSelf(parentTab.FilePath), comparison))
                {
                    trail = new SubDiagramNavigationStack(comparison);
                    var rootTitle = SubDiagramNavigation.DeriveTitle(GetEditorText(), IsActiveDocumentMarkdown(), sourceDiagramIndex, parentTab.FilePath);
                    trail.Reset(new BreadcrumbItem(rootTitle, parentTab.FilePath, null, sourceDiagramIndex, 0));
                    parentTab.DrillTrail = trail;
                }

                // Check the outcome on a copy before opening anything
                var provisionalTitle = CleanCrumbTitle(title) ?? Path.GetFileNameWithoutExtension(fullPath);
                var probe = trail.CloneForChild();
                var outcome = probe.Push(new BreadcrumbItem(provisionalTitle, fullPath, sourceNodeId, diagramIndex, probe.Items.Count));
                if (outcome == DrillPushOutcome.SameDiagram)
                {
                    RefuseDrill("That link points to this diagram.");
                    return;
                }
                if (outcome == DrillPushOutcome.DepthLimitReached)
                {
                    RefuseDrill($"Sub-diagrams nest up to {SubDiagramNavigationService.MaxDepth} levels.");
                    return;
                }

                if (!pageAnimated) CallPageFunction("playDrillTransition", "\"in\"");
                var existed = _tabService.FindTabByFilePath(fullPath) != null;
                await OpenWorkspaceFileAsync(fullPath, lineNumber: null);

                var childTab = _tabService.ActiveTab;
                if (childTab == null || !string.Equals(NormalizePathOrSelf(childTab.FilePath), NormalizePathOrSelf(fullPath), comparison))
                {
                    CallPageFunction("cancelDrillTransition", null);
                    return;
                }
                if (!existed) childTab.OpenedByDrill = true;

                // Final crumb title: the link's title, else the child's own title
                var finalTitle = CleanCrumbTitle(title)
                    ?? SubDiagramNavigation.DeriveTitle(GetEditorText(), IsActiveDocumentMarkdown(), diagramIndex, childTab.FilePath);
                var childTrail = trail.CloneForChild();
                childTrail.Push(new BreadcrumbItem(finalTitle, childTab.FilePath, sourceNodeId, diagramIndex, childTrail.Items.Count));
                childTab.DrillTrail = childTrail;

                if (outcome == DrillPushOutcome.JumpedBackToAncestor) ShowToast("Already in the trail: jumped back to " + finalTitle);
                RevealDiagramBlock(diagramIndex);
                PushDrillTrail();
                _logger.LogInformation($"Drilled into a sub-diagram (depth {childTrail.Items.Count - 1})");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Drill-down failed: {ex.Message}", ex);
                RefuseDrill("The sub-diagram could not be opened.");
            }
            finally
            {
                _isDrilling = false;
            }
        }

        /// <summary>
        /// Back / Forward / Up / breadcrumb jump on the active tab's trail: the new current crumb's file
        /// is opened (or activated) and receives the updated trail. Up without a trail follows the
        /// child's <c>%% @parent</c> pointer.
        /// </summary>
        private async Task DrillNavigateAsync(DrillAction action, int? index = null)
        {
            if (_presentation.IsActive || _walkthrough.IsActive || _isClosed || _isDrilling) return;
            var activeTab = _tabService.ActiveTab;
            if (activeTab == null) return;

            var trail = activeTab.DrillTrail;
            if (trail == null || !trail.IsActive && action == DrillAction.Up)
            {
                if (action == DrillAction.Up) await DrillUpToParentPointerAsync();
                return;
            }

            var next = trail.CloneForChild();
            var moved = action switch
            {
                DrillAction.Back => next.Back(),
                DrillAction.Forward => next.Forward(),
                DrillAction.Up => next.Up(),
                DrillAction.JumpTo => index.HasValue && next.PopTo(index.Value),
                _ => false
            };
            if (!moved || next.Current == null) return;

            var target = next.Current;
            _isDrilling = true;
            try
            {
                CallPageFunction("playDrillTransition", next.Items.Count < trail.Items.Count ? "\"out\"" : "\"in\"");
                var comparison = SubDiagramNavigation.PathComparison;
                if (!string.Equals(NormalizePathOrSelf(target.FilePath), NormalizePathOrSelf(activeTab.FilePath), comparison))
                {
                    if (string.IsNullOrEmpty(target.FilePath) || !File.Exists(target.FilePath))
                    {
                        RefuseDrill("Not found: " + target.Title);
                        return;
                    }
                    var existed = _tabService.FindTabByFilePath(target.FilePath) != null;
                    await OpenWorkspaceFileAsync(target.FilePath, lineNumber: null);
                    var opened = _tabService.ActiveTab;
                    if (opened == null || !string.Equals(NormalizePathOrSelf(opened.FilePath), NormalizePathOrSelf(target.FilePath), comparison))
                    {
                        CallPageFunction("cancelDrillTransition", null);
                        return;
                    }
                    if (!existed) opened.OpenedByDrill = true;
                    opened.DrillTrail = next;
                }
                else
                {
                    activeTab.DrillTrail = next;
                }

                RevealDiagramBlock(target.DiagramIndex);
                PushDrillTrail();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Drill navigation failed: {ex.Message}", ex);
                RefuseDrill("The diagram could not be opened.");
            }
            finally
            {
                _isDrilling = false;
            }
        }

        /// <summary>Alt+Up in a child opened outside a trail: opens the <c>%% @parent</c> target.</summary>
        private async Task DrillUpToParentPointerAsync()
        {
            var pointer = SubDiagramNavigationService.ParseParentPointer(GetEditorText(), IsActiveDocumentMarkdown());
            if (pointer == null)
            {
                ShowToast("This diagram has no parent in the trail");
                return;
            }

            var resolution = SubDiagramNavigation.Resolve(pointer, NullIfEmpty(_currentFilePath), _workspaceRoot);
            if (resolution.State != SubDiagramLinkState.Ok || string.IsNullOrEmpty(resolution.FullPath))
            {
                ShowToast(DescribeUnresolvedLink(resolution));
                return;
            }

            CallPageFunction("playDrillTransition", "\"out\"");
            await OpenWorkspaceFileAsync(resolution.FullPath, lineNumber: null);
            RevealDiagramBlock(resolution.TargetDiagramIndex ?? 0);
            PushDrillTrail();
        }

        /// <summary>Moves the editor to diagram <paramref name="diagramIndex"/> of a Markdown document (no-op for the first diagram).</summary>
        private void RevealDiagramBlock(int diagramIndex)
        {
            if (diagramIndex <= 0) return;
            try
            {
                var blocks = MermaidElementLocator.EnumerateBlocks(GetEditorText(), IsActiveDocumentMarkdown());
                if (diagramIndex < blocks.Count)
                {
                    RevealSourceLine(System.Math.Max(1, blocks[diagramIndex].FenceLine > 0 ? blocks[diagramIndex].FenceLine : blocks[diagramIndex].ContentStartLine));
                }
                else
                {
                    ShowToast($"Not found: diagram {diagramIndex + 1}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diagram reveal failed: {ex.Message}");
            }
        }

        private void RefuseDrill(string message)
        {
            CallPageFunction("cancelDrillTransition", null);
            ShowToast(message);
        }

        private static string DescribeUnresolvedLink(SubDiagramResolution resolution) => resolution.State switch
        {
            SubDiagramLinkState.Broken => "Not found: " + (resolution.Reason ?? "the sub-diagram doesn't exist"),
            SubDiagramLinkState.NotADiagram => resolution.Reason ?? "The link doesn't point to a diagram",
            _ => "Blocked: " + (resolution.Reason ?? "this link can't be opened")
        };

        private static string? CleanCrumbTitle(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var single = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return single.Length > SubDiagramNavigationService.MaxTitleLength ? single.Substring(0, SubDiagramNavigationService.MaxTitleLength) : single;
        }

        private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

        private static string NormalizePathOrSelf(string? path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception)
            {
                return path;
            }
        }

        private void DrillBackMenuItem_Click(object sender, RoutedEventArgs e) => _ = DrillNavigateAsync(DrillAction.Back);

        private void DrillForwardMenuItem_Click(object sender, RoutedEventArgs e) => _ = DrillNavigateAsync(DrillAction.Forward);

        private void DrillUpMenuItem_Click(object sender, RoutedEventArgs e) => _ = DrillNavigateAsync(DrillAction.Up);

        /// <summary>View > Sub-Diagrams > Show Sub-Diagram Badges (Drill.ShowBadges).</summary>
        private void DrillBadgesMenuItem_Click(object sender, RoutedEventArgs e)
        {
            SetShowDrillBadges(DrillBadgesMenuItem.IsChecked);
        }

        /// <summary>drillBadgesVisibility {visible} from the drill bar's ⋯ menu ("Hide badges" / "Show badges").</summary>
        private void HandleDrillBadgesVisibility(WebMessage message)
        {
            if (V180WebMessages.ReadDrillBadgesVisibility(message) is not bool visible) return;
            DrillBadgesMenuItem.IsChecked = visible;
            SetShowDrillBadges(visible);
        }

        /// <summary>Saves Drill.ShowBadges and re-applies it to the page (hiding badges keeps the trail bar).</summary>
        private void SetShowDrillBadges(bool visible)
        {
            _showDrillBadges = visible;
            SubDiagramSettings.SaveShowBadges(_showDrillBadges);
            CallPageFunction("setDrillBadgesVisible", V180Display.DrillBadgesPageArguments(_showDrillBadges, _presentation.IsActive));
        }

        /// <summary>Closes the clean tabs a drill opened; dirty ones stay open and are named in a toast.</summary>
        private async void CloseDrillTabsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SyncEditorToActiveTab();
                var drillTabs = _tabService.Tabs.Where(t => t.OpenedByDrill).ToList();
                if (drillTabs.Count == 0)
                {
                    ShowToast("No tabs were opened by drill-down");
                    return;
                }

                var clean = drillTabs.Where(t => !t.IsDirty).Select(t => t.Id).ToList();
                var dirty = drillTabs.Where(t => t.IsDirty).Select(t => t.FileName).ToList();
                var closed = clean.Count > 0 ? await CloseTabsAsync(clean) : 0;
                var note = $"Closed {closed} sub-diagram tab{(closed == 1 ? string.Empty : "s")}";
                if (dirty.Count > 0) note += ". Kept (unsaved): " + string.Join(", ", dirty.Take(5)) + (dirty.Count > 5 ? "…" : string.Empty);
                ShowToast(note);
                UpdateDrillMenuState();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Closing sub-diagram tabs failed: {ex.Message}", ex);
            }
        }

        /// <summary>Tools > Create &amp; Link Sub-Diagram…: the Inspector's element, the styled node, or the node on the caret line.</summary>
        private void CreateLinkSubDiagramMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var node = FindNodeForCreateLink();
            if (node == null)
            {
                ShowToast("Put the caret on a flowchart or class diagram node (or click one in the preview) first");
                return;
            }
            _ = ShowCreateSubDiagramDialogAsync(node.Value.DiagramIndex, node.Value.NodeId);
        }

        private (int DiagramIndex, string NodeId)? FindNodeForCreateLink()
        {
            try
            {
                var text = GetEditorText();
                var isMarkdown = IsActiveDocumentMarkdown();
                var caretLine = GetCaretLine();
                var onCaret = MermaidElementLocator.EnumerateElements(text, isMarkdown)
                    .FirstOrDefault(el => el.Line == caretLine && el.Kind is "node" or "class");
                if (onCaret != null) return (onCaret.DiagramIndex, onCaret.Id);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Node at caret not found: {ex.Message}");
            }

            if (GetSelectedStyleNode() is { } styled) return styled;
            if (_inspectorLocation is { } location && location.Kind is "node" or "class") return (_inspectorDiagramIndex, location.Id);
            return null;
        }

        private void InspectorDrillIn_Click(object sender, RoutedEventArgs e)
        {
            DiagramInspectorFlyout.Hide();
            if (_inspectorLocation is not { } location) return;

            var link = FindSubDiagramLink(_inspectorDiagramIndex, location.Id);
            if (link == null)
            {
                ShowToast("This node has no sub-diagram link");
                return;
            }
            var resolution = SubDiagramNavigation.Resolve(link, NullIfEmpty(_currentFilePath), _workspaceRoot);
            if (resolution.State != SubDiagramLinkState.Ok || string.IsNullOrEmpty(resolution.FullPath))
            {
                ShowToast(DescribeUnresolvedLink(resolution));
                return;
            }
            _ = DrillIntoAsync(resolution.FullPath, resolution.TargetDiagramIndex, link.Title, link.NodeId, link.DiagramIndex);
        }

        private void InspectorCreateLink_Click(object sender, RoutedEventArgs e)
        {
            DiagramInspectorFlyout.Hide();
            if (_inspectorLocation is not { } location) return;
            var diagramIndex = _inspectorDiagramIndex;
            var nodeId = location.Id;
            // After the flyout has closed
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = ShowCreateSubDiagramDialogAsync(diagramIndex, nodeId));
        }

        /// <summary>The sub-diagram link of (<paramref name="diagramIndex"/>, <paramref name="nodeId"/>) in the current editor text.</summary>
        private SubDiagramLink? FindSubDiagramLink(int diagramIndex, string nodeId)
        {
            try
            {
                return SubDiagramNavigation.ParseLinks(GetEditorText(), IsActiveDocumentMarkdown())
                    .FirstOrDefault(l => l.DiagramIndex == diagramIndex && string.Equals(l.NodeId, nodeId, StringComparison.Ordinal));
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Sub-diagram links not parsed: {ex.Message}");
                return null;
            }
        }

        /// <summary>True when the node has a link that resolves to a diagram (Inspector "Drill In" visibility).</summary>
        private bool HasResolvableSubDiagramLink(int diagramIndex, string nodeId)
        {
            var link = FindSubDiagramLink(diagramIndex, nodeId);
            if (link == null) return false;
            try
            {
                return SubDiagramNavigation.Resolve(link, NullIfEmpty(_currentFilePath), _workspaceRoot).State == SubDiagramLinkState.Ok;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Sub-diagram link not resolved: {ex.Message}");
                return false;
            }
        }

        #endregion

        #region Create & Link Sub-Diagram

        /// <summary>
        /// Opens CreateSubDiagramDialog for one node. The primary button creates the child file
        /// (never overwriting) and links the node as one undoable edit; the dialog stays open on errors.
        /// </summary>
        private async Task ShowCreateSubDiagramDialogAsync(int diagramIndex, string nodeId)
        {
            if (_presentation.IsActive || _walkthrough.IsActive || _isClosed || IsContentDialogOpen()) return;
            try
            {
                var text = GetEditorText();
                var isMarkdown = IsActiveDocumentMarkdown();
                var element = MermaidElementLocator.EnumerateElements(text, isMarkdown)
                    .FirstOrDefault(el => el.DiagramIndex == diagramIndex && string.Equals(el.Id, nodeId, StringComparison.Ordinal));
                var label = element?.Label;
                if (string.IsNullOrWhiteSpace(label)) label = nodeId;
                _createSubDiagramNode = (diagramIndex, nodeId, label);

                _isPopulatingCreateSubDiagram = true;
                try
                {
                    CreateSubDiagramNodeText.Text = string.Equals(label, nodeId, StringComparison.Ordinal) ? nodeId : $"{nodeId} — {label}";
                    CreateSubDiagramTitleBox.Text = label;
                    CreateSubDiagramFileNameBox.Text = SubDiagramNavigationService.Slugify(label) + ".mmd";
                    CreateSubDiagramFolderBox.Text = string.Empty;
                    var stem = string.IsNullOrEmpty(_currentFilePath) ? null : Path.GetFileNameWithoutExtension(_currentFilePath);
                    CreateSubDiagramStemFolderItem.Content = string.IsNullOrEmpty(stem) ? "In a subfolder named after this file" : $"In a {stem}/ subfolder";
                    SelectComboByTag(CreateSubDiagramFolderCombo, SubDiagramSettings.LoadDefaultFolderMode().ToString());
                    SelectComboByTag(CreateSubDiagramTemplateCombo, SubDiagramSettings.LoadDefaultTemplate().ToString());
                    CreateSubDiagramOpenCheckBox.IsChecked = SubDiagramSettings.LoadOpenAfterCreate();
                }
                finally
                {
                    _isPopulatingCreateSubDiagram = false;
                }
                UpdateCreateSubDiagramPreview();

                var result = await PrepareDialog(CreateSubDiagramDialog).ShowAsync();
                var created = _lastCreatePlan;
                _lastCreatePlan = null;
                if (result != ContentDialogResult.Primary || created?.ChildFullPath == null) return;

                if (CreateSubDiagramOpenCheckBox.IsChecked == true)
                {
                    var title = CleanCrumbTitle(CreateSubDiagramTitleBox.Text) ?? label;
                    await DrillIntoAsync(created.ChildFullPath, 0, title, nodeId, diagramIndex);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Create & Link dialog failed: {ex.Message}", ex);
            }
            finally
            {
                _createSubDiagramNode = null;
            }
        }

        private void CreateSubDiagramField_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingCreateSubDiagram) return;
            UpdateCreateSubDiagramPreview();
        }

        private void CreateSubDiagramOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingCreateSubDiagram) return;
            UpdateCreateSubDiagramPreview();
        }

        /// <summary>Plans with the current field values (never touching the disk) and shows the path, the click line and errors.</summary>
        private void UpdateCreateSubDiagramPreview()
        {
            try
            {
                var custom = GetCreateFolderMode() == SubDiagramFolderMode.Custom;
                CreateSubDiagramFolderBox.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;

                var plan = PlanCreateSubDiagram();
                if (plan == null) return;
                if (!plan.Success)
                {
                    ShowCreateSubDiagramError(plan.Error ?? "The sub-diagram can't be created.");
                    CreateSubDiagramPathPreviewText.Text = string.Empty;
                    CreateSubDiagramReplaceInfoBar.IsOpen = false;
                    CreateSubDiagramDialog.IsPrimaryButtonEnabled = false;
                    return;
                }

                CreateSubDiagramErrorText.Visibility = Visibility.Collapsed;
                CreateSubDiagramPathPreviewText.Text = DescribeChildPath(plan.ChildFullPath) + "\n" + (plan.ClickLine ?? string.Empty);
                CreateSubDiagramReplaceInfoBar.IsOpen = plan.ReplacesExistingLink;
                CreateSubDiagramDialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Create & Link preview failed: {ex.Message}");
            }
        }

        private SubDiagramCreationPlan? PlanCreateSubDiagram()
        {
            if (_createSubDiagramNode is not { } node) return null;
            var parentPath = _tabService.ActiveTab?.FilePath;
            var text = GetEditorText();
            var isMarkdown = IsActiveDocumentMarkdown();
            var request = new SubDiagramCreateRequest(
                text, isMarkdown, string.IsNullOrEmpty(parentPath) ? null : parentPath, _workspaceRoot,
                node.DiagramIndex, node.NodeId,
                CreateSubDiagramTitleBox.Text?.Trim() ?? node.Label,
                string.IsNullOrWhiteSpace(CreateSubDiagramFileNameBox.Text) ? null : CreateSubDiagramFileNameBox.Text.Trim(),
                GetCreateFolderMode(),
                string.IsNullOrWhiteSpace(CreateSubDiagramFolderBox.Text) ? null : CreateSubDiagramFolderBox.Text.Trim(),
                GetCreateTemplate(),
                SubDiagramNavigation.DeriveTitle(text, isMarkdown, node.DiagramIndex, parentPath));
            return SubDiagramNavigation.PlanCreateAndLink(request, File.Exists);
        }

        /// <summary>
        /// Primary "Create &amp; Link": re-plans against the current text, checks the parent edit still
        /// matches, then writes the new child file (never overwriting) and applies the link as
        /// one undo step. All synchronous on the UI thread, so the text can't change in between.
        /// </summary>
        private void CreateSubDiagramDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            _lastCreatePlan = null;
            try
            {
                var plan = PlanCreateSubDiagram();
                if (plan == null || !plan.Success || plan.ChildFullPath == null || plan.ChildContent == null || plan.ParentEdit == null)
                {
                    ShowCreateSubDiagramError(plan?.Error ?? "The sub-diagram can't be created.");
                    args.Cancel = true;
                    return;
                }

                // The link edit must still apply before anything touches the disk
                if (!MermaidSourceEditService.MatchesExpected(CodeEditor.Lines.ToList(), plan.ParentEdit))
                {
                    ShowCreateSubDiagramError("The diagram changed. Try again.");
                    args.Cancel = true;
                    return;
                }

                var directory = Path.GetDirectoryName(plan.ChildFullPath);
                if (string.IsNullOrEmpty(directory) || !IsInsideCreateRoot(directory))
                {
                    ShowCreateSubDiagramError("The folder must be inside the workspace.");
                    args.Cancel = true;
                    return;
                }

                Directory.CreateDirectory(directory);
                using (var stream = new FileStream(plan.ChildFullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                {
                    writer.Write(plan.ChildContent);
                }

                var relative = DescribeChildPath(plan.ChildFullPath);
                if (!TryApplySourceEdit(plan.ParentEdit, out var error))
                {
                    ShowCreateSubDiagramError($"Created {relative}, but the link couldn't be added: {error ?? "the diagram changed"}.");
                    args.Cancel = true;
                    return;
                }

                SubDiagramSettings.SaveDefaultFolderMode(GetCreateFolderMode());
                SubDiagramSettings.SaveDefaultTemplate(GetCreateTemplate());
                SubDiagramSettings.SaveOpenAfterCreate(CreateSubDiagramOpenCheckBox.IsChecked == true);
                _lastCreatePlan = plan;
                _logger.LogInformation("Created and linked a sub-diagram");
                ShowToast($"Created {relative} and linked it. Ctrl+Z removes the link (the file stays).");
            }
            catch (IOException ex)
            {
                _logger.LogWarning($"Sub-diagram file not created: {ex.Message}");
                ShowCreateSubDiagramError("The file couldn't be created (it may already exist). Choose another name.");
                args.Cancel = true;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Create & Link failed: {ex.Message}", ex);
                ShowCreateSubDiagramError("The sub-diagram couldn't be created: " + ex.Message);
                args.Cancel = true;
            }
        }

        /// <summary>The child folder stays inside the workspace root (or the parent's folder without one).</summary>
        private bool IsInsideCreateRoot(string directory)
        {
            var comparison = SubDiagramNavigation.PathComparison;
            var parentPath = _tabService.ActiveTab?.FilePath;
            if (string.IsNullOrEmpty(parentPath)) return false;
            var parentDir = Path.GetDirectoryName(Path.GetFullPath(parentPath));
            if (string.IsNullOrEmpty(parentDir)) return false;
            var root = !string.IsNullOrEmpty(_workspaceRoot) && CrossFileLinkResolverService.IsInsideRoot(parentPath, _workspaceRoot, comparison)
                ? _workspaceRoot
                : parentDir;
            return CrossFileLinkResolverService.IsInsideRoot(Path.GetFullPath(directory), Path.GetFullPath(root), comparison);
        }

        /// <summary>The child path relative to the workspace root (or the parent's folder), with '/' separators.</summary>
        private string DescribeChildPath(string? childFullPath)
        {
            if (string.IsNullOrEmpty(childFullPath)) return string.Empty;
            try
            {
                var baseDir = !string.IsNullOrEmpty(_workspaceRoot)
                    && CrossFileLinkResolverService.IsInsideRoot(childFullPath, _workspaceRoot, SubDiagramNavigation.PathComparison)
                    ? _workspaceRoot
                    : Path.GetDirectoryName(_tabService.ActiveTab?.FilePath ?? string.Empty);
                if (string.IsNullOrEmpty(baseDir)) return Path.GetFileName(childFullPath);
                return Path.GetRelativePath(baseDir, childFullPath).Replace('\\', '/');
            }
            catch (Exception)
            {
                return Path.GetFileName(childFullPath);
            }
        }

        private SubDiagramFolderMode GetCreateFolderMode() =>
            Enum.TryParse<SubDiagramFolderMode>((CreateSubDiagramFolderCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var mode)
                ? mode
                : SubDiagramSettingsService.DefaultFolderMode;

        private SubDiagramTemplate GetCreateTemplate() =>
            Enum.TryParse<SubDiagramTemplate>((CreateSubDiagramTemplateCombo.SelectedItem as ComboBoxItem)?.Tag as string, out var template)
                ? template
                : SubDiagramSettingsService.DefaultTemplate;

        private void ShowCreateSubDiagramError(string message)
        {
            CreateSubDiagramErrorText.Text = message;
            CreateSubDiagramErrorText.Visibility = Visibility.Visible;
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            var item = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.Ordinal));
            combo.SelectedItem = item ?? combo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        }

        #endregion
    }
}
