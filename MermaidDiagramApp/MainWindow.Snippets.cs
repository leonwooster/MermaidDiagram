// MainWindow.Snippets.cs
// Partial class for MainWindow containing the Mermaid template / custom snippet picker
// (Edit > Insert Mermaid Template / Snippet…, Ctrl+K from the editor or the preview) and
// Edit > Save Selection as Snippet…. The library (built-in starters + Data\snippets.json),
// search and insertion formatting live in SnippetLibraryService; the dialogs are declared in
// MainWindow.xaml (SnippetPickerDialog, SaveSnippetDialog) so they follow the app theme.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Mermaid templates and snippets

        private readonly SnippetLibraryService _snippetLibrary = new();
        private readonly ObservableCollection<SnippetListItem> _snippetItems = new();
        private bool _isSnippetPickerOpen;
        private bool _isSnippetInsertRequested;
        private bool _isUpdatingSnippetCategories;

        /// <summary>Ctrl+K from the window (tunneling, so the editor never sees it). Returns true if handled.</summary>
        private bool TryHandleSnippetKey(KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.K) return false;
            if (!IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Shift) || IsKeyDown(VirtualKey.Menu)) return false;
            if (IsContentDialogOpen()) return false;

            _ = ShowSnippetPickerAsync();
            return true;
        }

        private void InsertSnippet_Click(object sender, RoutedEventArgs e) => _ = ShowSnippetPickerAsync();

        private void SaveSelectionAsSnippet_Click(object sender, RoutedEventArgs e) => _ = ShowSaveSnippetDialogAsync();

        /// <summary>The active document is Markdown (snippets go in as a fenced ```mermaid block).</summary>
        private bool IsActiveDocumentMarkdown()
        {
            if (_currentContentType == ContentType.Markdown || _currentContentType == ContentType.MarkdownWithMermaid)
            {
                return true;
            }

            var extension = Path.GetExtension(_tabService.ActiveTab?.FilePath ?? string.Empty);
            return string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".markdown", StringComparison.OrdinalIgnoreCase);
        }

        private async Task ShowSnippetPickerAsync()
        {
            if (_isSnippetPickerOpen || IsContentDialogOpen()) return;
            if (_isBuilderVisible)
            {
                ShowStatusNote("Close the Diagram Builder to insert a snippet");
                return;
            }

            _isSnippetPickerOpen = true;
            try
            {
                // Another window may have saved snippets since we last looked
                _snippetLibrary.Reload();

                SnippetListView.ItemsSource = _snippetItems;
                SnippetSearchBox.Text = string.Empty;
                RefreshSnippetCategories(SnippetPickerLogic.AllCategories);
                RefreshSnippetList(selectFirst: true);
                SnippetInsertHintText.Text = IsActiveDocumentMarkdown()
                    ? "Inserted at the cursor as a ```mermaid block"
                    : "Inserted at the cursor";

                _isSnippetInsertRequested = false;
                var result = await PrepareDialog(SnippetPickerDialog).ShowAsync();
                if ((result == ContentDialogResult.Primary || _isSnippetInsertRequested)
                    && SnippetListView.SelectedItem is SnippetListItem item)
                {
                    InsertSnippetIntoEditor(item.Snippet);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Snippet picker failed: {ex.Message}", ex);
            }
            finally
            {
                _isSnippetPickerOpen = false;
            }
        }

        private void RefreshSnippetCategories(string? selected)
        {
            _isUpdatingSnippetCategories = true;
            try
            {
                var categories = SnippetPickerLogic.GetCategories(_snippetLibrary.GetAllSnippets());
                SnippetCategoryComboBox.ItemsSource = categories;
                var match = categories.FirstOrDefault(c => string.Equals(c, selected, StringComparison.OrdinalIgnoreCase));
                SnippetCategoryComboBox.SelectedItem = match ?? SnippetPickerLogic.AllCategories;
            }
            finally
            {
                _isUpdatingSnippetCategories = false;
            }
        }

        /// <summary>Search text (all words must match) plus the category filter.</summary>
        private void RefreshSnippetList(bool selectFirst)
        {
            var previous = (SnippetListView.SelectedItem as SnippetListItem)?.Snippet.Id;
            var matches = SnippetPickerLogic.FilterByCategory(
                _snippetLibrary.Search(SnippetSearchBox.Text),
                SnippetCategoryComboBox.SelectedItem as string);

            _snippetItems.Clear();
            foreach (var snippet in matches)
            {
                _snippetItems.Add(new SnippetListItem(snippet));
            }

            var hasItems = _snippetItems.Count > 0;
            SnippetEmptyText.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            SnippetPickerDialog.IsPrimaryButtonEnabled = hasItems;

            if (hasItems)
            {
                var keep = selectFirst ? null : _snippetItems.FirstOrDefault(i => i.Snippet.Id == previous);
                SnippetListView.SelectedItem = keep ?? _snippetItems[0];
                SnippetListView.ScrollIntoView(SnippetListView.SelectedItem);
            }
            UpdateSnippetPreview();
        }

        private void UpdateSnippetPreview()
        {
            if (SnippetListView.SelectedItem is SnippetListItem item)
            {
                SnippetPreviewTitle.Text = item.Title;
                SnippetPreviewDescription.Text = item.Snippet.Description;
                SnippetPreviewDescription.Visibility = string.IsNullOrWhiteSpace(item.Snippet.Description) ? Visibility.Collapsed : Visibility.Visible;
                SnippetPreviewCode.Text = SnippetLibraryService.StripFence(item.Snippet.Content);
                SnippetDeleteButton.Visibility = item.IsCustom ? Visibility.Visible : Visibility.Collapsed;
                SnippetPickerDialog.IsPrimaryButtonEnabled = true;
            }
            else
            {
                SnippetPreviewTitle.Text = string.Empty;
                SnippetPreviewDescription.Visibility = Visibility.Collapsed;
                SnippetPreviewCode.Text = string.Empty;
                SnippetDeleteButton.Visibility = Visibility.Collapsed;
                SnippetPickerDialog.IsPrimaryButtonEnabled = false;
            }
        }

        private void SnippetSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            RefreshSnippetList(selectFirst: true);
        }

        private void SnippetSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            // Enter inserts the selected snippet
            if (e.Key == VirtualKey.Enter)
            {
                if (SnippetListView.SelectedItem is SnippetListItem)
                {
                    _isSnippetInsertRequested = true;
                    SnippetPickerDialog.Hide();
                }
                e.Handled = true;
                return;
            }

            // Up / Down move through the list while typing
            if (_snippetItems.Count == 0 || (e.Key != VirtualKey.Down && e.Key != VirtualKey.Up)) return;

            var index = System.Math.Max(0, SnippetListView.SelectedIndex);
            index = e.Key == VirtualKey.Down
                ? System.Math.Min(_snippetItems.Count - 1, index + 1)
                : System.Math.Max(0, index - 1);
            SnippetListView.SelectedIndex = index;
            SnippetListView.ScrollIntoView(SnippetListView.SelectedItem);
            e.Handled = true;
        }

        private void SnippetCategoryComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isUpdatingSnippetCategories) return;
            RefreshSnippetList(selectFirst: true);
        }

        private void SnippetListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateSnippetPreview();
        }

        private void SnippetListView_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (SnippetListView.SelectedItem is not SnippetListItem) return;
            _isSnippetInsertRequested = true;
            SnippetPickerDialog.Hide();
        }

        /// <summary>Delete button flyout: removes the selected custom snippet (built-ins can't be deleted).</summary>
        private void SnippetDeleteConfirm_Click(object sender, RoutedEventArgs e)
        {
            SnippetDeleteFlyout.Hide();
            if (SnippetListView.SelectedItem is not SnippetListItem { IsCustom: true } item) return;

            try
            {
                if (_snippetLibrary.DeleteCustomSnippet(item.Snippet.Id))
                {
                    _logger.LogInformation($"Deleted custom snippet '{item.Title}'");
                    RefreshSnippetCategories(SnippetCategoryComboBox.SelectedItem as string);
                    RefreshSnippetList(selectFirst: true);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to delete snippet: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Inserts the snippet at the cursor (replacing any selection): a fenced ```mermaid block
        /// on its own lines in Markdown, raw Mermaid in .mmd documents. One undo step.
        /// </summary>
        private void InsertSnippetIntoEditor(MermaidSnippet snippet)
        {
            try
            {
                var isMarkdown = IsActiveDocumentMarkdown();
                var text = SnippetLibraryService.FormatForInsertion(snippet, isMarkdown);

                // A fence must start a line: break the line when the caret is mid-line
                if (isMarkdown && !CodeEditor.HasSelection && CodeEditor.CursorPosition is { CharacterPosition: > 0 })
                {
                    text = "\n" + text;
                }

                CodeEditor.SelectedText = text;
                CodeEditor.Focus(FocusState.Programmatic);
                ShowStatusNote($"Inserted “{snippet.Title}”");
                _logger.LogInformation($"Inserted snippet '{snippet.Title}' ({(isMarkdown ? "fenced" : "raw")})");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to insert snippet: {ex.Message}", ex);
            }
        }

        #endregion

        #region Save Selection as Snippet

        private async Task ShowSaveSnippetDialogAsync()
        {
            if (IsContentDialogOpen()) return;

            try
            {
                var content = GetSnippetSourceText();
                SaveSnippetTitleBox.Text = SnippetPickerLogic.SuggestTitle(content);
                SaveSnippetCategoryBox.ItemsSource = SnippetPickerLogic.GetCategories(_snippetLibrary.GetAllSnippets())
                    .Where(c => c != SnippetPickerLogic.AllCategories)
                    .ToList();
                SaveSnippetCategoryBox.Text = SnippetLibraryService.DefaultCustomCategory;
                SaveSnippetDescriptionBox.Text = string.Empty;
                SaveSnippetContentBox.Text = content;
                SaveSnippetErrorText.Visibility = Visibility.Collapsed;

                await PrepareDialog(SaveSnippetDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Save snippet dialog failed: {ex.Message}", ex);
            }
        }

        private void SaveSnippetDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            try
            {
                var snippet = _snippetLibrary.SaveCustomSnippet(
                    SaveSnippetTitleBox.Text,
                    SaveSnippetCategoryBox.Text,
                    SaveSnippetDescriptionBox.Text,
                    SaveSnippetContentBox.Text);
                _logger.LogInformation($"Saved custom snippet '{snippet.Title}' to {_snippetLibrary.FilePath}");
                ShowStatusNote($"Saved snippet “{snippet.Title}” (Ctrl+K to insert)");
            }
            catch (ArgumentException ex)
            {
                // Title or content missing: keep the dialog open and say what's wrong
                args.Cancel = true;
                SaveSnippetErrorText.Text = ex.ParamName == "title"
                    ? "Enter a title for the snippet."
                    : "The snippet has no Mermaid content.";
                SaveSnippetErrorText.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                _logger.LogError($"Failed to save snippet: {ex.Message}", ex);
                SaveSnippetErrorText.Text = $"The snippet could not be saved: {ex.Message}";
                SaveSnippetErrorText.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// The editor selection; else the ```mermaid block around the caret (Markdown) or the whole
        /// diagram (.mmd).
        /// </summary>
        private string GetSnippetSourceText()
        {
            if (CodeEditor.HasSelection && !string.IsNullOrWhiteSpace(CodeEditor.SelectedText))
            {
                return SnippetLibraryService.StripFence(CodeEditor.SelectedText.Replace("\r\n", "\n"));
            }

            var text = CodeEditor.Text ?? string.Empty;
            if (!IsActiveDocumentMarkdown()) return text.Replace("\r\n", "\n").Trim('\n');

            var caretLine = System.Math.Max(0, CodeEditor.CurrentLineIndex) + 1;
            MermaidBlock? around = null;
            foreach (var block in BatchExportService.ExtractMermaidBlocks(text))
            {
                var codeLines = block.Code.Length == 0 ? 0 : block.Code.Split('\n').Length;
                if (caretLine >= block.LineNumber && caretLine <= block.LineNumber + codeLines + 1)
                {
                    around = block;
                }
            }
            return around?.Code.Trim('\n') ?? string.Empty;
        }

        #endregion
    }
}
