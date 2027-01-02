// MainWindow.FindReplace.cs
// Partial class for MainWindow containing the Find & Replace bar docked above the code editor:
// Ctrl+F / Ctrl+H / F3 / Shift+F3 / Enter / Escape handling, incremental search with a match
// counter, match case / whole word options, selecting matches in the editor, and replace /
// replace all. Matching and replacing is done by TextSearchService.

using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using Windows.System;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Find & Replace

        private const string ChevronCollapsedGlyph = ""; // ChevronRight
        private const string ChevronExpandedGlyph = "";  // ChevronDown

        /// <summary>Pause after typing in the find box before searching.</summary>
        private static readonly TimeSpan FindQueryRefreshDelay = TimeSpan.FromMilliseconds(120);

        /// <summary>Pause after an editor edit before the match count is refreshed.</summary>
        private static readonly TimeSpan FindEditorRefreshDelay = TimeSpan.FromMilliseconds(300);

        private DispatcherTimer? _findRefreshTimer;

        /// <summary>True if the pending refresh should also select the nearest match (query changed).</summary>
        private bool _findRefreshSelectsMatch;

        private IReadOnlyList<SearchMatch> _findMatches = Array.Empty<SearchMatch>();

        /// <summary>Index into <see cref="_findMatches"/> of the selected match, or -1.</summary>
        private int _findCurrentIndex = -1;

        /// <summary>Editor text, query and options <see cref="_findMatches"/> were computed from.</summary>
        private string? _findSnapshot;
        private string? _findSnapshotQuery;
        private SearchOptions? _findSnapshotOptions;

        /// <summary>
        /// Text position incremental search starts from: the caret when the bar opened, then the
        /// last selected match, so refining the query stays at the same place in the document.
        /// </summary>
        private int _findAnchor;

        private bool _isReplaceRowVisible;

        private bool IsFindBarOpen => FindReplaceBar.Visibility == Visibility.Visible;

        private SearchOptions CurrentSearchOptions => new()
        {
            CaseSensitive = MatchCaseToggle.IsChecked == true,
            WholeWord = WholeWordToggle.IsChecked == true
        };

        private void InitializeFindReplace()
        {
            _findRefreshTimer = new DispatcherTimer();
            _findRefreshTimer.Tick += FindRefreshTimer_Tick;
            CodeEditor.TextChanged += FindReplace_EditorTextChanged;
        }

        private void CleanupFindReplace()
        {
            if (_findRefreshTimer != null)
            {
                _findRefreshTimer.Stop();
                _findRefreshTimer.Tick -= FindRefreshTimer_Tick;
            }
            CodeEditor.TextChanged -= FindReplace_EditorTextChanged;
        }

        #region Commands (menu, accelerators, buttons)

        /// <summary>Edit > Find... (Ctrl+F).</summary>
        private void Find_Click(object sender, RoutedEventArgs e) => OpenFindBar(showReplace: false);

        /// <summary>Edit > Replace... (Ctrl+H).</summary>
        private void Replace_Click(object sender, RoutedEventArgs e) => OpenFindBar(showReplace: true);

        /// <summary>Next match button, Edit > Find Next (F3).</summary>
        private void FindNext_Click(object sender, RoutedEventArgs e) => NavigateFind(forward: true);

        /// <summary>Previous match button, Edit > Find Previous (Shift+F3).</summary>
        private void FindPrevious_Click(object sender, RoutedEventArgs e) => NavigateFind(forward: false);

        private void CloseFind_Click(object sender, RoutedEventArgs e) => CloseFindBar();

        private void ReplaceOne_Click(object sender, RoutedEventArgs e) => ReplaceCurrentMatch();

        private void ReplaceAll_Click(object sender, RoutedEventArgs e) => ReplaceAllMatches();

        private void ReplaceRowToggleButton_Click(object sender, RoutedEventArgs e)
        {
            SetReplaceRowVisible(!_isReplaceRowVisible);
            if (_isReplaceRowVisible)
            {
                ReplaceTextBox.Focus(FocusState.Programmatic);
            }
        }

        private void FindOption_Click(object sender, RoutedEventArgs e)
        {
            // Re-run the search with the new options, staying at the same place
            RefreshFindMatches(selectFromAnchor: true);
        }

        #endregion

        #region Keyboard

        /// <summary>Escape anywhere in the bar closes it and returns focus to the editor.</summary>
        private void FindReplaceBar_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                CloseFindBar();
                e.Handled = true;
            }
        }

        /// <summary>Enter: next match; Shift+Enter: previous match; Ctrl+Alt+Enter: replace all.</summary>
        private void FindTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter) return;

            if (_isReplaceRowVisible && IsKeyDown(VirtualKey.Control) && IsKeyDown(VirtualKey.Menu))
            {
                ReplaceAllMatches();
            }
            else
            {
                NavigateFind(forward: !IsKeyDown(VirtualKey.Shift));
            }
            e.Handled = true;
        }

        /// <summary>Enter: replace the current match and move to the next; Ctrl+Alt+Enter: replace all.</summary>
        private void ReplaceTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter) return;

            if (IsKeyDown(VirtualKey.Control) && IsKeyDown(VirtualKey.Menu))
            {
                ReplaceAllMatches();
            }
            else
            {
                ReplaceCurrentMatch();
            }
            e.Handled = true;
        }

        #endregion

        #region Open / close

        /// <summary>
        /// Shows the bar (with the replace row for Ctrl+H), pre-fills the query from a single-line
        /// editor selection and focuses the find box (or the replace box for Ctrl+H when there is
        /// already a query).
        /// </summary>
        private void OpenFindBar(bool showReplace, bool selectNearest = true)
        {
            try
            {
                var editorText = GetEditorSearchText();
                var fromBar = IsFocusInFindBar();

                // Start searching where the user is: the selection start, or the caret
                if (!fromBar)
                {
                    var (selectionStart, _) = GetEditorSelectionRange(editorText);
                    _findAnchor = selectionStart;
                }

                FindReplaceBar.Visibility = Visibility.Visible;
                SetReplaceRowVisible(showReplace);

                // Pressing Ctrl+F again inside the bar must not overwrite the query with the
                // (case-insensitively) matched text that is selected in the editor
                var selection = fromBar ? null : GetSingleLineEditorSelection();
                if (!string.IsNullOrEmpty(selection) && selection != FindTextBox.Text)
                {
                    FindTextBox.Text = selection; // TextChanged schedules the search
                }
                else if (fromBar)
                {
                    // Already working in the bar (e.g. Ctrl+H after Ctrl+F): keep the current match
                    EnsureFindMatchesCurrent();
                    UpdateFindMatchCount();
                }
                else
                {
                    // Highlight the nearest match (F3 navigates from the caret itself instead)
                    RefreshFindMatches(selectFromAnchor: selectNearest, editorText);
                }

                if (showReplace && FindTextBox.Text.Length > 0)
                {
                    ReplaceTextBox.Focus(FocusState.Programmatic);
                    ReplaceTextBox.SelectAll();
                }
                else
                {
                    FindTextBox.Focus(FocusState.Programmatic);
                    FindTextBox.SelectAll();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to open the find bar: {ex.Message}", ex);
            }
        }

        private void CloseFindBar()
        {
            _findRefreshTimer?.Stop();
            FindReplaceBar.Visibility = Visibility.Collapsed;
            _findMatches = Array.Empty<SearchMatch>();
            _findCurrentIndex = -1;
            _findSnapshot = null;
            _findSnapshotQuery = null;
            FindMatchCountText.Text = string.Empty;
            CodeEditor.Focus(FocusState.Programmatic);
        }

        private void SetReplaceRowVisible(bool visible)
        {
            _isReplaceRowVisible = visible;
            var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            ReplaceTextBox.Visibility = visibility;
            ReplaceButtonsPanel.Visibility = visibility;
            ReplaceRowToggleIcon.Glyph = visible ? ChevronExpandedGlyph : ChevronCollapsedGlyph;
            ToolTipService.SetToolTip(ReplaceRowToggleButton, visible ? "Hide Replace" : "Show Replace (Ctrl+H)");
        }

        private bool IsFocusInFindBar()
        {
            var xamlRoot = Content?.XamlRoot;
            if (xamlRoot == null) return false;

            var element = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
            while (element != null)
            {
                if (ReferenceEquals(element, FindReplaceBar)) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        #endregion

        #region Searching

        private void FindTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            // TextChanged is raised asynchronously: skip it if this query was already searched
            // (e.g. pre-filled and then immediately navigated with F3)
            if (string.Equals(FindTextBox.Text, _findSnapshotQuery, StringComparison.Ordinal)) return;

            // Incremental search: select the first match at/after the anchor as the user types
            ScheduleFindRefresh(selectMatch: true, FindQueryRefreshDelay);
        }

        private void FindReplace_EditorTextChanged(TextControlBoxNS.TextControlBox sender)
        {
            // Keep the counter current while editing, without moving the selection
            if (!IsFindBarOpen) return;
            ScheduleFindRefresh(selectMatch: false, FindEditorRefreshDelay);
        }

        private void ScheduleFindRefresh(bool selectMatch, TimeSpan delay)
        {
            if (_findRefreshTimer == null || !IsFindBarOpen) return;

            // A pending query refresh keeps selecting even if an editor edit arrives meanwhile
            _findRefreshSelectsMatch = selectMatch || (_findRefreshTimer.IsEnabled && _findRefreshSelectsMatch);
            _findRefreshTimer.Stop();
            _findRefreshTimer.Interval = delay;
            _findRefreshTimer.Start();
        }

        private void FindRefreshTimer_Tick(object? sender, object e)
        {
            _findRefreshTimer?.Stop();
            if (!IsFindBarOpen) return;

            try
            {
                var text = GetEditorSearchText();
                if (!_findRefreshSelectsMatch && string.Equals(text, _findSnapshot, StringComparison.Ordinal))
                {
                    return; // e.g. our own replace, which already refreshed the matches
                }
                RefreshFindMatches(_findRefreshSelectsMatch, text);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Find refresh failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Recomputes all matches of the query in the editor text. With
        /// <paramref name="selectFromAnchor"/>, selects the first match at or after the anchor.
        /// </summary>
        private void RefreshFindMatches(bool selectFromAnchor, string? editorText = null)
        {
            _findRefreshTimer?.Stop();

            var text = editorText ?? GetEditorSearchText();
            var options = CurrentSearchOptions;
            _findSnapshot = text;
            _findSnapshotQuery = FindTextBox.Text;
            _findSnapshotOptions = options;
            _findMatches = TextSearchService.FindAll(text, FindTextBox.Text, options);
            _findCurrentIndex = -1;

            if (selectFromAnchor && _findMatches.Count > 0)
            {
                _findCurrentIndex = TextSearchService.FindNextIndex(_findMatches, _findAnchor);
                SelectEditorMatch(text, _findMatches[_findCurrentIndex]);
            }

            UpdateFindMatchCount();
        }

        /// <summary>
        /// Selects the next / previous match (wrapping around). Without a current match it starts
        /// from the editor selection or caret. Opens the bar if it is closed (F3).
        /// </summary>
        private void NavigateFind(bool forward)
        {
            if (!IsFindBarOpen)
            {
                OpenFindBar(showReplace: false, selectNearest: false);
            }

            if (string.IsNullOrEmpty(FindTextBox.Text))
            {
                FindTextBox.Focus(FocusState.Programmatic);
                return;
            }

            try
            {
                var text = EnsureFindMatchesCurrent();
                if (_findMatches.Count == 0)
                {
                    UpdateFindMatchCount();
                    return;
                }

                int next;
                if (_findCurrentIndex >= 0)
                {
                    var count = _findMatches.Count;
                    next = forward ? (_findCurrentIndex + 1) % count : (_findCurrentIndex - 1 + count) % count;
                }
                else
                {
                    var (selectionStart, selectionEnd) = GetEditorSelectionRange(text);
                    next = forward
                        ? TextSearchService.FindNextIndex(_findMatches, selectionEnd)
                        : TextSearchService.FindPreviousIndex(_findMatches, selectionStart);
                }

                _findCurrentIndex = next;
                _findAnchor = _findMatches[next].Index;
                SelectEditorMatch(text, _findMatches[next]);
                UpdateFindMatchCount();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Find navigation failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Returns the current editor text, recomputing the matches (and dropping the current
        /// match) if the text, query or options changed since they were computed.
        /// </summary>
        private string EnsureFindMatchesCurrent()
        {
            var text = GetEditorSearchText();
            var isCurrent = _findRefreshTimer?.IsEnabled != true
                && string.Equals(text, _findSnapshot, StringComparison.Ordinal)
                && string.Equals(FindTextBox.Text, _findSnapshotQuery, StringComparison.Ordinal)
                && CurrentSearchOptions == _findSnapshotOptions;
            if (!isCurrent)
            {
                RefreshFindMatches(selectFromAnchor: false, text);
            }
            return text;
        }

        private void UpdateFindMatchCount()
        {
            FindMatchCountText.Text = TextSearchService.FormatMatchCounter(
                _findCurrentIndex, _findMatches.Count, hasQuery: FindTextBox.Text.Length > 0);
        }

        #endregion

        #region Replacing

        /// <summary>
        /// Replaces the selected match and selects the next one. If no match is selected yet,
        /// the first press only selects the next match (so nothing is replaced unseen).
        /// </summary>
        private void ReplaceCurrentMatch()
        {
            if (string.IsNullOrEmpty(FindTextBox.Text) || CodeEditor.IsReadonly) return;

            try
            {
                var text = EnsureFindMatchesCurrent();
                if (_findCurrentIndex < 0 || _findCurrentIndex >= _findMatches.Count)
                {
                    NavigateFind(forward: true);
                    return;
                }

                var match = _findMatches[_findCurrentIndex];
                var replacement = ReplaceTextBox.Text ?? string.Empty;
                SetEditorTextFromFindReplace(TextSearchService.ReplaceMatch(text, match, replacement));

                // Continue after the inserted text so a replacement containing the query is not re-matched
                _findAnchor = match.Index + replacement.Length;
                RefreshFindMatches(selectFromAnchor: true);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Replace failed: {ex.Message}", ex);
            }
        }

        private void ReplaceAllMatches()
        {
            if (string.IsNullOrEmpty(FindTextBox.Text) || CodeEditor.IsReadonly) return;

            try
            {
                var text = GetEditorSearchText();
                var result = TextSearchService.ReplaceAll(text, FindTextBox.Text, ReplaceTextBox.Text, CurrentSearchOptions);
                if (result.Count == 0)
                {
                    RefreshFindMatches(selectFromAnchor: false, text);
                    return;
                }

                var caretLine = CodeEditor.CurrentLineIndex;
                SetEditorTextFromFindReplace(result.Text);
                CodeEditor.SetCursorPosition(System.Math.Max(0, caretLine), 0, scrollIntoView: true, autoClamp: true);

                RefreshFindMatches(selectFromAnchor: false);
                FindMatchCountText.Text = result.Count == 1 ? "Replaced 1" : $"Replaced {result.Count}";
                _logger.LogInformation($"Replace all: {result.Count} replacement(s)");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Replace all failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Replaces the editor text as a user edit: recorded for undo, marks the tab dirty and
        /// schedules a preview render (via the editor's TextChanged handler).
        /// </summary>
        private void SetEditorTextFromFindReplace(string text)
        {
            CodeEditor.Text = text;
        }

        #endregion

        #region Editor text and selection

        /// <summary>
        /// The editor text with every line break as a single '\n'. TextControlBox selection
        /// indices count each line break as one character, so match indices computed on this
        /// text can be passed to SetSelection directly.
        /// </summary>
        private string GetEditorSearchText() => string.Join("\n", CodeEditor.Lines);

        /// <summary>Selection start and end (equal to the caret when nothing is selected).</summary>
        private (int Start, int End) GetEditorSelectionRange(string editorText)
        {
            if (CodeEditor.HasSelection && CodeEditor.CalculateSelectionPosition() is { Length: > 0 } selection)
            {
                return (selection.Index, selection.Index + selection.Length);
            }

            var caret = CodeEditor.CursorPosition is { } cursor
                ? TextSearchService.GetIndex(editorText, cursor.LineNumber, cursor.CharacterPosition)
                : 0;
            return (caret, caret);
        }

        /// <summary>Selected editor text if it is a non-empty single line (used to pre-fill the query).</summary>
        private string? GetSingleLineEditorSelection()
        {
            if (!CodeEditor.HasSelection) return null;

            var selected = CodeEditor.SelectedText;
            if (string.IsNullOrEmpty(selected) || selected.IndexOfAny(new[] { '\r', '\n' }) >= 0)
            {
                return null;
            }
            return selected;
        }

        /// <summary>Selects the match in the editor and scrolls it into view (without moving focus).</summary>
        private void SelectEditorMatch(string editorText, SearchMatch match)
        {
            try
            {
                CodeEditor.SetSelection(match.Index, match.Length);
                var (line, _) = TextSearchService.GetLineAndColumn(editorText, match.Index);
                CodeEditor.ScrollLineToCenter(line);
                CodeEditor.ScrollIntoViewHorizontally();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to select match: {ex.Message}", ex);
            }
        }

        #endregion

        #endregion
    }
}
