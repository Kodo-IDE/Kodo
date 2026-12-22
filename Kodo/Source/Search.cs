// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using Kodo.Editor;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{

    private void RestartSearchFilterDebounce()
    {
        _searchFilterDebounceTimer.Stop();
        _searchFilterDebounceTimer.Start();
    }

    private void SearchFilterDebounceTimer_OnTick(object? sender, EventArgs e)
    {
        _searchFilterDebounceTimer.Stop();
        FlushPendingSearchFilters();
    }

    private void FlushPendingSearchFilters()
    {
        if (_extensionSearchPending)
        {
            _extensionSearchPending = false;
            NotifyExtensionFiltersChanged();
        }
        if (_settingsSearchPending)
        {
            _settingsSearchPending = false;
            NotifySettingsSearchChanged();
        }
    }

    private void SettingsSearchTextBox_OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_searchFilterDebounceTimer.IsEnabled)
            _searchFilterDebounceTimer.Stop();
        if (_settingsSearchPending)
            FlushPendingSearchFilters();
    }

    private static void CollectSearchableText(StyledElement element, StringBuilder sb)
    {
        if (element is TextBlock { Text: { Length: > 0 } text })
            sb.Append(text).Append(' ');

        if (element is HeaderedContentControl { Header: string header } && !string.IsNullOrWhiteSpace(header))
            sb.Append(header).Append(' ');

        if (element is ContentControl { Content: string content } && !string.IsNullOrWhiteSpace(content))
            sb.Append(content).Append(' ');

        if (element is TextBox { PlaceholderText: { Length: > 0 } placeholder })
            sb.Append(placeholder).Append(' ');

        if (element is Control control && ToolTip.GetTip(control) is string tip && !string.IsNullOrWhiteSpace(tip))
            sb.Append(tip).Append(' ');
    }

    private static string GetSettingsCardSearchText(Control? card)
    {
        if (card is null)
            return string.Empty;

        var sb = new StringBuilder();
        CollectSearchableText(card, sb);
        foreach (var descendant in card.GetVisualDescendants())
        {
            if (descendant is StyledElement styled)
                CollectSearchableText(styled, sb);
        }

        return sb.ToString();
    }

    private bool MatchesSettingsSearchCard(Control? card)
    {
        return string.IsNullOrWhiteSpace(_settingsSearchText) ||
               GetSettingsCardSearchText(card).Contains(_settingsSearchText, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsSettingsCardPlatformSupported(Control card) => card.Name switch
    {
        "TerminalSettingsCard" => IsTerminalSupported,
        _ => true
    };

    private static bool IsSettingsSearchStateManaged(Control control) =>
        control.Name is "SafeModeSettingsCard" or "SectionHeaderSafeMode";

    private bool IsSettingsSectionPlatformSupported(Control header) => header.Name switch
    {
        "SectionHeaderTerminal" => IsTerminalSupported,
        _ => true
    };

    private void NotifySettingsSearchChanged()
    {
        if (FindSettingsControl<StackPanel>("SettingsCardsPanel") is not { } settingsCards)
            return;
        var cards = settingsCards.Children
            .OfType<Control>()
            .Where(c => c.Name != "SettingsSearchEmptyPlaceholder" &&
                        (c.Name is null || !c.Name.StartsWith("SectionHeader", StringComparison.Ordinal)) &&
                        !IsSettingsSearchStateManaged(c))
            .ToList();
        var headers = settingsCards.Children
            .OfType<Control>()
            .Where(c => c.Name?.StartsWith("SectionHeader", StringComparison.Ordinal) == true)
            .ToList();
        var groupVisible = cards
            .GroupBy(SettingsCardGroupKey)
            .ToDictionary(g => g.Key, g => g.Any(MatchesSettingsSearchCard));

        var anyVisible = false;
        foreach (var card in cards)
        {
            var visible = IsSettingsCardPlatformSupported(card) && groupVisible[SettingsCardGroupKey(card)];
            card.IsVisible = visible;
            anyVisible |= visible;
        }

        foreach (var header in headers)
        {
            if (IsSettingsSearchStateManaged(header))
                continue;

            if (!IsSettingsSectionPlatformSupported(header))
            {
                header.IsVisible = false;
                continue;
            }

            var sectionTag = header.Tag as string;
            if (sectionTag is null)
            {
                header.IsVisible = true;
                continue;
            }
            header.IsVisible = cards.Any(c => c.Tag as string == sectionTag && c.IsVisible);
        }

        _isSettingsSearchEmpty = !string.IsNullOrWhiteSpace(_settingsSearchText) && !anyVisible;
        OnPropertyChanged(nameof(IsSettingsSearchEmptyVisible));
    }

    private void SearchInFolderMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<FileTreeItem>(sender) is not { } item) return;
        if (_currentFolderPath is null) return;

        var relativePath = SearchEngine.GetRelativePathOrName(_currentFolderPath, item.FullPath);
        if (!string.IsNullOrEmpty(relativePath))
        {
            SearchIncludeFilter = item.IsDirectory
                ? relativePath.Replace('\\', '/') + "/**"
                : relativePath.Replace('\\', '/');
        }

        OpenSearchPanel(SearchMode.ProjectSearch);
    }

    private void OpenSearchMenu_OnClick(object? sender, RoutedEventArgs e) =>
        OpenSearchPanel(SearchMode.FindInFile);

    private void SearchModeFindInFileButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.find-in-file");
        OpenSearchPanel(SearchMode.FindInFile);
    }

    private void SearchModeFileByNameButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.search-file-by-name");
        OpenSearchPanel(SearchMode.FileByName);
    }

    private void SearchModeProjectButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.find-in-project");
        OpenSearchPanel(SearchMode.ProjectSearch);
    }

    private void SearchMatchCaseButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.toggle-match-case");
        IsSearchMatchCaseEnabled = !IsSearchMatchCaseEnabled;
        if (IsFindInFileSearchMode)
        {
            UpdateFindHighlights();
            FocusSearchInput();
        }
        else if (IsSearchPanelActive)
            RestartSearchDebounce();
    }

    private void SearchWholeWordButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.toggle-whole-word");
        IsSearchWholeWordEnabled = !IsSearchWholeWordEnabled;
        if (IsFindInFileSearchMode)
        {
            UpdateFindHighlights();
            FocusSearchInput();
        }
        else if (IsSearchPanelActive)
            RestartSearchDebounce();
    }

    private void SearchRegexButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.toggle-regular-expression-search");
        IsSearchRegexEnabled = !IsSearchRegexEnabled;
        if (IsFindInFileSearchMode)
        {
            UpdateFindHighlights();
            FocusSearchInput();
        }
        else if (IsSearchPanelActive)
            RestartSearchDebounce();
    }

    private void SearchFilterButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.toggle-search-filters");
        IsFilterRowVisible = !IsFilterRowVisible;
        OnPropertyChanged(nameof(IsFilterRowSupported));
        if (IsFilterRowVisible && IsProjectSearchMode)
            RestartSearchDebounce();
    }

    private void ReplaceButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.replace");
        ReplaceCurrentMatch();
    }

    private async void ReplaceAllButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFindInFileSearchMode || string.IsNullOrEmpty(FindText) || EditorTextBox?.Document is null)
            return;
        RecordPassiveAction("cmd.replace-all");

        var document = EditorTextBox.Document;
        var requestEditor = EditorTextBox;
        var requestPane = _activeEditorPane;
        var requestTab = requestPane.ActiveTab;
        var revision = EditorSession.Revision;
        var documentVersion = document.Version;
        var revisionToken = EditorSession.RevisionCancellationToken;
        var query = FindText;
        var comparison = IsSearchMatchCaseEnabled ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var wholeWord = IsSearchWholeWordEnabled;
        var replacement = ReplaceText ?? string.Empty;
        var regex = BuildFindRegex();
        if (_findRegexInvalid) return;
        List<(int Offset, int Length)> matches;
        var snapshot = EditorTextSnapshotStore.GetSnapshot(document);
        try
        {
            if (regex is null)
                matches = await EditorBackgroundWork.RunAsync(_ => SearchEngine.EnumerateFindMatches(snapshot.Source, query, comparison, wholeWord, null, revisionToken).ToList(), revisionToken);
            else
            {
                var text = await snapshot.GetTextAsync(revisionToken);
                matches = await EditorBackgroundWork.RunAsync(_ => SearchEngine.EnumerateFindMatches(text, query, comparison, wholeWord, regex, revisionToken).ToList(), revisionToken);
            }
        }
        catch (OperationCanceledException) { return; }
        catch (RegexMatchTimeoutException ex)
        {
            KodoDiagnostics.LogDebug("Replace all stopped: the search pattern took too long to evaluate.", ex);
            SearchStatusText = "That pattern is too expensive to search with - try a simpler one.";
            return;
        }
        if (!ReferenceEquals(_activeEditorPane, requestPane) || !ReferenceEquals(EditorTextBox, requestEditor) ||
            !ReferenceEquals(requestPane.ActiveTab, requestTab) || !ReferenceEquals(requestEditor.Document, document) ||
            !ReferenceEquals(document.Version, documentVersion) || EditorSession.Revision != revision || !string.Equals(FindText, query, StringComparison.Ordinal)) return;
        if (matches.Count == 0)
        {
            SearchStatusText = "No matches to replace.";
            return;
        }

        var matchWord = matches.Count == 1 ? "match" : "matches";
        var confirmed = await ShowConfirmationDialogAsync(
            "Replace All?",
            $"This will replace {matches.Count} {matchWord} in the current file. This action can be undone with Ctrl+Z.",
            confirmLabel: "Replace All");
        if (!confirmed || !ReferenceEquals(_activeEditorPane, requestPane) || !ReferenceEquals(EditorTextBox, requestEditor) ||
            !ReferenceEquals(requestPane.ActiveTab, requestTab) || !ReferenceEquals(requestEditor.Document, document) ||
            !ReferenceEquals(document.Version, documentVersion) || EditorSession.Revision != revision ||
            !string.Equals(FindText, query, StringComparison.Ordinal)) return;

        string updated;
        try
        {
            updated = await EditorBackgroundWork.RunAsync(_ => SearchEngine.ReplaceAll(snapshot.Source, matches, replacement, revisionToken), revisionToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ReferenceEquals(_activeEditorPane, requestPane) || !ReferenceEquals(EditorTextBox, requestEditor) ||
            !ReferenceEquals(requestPane.ActiveTab, requestTab) || !ReferenceEquals(requestEditor.Document, document) ||
            !ReferenceEquals(document.Version, documentVersion) || EditorSession.Revision != revision) return;
        try
        {
            document.Replace(0, snapshot.Source.TextLength, updated);
            SearchStatusText = $"Replaced {matches.Count} match{(matches.Count == 1 ? string.Empty : "es")}.";
            RecordSearchQueryAssociation();
        }
        catch (ArgumentException ex) when (ex.Message.Contains("visual line", StringComparison.OrdinalIgnoreCase))
        {
            KodoDiagnostics.LogDebug("Search.ReplaceAll: Visual line race suppressed", ex);
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (ReferenceEquals(_activeEditorPane, requestPane) && ReferenceEquals(EditorTextBox, requestEditor) &&
                        ReferenceEquals(requestPane.ActiveTab, requestTab) && ReferenceEquals(requestEditor.Document, document) &&
                        ReferenceEquals(document.Version, documentVersion) && EditorSession.Revision == revision)
                    {
                        document.Replace(0, snapshot.Source.TextLength, updated);
                        SearchStatusText = $"Replaced {matches.Count} match{(matches.Count == 1 ? string.Empty : "es")}.";
                    }
                }
                catch { }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    private void CloseSearchPanel_OnClick(object? sender, RoutedEventArgs e)
    {
        IsSearchPanelVisible = false;
        FocusEditor();
    }

    private void SearchResultsListBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox listBox) return;

        if (e.Key == Key.Enter)
        {
            if (listBox.SelectedItem is SearchDisplayItem { IsGroupHeader: true, Group: { } group })
                ToggleGroup(group);
            else
                OpenSelectedSearchResult();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            IsSearchPanelVisible = false;
            FocusEditor();
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down)
        {
            int nextIndex = FindNextResultIndex(listBox.SelectedIndex, e.Key == Key.Down ? 1 : -1);
            if (nextIndex >= 0)
            {
                listBox.SelectedIndex = nextIndex;
                e.Handled = true;
            }
            else
            {
                FocusSearchInput();
                ResetHistoryIndex();
                e.Handled = true;
            }
        }
    }

    private int FindNextResultIndex(int current, int direction)
    {
        var items = SearchDisplayItems;
        var next = current + direction;
        while (next >= 0 && next < items.Count)
        {
            if (!items[next].IsGroupHeader)
                return next;
            next += direction;
        }
        return -1;
    }

    private void SearchResultsListBox_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        OpenSelectedSearchResult();
    }

    private void SearchResultsListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SearchResultsListBox?.SelectedItem is SearchDisplayItem { IsGroupHeader: false, Result: { } item } displayItem)
        {
            var index = SearchDisplayItems.IndexOf(displayItem);
            if (index >= 0)
            {
                var captured = index;
                var capturedItem = displayItem;
                var listBoxRef = SearchResultsListBox;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (listBoxRef is null) return;
                    if (captured < 0 || captured >= SearchDisplayItems.Count) return;
                    if (!ReferenceEquals(listBoxRef.SelectedItem, capturedItem) && SearchDisplayItems.IndexOf(capturedItem) != captured) return;
                    try { listBoxRef.ScrollIntoView(captured); } catch { }
                }, Avalonia.Threading.DispatcherPriority.Background);
            }
        }
    }

    private void SearchGroupHeader_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SearchFileGroup group })
            ToggleGroup(group);
    }

    private void OpenSelectedSearchResult()
    {
        if (SearchResultsListBox?.SelectedItem is not SearchDisplayItem { IsGroupHeader: false, Result: { } result })
            return;

        OpenSearchResult(result);
    }

    private void RecordSearchQueryAssociation()
    {
        var query = FindText;
        if (string.IsNullOrWhiteSpace(query) || _suppressPassiveLearning > 0) return;
        var commandId = _searchMode switch
        {
            SearchMode.FindInFile => "cmd.find-in-file",
            SearchMode.FileByName => "cmd.search-file-by-name",
            _ => "cmd.find-in-project",
        };
        RecordPaletteQuerySelection(query, commandId);
    }

    private async void OpenSearchResult(SearchResultItem result)
    {
        StartupTrace.Interaction("search", 0, $"result opening path={Path.GetFileName(result.Path)}");
        RecordSearchQueryAssociation();
        var targetPane = _activeEditorPane;
        var query = FindText;
        await OpenFileFromPathAsync(result.Path, targetPane);

        var destinationPane = ResolveEditorPaneForOpen(targetPane);
        var destinationEditor = GetEditorForPane(destinationPane);
        if (result.LineNumber > 0 && destinationEditor.Document is { } doc &&
            destinationPane.ActiveTab is { } targetTab && FileSystemPaths.Equals(targetTab.Path, result.Path))
        {
            var lineNumber = Math.Clamp(result.LineNumber, 1, doc.LineCount);
            var line = doc.GetLineByNumber(lineNumber);
            var documentVersion = doc.Version;
            var lineText = doc.GetText(line.Offset, line.Length);
            (int Offset, int Length) match = (-1, 0);
            if (!string.IsNullOrEmpty(query))
            {
                match = SearchEngine.FindNextMatch(
                    lineText,
                    query,
                    0,
                    true,
                    IsSearchMatchCaseEnabled ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase,
                    IsSearchWholeWordEnabled,
                    BuildFindRegex());
            }
            var matchOffset = match.Offset;
            match.Length = match.Offset >= 0 ? match.Length : 0;

            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(destinationPane.ActiveTab, targetTab) ||
                    !ReferenceEquals(destinationEditor.Document, doc) ||
                    !ReferenceEquals(doc.Version, documentVersion))
                    return;
                var caretOffset = matchOffset >= 0 ? line.Offset + matchOffset : line.Offset;
                destinationEditor.TextArea.Caret.Offset = caretOffset;
                if (matchOffset >= 0 && match.Length > 0)
                {
                    destinationEditor.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(
                        destinationEditor.TextArea, caretOffset, caretOffset + match.Length);
                }
                else
                {
                    destinationEditor.TextArea.ClearSelection();
                }
                destinationEditor.ScrollToLine(lineNumber);
                destinationEditor.Focus();
            }, DispatcherPriority.Background);
        }
    }

    private void OpenSearchResultMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<SearchResultItem>(sender) is not { } result) return;
        OpenSearchResult(result);
    }

    private void CopySearchResultPathMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<SearchResultItem>(sender) is not { } result) return;
        RecordPassiveAction("cmd.copy-active-file-path");
        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(result.Path);
    }

    private void CopySearchResultRelativePathMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<SearchResultItem>(sender) is not { } result) return;
        RecordPassiveAction("cmd.copy-active-file-relative-path");
        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(GetRelativePathOrFullPath(result.Path));
    }

    private async void RevealSearchResultInExplorerMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<SearchResultItem>(sender) is not { } result) return;
        RecordPassiveAction("cmd.reveal-active-file-in-file-manager");
        await OpenPathInSystemExplorer(result.Path, selectItem: true);
    }

    private void OpenSearchPanel(SearchMode mode, bool recordObservation = true)
    {
        _searchPanelOpenedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        StartupTrace.Interaction("search", 0, $"open requested mode={mode} allowed={CanShowSearchPanelForMode(mode)}");
        if (!CanShowSearchPanelForMode(mode))
            return;

        _searchMode = mode;
        NotifySearchModeChanged();
        if (this.FindControl<Border>("SearchPanelBorder") is { } searchPreset)
            AnimationKit.PresetFade(searchPreset, 12);
        IsSearchPanelVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (this.FindControl<Border>("SearchPanelBorder") is { } searchPanel)
                AnimationKit.FadeIn(searchPanel, 160, 12);
        }, DispatcherPriority.Loaded);
        _searchResults.Clear();
        _searchDisplayItems.Clear();
        SearchResultsListBox!.SelectedIndex = -1;
        SearchStatusText = string.Empty;
        if (mode == SearchMode.FindInFile)
            UpdateFindHighlights();
        else
        {
            SearchTraceStage("panel ready");
            _ = RunActiveSearchAsync();
        }
        FocusSearchInput();
        if (recordObservation)
            RecordObservedAction(mode switch
            {
                SearchMode.FindInFile => "FindInFile",
                SearchMode.FileByName => "cmd.search-file-by-name",
                _ => "ProjectSearch",
            });
    }

    private void ToggleSearchPanel(SearchMode mode)
    {
        if (IsSearchPanelVisible && _searchMode == mode)
        {
            IsSearchPanelVisible = false;
            FocusEditor();
            return;
        }

        OpenSearchPanel(mode);
    }

    private void SwitchSearchMode(SearchMode mode)
    {
        ResetHistoryIndex();
        _searchMode = mode;
        NotifySearchModeChanged();

        if (!CanShowSearchPanelForMode(mode))
        {
            _searchResults.Clear();
            _searchDisplayItems.Clear();
            SearchResultsListBox!.SelectedIndex = -1;
            SearchStatusText = GetModeUnavailableMessage(mode);
            return;
        }

        SearchStatusText = string.Empty;
        _searchResults.Clear();
        _searchDisplayItems.Clear();
        SearchResultsListBox!.SelectedIndex = -1;
        if (mode == SearchMode.FindInFile)
            UpdateFindHighlights();
        else
            _ = RunActiveSearchAsync();
        FocusSearchInput();
    }

    private bool CanShowSearchPanelForMode(SearchMode mode) => mode switch
    {
        SearchMode.FindInFile => CanShowFindInFile,
        SearchMode.FileByName => IsFolderOpen,
        SearchMode.ProjectSearch => IsFolderOpen,
        _ => false,
    };

    private static string GetModeUnavailableMessage(SearchMode mode) => mode switch
    {
        SearchMode.FileByName => "Open a folder to search files by name.",
        SearchMode.ProjectSearch => "Open a folder to search the project.",
        _ => string.Empty,
    };

    private void NotifySearchModeChanged()
    {
        RaiseMany(nameof(IsFindInFileSearchMode), nameof(IsFileByNameSearchMode), nameof(IsProjectSearchMode), nameof(IsSearchResultsVisible), nameof(SearchPlaceholderText), nameof(IsSearchPanelActive));
    }

    private void FocusSearchInput()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var searchTextBox = this.FindControl<TextBox>("SearchTextBox");
            if (searchTextBox is null) return;
            searchTextBox.Focus();
            searchTextBox.SelectAll();
        }, DispatcherPriority.Background);
    }

    private void SearchTextBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            IsSearchPanelVisible = false;
            FocusEditor();
            ResetHistoryIndex();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (_searchMode == SearchMode.FindInFile)
            {
                if (!string.IsNullOrEmpty(FindText))
                    AddToHistory(FindText);
                FindInEditor(forward: true);
            }
            else
            {
                OpenSelectedSearchResult();
            }
            ResetHistoryIndex();
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            CycleHistory(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            if (IsSearchResultsVisible && SearchDisplayItems.Count > 0)
            {
                SearchResultsListBox?.Focus();
                ResetHistoryIndex();
            }
            else
            {
                CycleHistory(1);
            }
            e.Handled = true;
        }
        else
        {
            ResetHistoryIndex();
        }
    }

    private void RestartSearchDebounce()
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void SearchDebounceTimer_OnTick(object? sender, EventArgs e)
    {
        _searchDebounceTimer.Stop();
        _ = RunActiveSearchAsync();
    }

    private List<string> GetCurrentHistory() => _searchMode switch
    {
        SearchMode.FindInFile => _findInFileHistory,
        SearchMode.FileByName => _fileByNameHistory,
        SearchMode.ProjectSearch => _projectSearchHistory,
        _ => _findInFileHistory,
    };

    private void AddToHistory(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        var history = GetCurrentHistory();
        history.Remove(query);
        history.Insert(0, query);
        if (history.Count > 10)
            history.RemoveRange(10, history.Count - 10);
    }

    private void ResetHistoryIndex()
    {
        _historyIndex = -1;
        _savedFindText = string.Empty;
    }

    private void CycleHistory(int direction)
    {
        var history = GetCurrentHistory();
        if (history.Count == 0) return;

        if (_historyIndex < 0)
        {
            _savedFindText = FindText ?? string.Empty;
            _historyIndex = 0;
        }
        else
        {
            _historyIndex -= direction;
        }

        if (_historyIndex < 0)
        {
            FindText = _savedFindText;
            ResetHistoryIndex();
        }
        else if (_historyIndex >= history.Count)
        {
            FindText = _savedFindText;
            ResetHistoryIndex();
        }
        else
        {
            FindText = history[_historyIndex];
        }
    }

    private void RebuildDisplayItems()
    {
        var next = new System.Collections.ObjectModel.ObservableCollection<SearchDisplayItem>();

        if (_searchMode != SearchMode.ProjectSearch)
        {
            foreach (var item in _searchResults)
                next.Add(new SearchDisplayItem { Result = item });
            ReplaceSearchDisplayItems(next);
            UpdateSearchPanelMinWidth();
            return;
        }

        var previousExpansion = _fileGroups
            .ToDictionary(g => g.FilePath, g => g.IsExpanded, FileSystemPaths.Comparer);

        _fileGroups.Clear();

        foreach (var group in _searchResults.GroupBy(r => r.Path, FileSystemPaths.Comparer))
        {
            var items = group.ToList();
            var searchGroup = new SearchFileGroup
            {
                FilePath = group.Key,
                FileName = Path.GetFileName(group.Key),
                RelativePath = items[0].RelativePath,
                MatchCount = items.Count,
                IsExpanded = previousExpansion.TryGetValue(group.Key, out var wasExpanded) && wasExpanded,
            };

            _fileGroups.Add(searchGroup);
            next.Add(new SearchDisplayItem { IsGroupHeader = true, Group = searchGroup });
            if (!searchGroup.IsExpanded) continue;
            foreach (var item in items)
                next.Add(new SearchDisplayItem { Result = item });
        }

        ReplaceSearchDisplayItems(next);
        UpdateSearchPanelMinWidth();
    }

    private void ReplaceSearchDisplayItems(System.Collections.ObjectModel.ObservableCollection<SearchDisplayItem> next)
    {
        _searchDisplayItems = next;
        OnPropertyChanged(nameof(SearchDisplayItems));
    }

    private void UpdateSearchPanelMinWidth()
    {
        if (_searchResults.Count == 0)
        {
            SearchPanelBorder.MinWidth = 0;
            return;
        }

        double maxWidth = 0;
        const double charWidth12 = 7.2;
        const double charWidth11 = 6.4;
        const double iconWidth = 22;
        const double chevronWidth = 12;
        const double paddingAndMargins = 56;

        foreach (var item in _searchResults)
        {
            double resultWidth = iconWidth + item.DisplayName.Length * charWidth12;
            if (resultWidth > maxWidth) maxWidth = resultWidth;
        }

        foreach (var group in _fileGroups)
        {
            double groupWidth = chevronWidth
                               + group.FileName.Length * charWidth12
                               + 8
                               + group.RelativePath.Length * charWidth11
                               + 8
                               + (group.MatchCount.ToString().Length + 9) * charWidth11;
            if (groupWidth > maxWidth) maxWidth = groupWidth;
        }

        SearchPanelBorder.MinWidth = Math.Min(maxWidth + paddingAndMargins, 560);
    }

    private void ToggleGroup(SearchFileGroup group)
    {
        group.IsExpanded = !group.IsExpanded;
        RebuildDisplayItems();
    }

    private async Task RunActiveSearchAsync()
    {
        if (!IsSearchPanelVisible)
            return;

        if (_searchMode == SearchMode.FindInFile)
        {
            _searchResults.Clear();
            _searchDisplayItems.Clear();
            UpdateFindHighlights();
            return;
        }

        if (string.IsNullOrWhiteSpace(FindText))
        {
            _searchCancellation?.Cancel();
            _searchResults.Clear();
            _searchDisplayItems.Clear();
            SearchStatusText = _searchMode == SearchMode.FileByName
                ? "Type a file name to find files."
                : "Type text to search the project.";
            return;
        }

        if (!CanShowSearchPanelForMode(_searchMode))
        {
            _searchCancellation?.Cancel();
            _searchResults.Clear();
            _searchDisplayItems.Clear();
            SearchStatusText = GetModeUnavailableMessage(_searchMode);
            return;
        }

        var mode = _searchMode;
        var folderPath = _currentFolderPath!;
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCancellation = cts;
        var token = cts.Token;

        IsSearchBusy = true;
        SearchStatusText = "Searching...";
        using var loading = BeginAppLoading(_searchMode == SearchMode.FileByName ? "Searching files" : "Searching project");
        loading.Report(0.05);

        var matchCase = IsSearchMatchCaseEnabled;
        var wholeWord = IsSearchWholeWordEnabled;
        var useRegex = IsSearchRegexEnabled;
        var includeFilter = IsProjectSearchMode ? SearchIncludeFilter : null;
        var excludeFilter = IsProjectSearchMode ? SearchExcludeFilter : null;
        var sw = Stopwatch.StartNew();
        var cacheSw = new Stopwatch();
        var scanSw = new Stopwatch();
        long cacheDoneTicks = 0, scanDoneTicks = 0;
        long rulesMs = -1, enumMs = -1;
        var scannedFiles = 0;

        List<SearchResultItem> results;
        bool truncated = false;
        try
        {
            if (mode == SearchMode.FileByName)
            {
                results = await Task.Run(() =>
                {
                    cacheSw.Restart();
                    var cache = GetOrBuildSearchCache(folderPath, includeFilter, excludeFilter);
                    cacheSw.Stop();
                    cacheDoneTicks = Stopwatch.GetTimestamp();
                    rulesMs = cache.RulesMs;
                    enumMs = cache.EnumMs;
                    scannedFiles = cache.Files.Count;
                    scanSw.Restart();
                    var found = SearchEngine.SearchFilesByName(FindText, folderPath, matchCase, useRegex, cache.Files, token,
                        progress => loading.Report(progress));
                    scanSw.Stop();
                    scanDoneTicks = Stopwatch.GetTimestamp();
                    return found;
                }, token);
            }
            else
            {
                var (projectResults, wasTruncated) = await Task.Run(() =>
                {
                    cacheSw.Restart();
                    var cache = GetOrBuildSearchCache(folderPath, includeFilter, excludeFilter);
                    cacheSw.Stop();
                    cacheDoneTicks = Stopwatch.GetTimestamp();
                    rulesMs = cache.RulesMs;
                    enumMs = cache.EnumMs;
                    scannedFiles = cache.Files.Count;
                    scanSw.Restart();
                    var found = SearchProjectForText(FindText, folderPath, matchCase, wholeWord, useRegex, cache.Files, token,
                        progress => loading.Report(progress));
                    scanSw.Stop();
                    scanDoneTicks = Stopwatch.GetTimestamp();
                    return found;
                }, token);
                results = projectResults;
                truncated = wasTruncated;
            }
        }
        catch (OperationCanceledException)
        {
            IsSearchBusy = false;
            return;
        }

        if (token.IsCancellationRequested || !IsSearchPanelVisible || _searchMode != mode)
        {
            IsSearchBusy = false;
            return;
        }

        sw.Stop();
        _searchResults.Clear();
        foreach (var item in results)
            _searchResults.Add(item);
        RebuildDisplayItems();
        SearchTraceStage($"cache built cache={cacheSw.ElapsedMilliseconds}ms rules={rulesMs}ms enum={enumMs}ms files={scannedFiles}", cacheDoneTicks);
        SearchTraceStage($"scan done scan={scanSw.ElapsedMilliseconds}ms", scanDoneTicks);
        SearchTraceStage("display built");
        AddToHistory(FindText);
        SearchStatusText = BuildSearchStatusText(results.Count, truncated, sw.Elapsed);
        var sinceOpenMs = _searchPanelOpenedTimestamp == 0
            ? -1L
            : (long)((System.Diagnostics.Stopwatch.GetTimestamp() - _searchPanelOpenedTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        StartupTrace.Interaction("search", sinceOpenMs, $"results ready count={results.Count} truncated={truncated} query={FindText}");
        IsSearchBusy = false;
    }

    private string BuildSearchStatusText(int resultCount, bool truncated = false, TimeSpan elapsed = default)
    {
        var countText = resultCount.ToString("N0");
        var text = _searchMode switch
        {
            SearchMode.FileByName => resultCount == 0
                ? "No files found."
                : resultCount == 1 ? "1 file found." : $"{countText} files found.",
            SearchMode.ProjectSearch => resultCount == 0
                ? "No matches found."
                : resultCount == 1 ? "1 match found." : $"{countText} matches found.",
            _ => string.Empty,
        };
        if (truncated)
            text += " (showing first 2,000)";
        if (elapsed.TotalMilliseconds >= 1)
            text += $" ({elapsed.TotalMilliseconds:F0}ms)";
        return text;
    }

    private (List<string> Files, SearchIgnoreRules Rules, long RulesMs, long EnumMs) GetOrBuildSearchCache(string root, string? includeFilter = null, string? excludeFilter = null)
    {
        var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (_searchFileCache is { } cached &&
            FileSystemPaths.Equals(cached.Rules.RootSnapshot, normalizedRoot) &&
            string.Equals(cached.Rules.IncludeFilterSnapshot, includeFilter ?? "", StringComparison.Ordinal) &&
            string.Equals(cached.Rules.ExcludeFilterSnapshot, excludeFilter ?? "", StringComparison.Ordinal))
        {
            return (cached.Files, cached.Rules, 0, 0);
        }

        var rulesSw = Stopwatch.StartNew();
        var rules = SearchIgnoreRules.Load(root, includeFilter, excludeFilter);
        rulesSw.Stop();
        rules.RootSnapshot = normalizedRoot;
        rules.IncludeFilterSnapshot = includeFilter ?? "";
        rules.ExcludeFilterSnapshot = excludeFilter ?? "";
        var files = new List<string>();
        var enumSw = Stopwatch.StartNew();
        SearchEngine.EnumerateProjectFiles(root, files, rules);
        enumSw.Stop();
        _searchFileCache = (files, rules);
        return (files, rules, rulesSw.ElapsedMilliseconds, enumSw.ElapsedMilliseconds);
    }

    private void SearchTraceStage(string stage, long atTimestamp = 0)
    {
        var sinceOpenMs = _searchPanelOpenedTimestamp == 0
            ? -1L
            : (long)(((atTimestamp > 0 ? atTimestamp : System.Diagnostics.Stopwatch.GetTimestamp()) - _searchPanelOpenedTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        StartupTrace.Interaction("search", sinceOpenMs, stage);
    }

    private static (List<SearchResultItem> Results, bool Truncated) SearchProjectForText(string query, string root, bool matchCase, bool wholeWord, bool useRegex, List<string> files, CancellationToken token, Action<double>? reportProgress = null)
    {
        const int maxResults = 2000;
        const long maxFileBytes = 1_500_000;
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        Regex? regex = null;
        if (useRegex)
        {
            try
            {
                var options = matchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
                regex = new Regex(query, options | RegexOptions.Compiled, TimeSpan.FromSeconds(2));
            }
            catch
            {
                return (new List<SearchResultItem>(), false);
            }
        }

        var results = new List<SearchResultItem>();
        var truncated = false;
        Span<byte> sample = stackalloc byte[8192];
        for (var fileIndex = 0; fileIndex < files.Count; fileIndex++)
        {
            token.ThrowIfCancellationRequested();
            if (fileIndex % 16 == 0)
                reportProgress?.Invoke((double)fileIndex / Math.Max(1, files.Count));
            var file = files[fileIndex];
            if (IsImagePreviewFile(file)) continue;

            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);
                var length = stream.Length;
                if (length > maxFileBytes) continue;
                if (length == 0) continue;

                var sampleRead = stream.Read(sample);
                var binary = false;
                for (var i = 0; i < sampleRead; i++)
                {
                    if (sample[i] != 0x00) continue;
                    binary = true;
                    break;
                }
                if (binary) continue;
                stream.Position = 0;

                var lineNumber = 0;
                using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                while (reader.ReadLine() is { } line)
                {
                    lineNumber++;
                    if (line.Length > 5000) continue;

                    bool matched;
                    List<int>? matchIndices = null;
                    if (regex is not null)
                    {
                        Match m;
                        try { m = regex.Match(line); }
                        catch (RegexMatchTimeoutException) { continue; }
                        matched = m.Success;
                        if (matched)
                        {
                            matchIndices = new List<int>();
                            foreach (Group g in m.Groups)
                                foreach (Capture c in g.Captures)
                                    for (var i = 0; i < c.Length; i++)
                                        matchIndices.Add(c.Index + i);
                        }
                    }
                    else
                    {
                        matched = line.Contains(query, comparison);
                        if (matched && wholeWord && !SearchEngine.LineContainsWholeWord(line, query, comparison))
                            matched = false;
                    }

                    if (!matched) continue;

                    results.Add(new SearchResultItem
                    {
                        Path = file,
                        DisplayName = Path.GetFileName(file),
                        RelativePath = SearchEngine.GetRelativePathOrName(root, file),
                        LineNumber = lineNumber,
                        PreviewText = $"{lineNumber}: {SearchEngine.TrimSearchPreview(line)}",
                        Icon = FileTreeItem.GetFileIcon(file),
                        MatchedPreviewIndices = matchIndices is not null ? matchIndices.ToArray() : System.Array.Empty<int>(),
                    });
                    if (results.Count >= maxResults)
                    {
                        truncated = true;
                        return (results, truncated);
                    }
                }
            }
            catch
            {
            }
        }
        reportProgress?.Invoke(1);
        return (results, truncated);
    }

    private void FindNextButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.find-next");
        FindInEditor(forward: true);
    }

    private void FindPrevButton_OnClick(object? sender, RoutedEventArgs e)
    {
        RecordPassiveAction("cmd.find-previous");
        FindInEditor(forward: false);
    }

    private async void ReplaceCurrentMatch()
    {
        if (!IsFindInFileSearchMode || string.IsNullOrEmpty(FindText) || EditorTextBox?.Document is null)
            return;

        var document = EditorTextBox.Document;
        var requestEditor = EditorTextBox;
        var requestPane = _activeEditorPane;
        var requestTab = requestPane.ActiveTab;
        var revision = EditorSession.Revision;
        var documentVersion = document.Version;
        var caretOffset = EditorTextBox.TextArea.Caret.Offset;
        var query = FindText;
        var comparison = IsSearchMatchCaseEnabled ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var wholeWord = IsSearchWholeWordEnabled;
        var replacement = ReplaceText ?? string.Empty;
        var regex = BuildFindRegex();
        if (_findRegexInvalid)
        {
            SearchStatusText = "Invalid regular expression.";
            return;
        }
        (int Offset, int Length) match;
        try
        {
            var snapshot = EditorTextSnapshotStore.GetSnapshot(document);
            if (regex is null)
                match = await EditorBackgroundWork.RunAsync(_ => SearchEngine.FindNextMatch(snapshot.Source, query, Math.Max(0, caretOffset - 1), true, comparison, wholeWord, null), CancellationToken.None).ConfigureAwait(false);
            else
            {
                var text = await snapshot.GetTextAsync(EditorSession.RevisionCancellationToken).ConfigureAwait(false);
                match = await EditorBackgroundWork.RunAsync(_ => SearchEngine.FindNextMatch(text, query, Math.Max(0, caretOffset - 1), true, comparison, wholeWord, regex), CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (RegexMatchTimeoutException ex)
        {
            KodoDiagnostics.LogDebug("Replace current match stopped: the search pattern took too long to evaluate.", ex);
            await Dispatcher.UIThread.InvokeAsync(() => SearchStatusText = "That pattern is too expensive to search with - try a simpler one.");
            return;
        }
        if (match.Offset < 0)
            return;

        var applied = false;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!ReferenceEquals(_activeEditorPane, requestPane) || !ReferenceEquals(EditorTextBox, requestEditor) ||
                !ReferenceEquals(requestPane.ActiveTab, requestTab) || !ReferenceEquals(requestEditor.Document, document) ||
                !ReferenceEquals(document.Version, documentVersion) || EditorSession.Revision != revision ||
                requestEditor.TextArea.Caret.Offset != caretOffset || !string.Equals(FindText, query, StringComparison.Ordinal)) return;
            try
            {
                document.Replace(match.Offset, match.Length, replacement);
                applied = true;
            }
            catch (ArgumentException ex) when (ex.Message.Contains("visual line", StringComparison.OrdinalIgnoreCase))
            {
                KodoDiagnostics.LogDebug("Search: Visual line race suppressed", ex);
                Dispatcher.UIThread.Post(() =>
                {
                    var replaced = false;
                    try
                    {
                        if (ReferenceEquals(_activeEditorPane, requestPane) && ReferenceEquals(EditorTextBox, requestEditor) &&
                            ReferenceEquals(requestPane.ActiveTab, requestTab) && ReferenceEquals(requestEditor.Document, document) &&
                            ReferenceEquals(document.Version, documentVersion) && EditorSession.Revision == revision &&
                            requestEditor.TextArea.Caret.Offset == caretOffset && string.Equals(FindText, query, StringComparison.Ordinal))
                        {
                            document.Replace(match.Offset, match.Length, replacement);
                            replaced = true;
                        }
                    }
                    catch { }
                    if (replaced) FindInEditor(forward: true);
                }, Avalonia.Threading.DispatcherPriority.Background);
            }
        });
        if (applied)
        {
            RecordSearchQueryAssociation();
            FindInEditor(forward: true);
        }
    }

    private void EditorFindAllOccurrencesMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (EditorTextBox?.TextArea?.Selection is not { IsEmpty: false } sel) return;
        var selectedText = sel.GetText();
        if (string.IsNullOrEmpty(selectedText)) return;

        FindText = selectedText;
        OpenSearchPanel(SearchMode.FindInFile);
    }

    private async void FindInEditor(bool forward)
    {
        if (string.IsNullOrEmpty(FindText) || EditorTextBox?.Document is null) return;
        CancelSearchOperation(_findNavigationCancellation);
        var requestPane = _activeEditorPane;
        var requestEditor = EditorTextBox;
        var requestTab = requestPane.ActiveTab;
        var document = requestEditor.Document;
        var documentVersion = document.Version;
        var revision = EditorSession.Revision;
        var caretOffset = requestEditor.TextArea.Caret.Offset;
        var query = FindText;
        var comparison = IsSearchMatchCaseEnabled ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var wholeWord = IsSearchWholeWordEnabled;
        var regex = BuildFindRegex();
        if (_findRegexInvalid)
        {
            SearchStatusText = "Invalid regular expression.";
            return;
        }
        var cancellation = _findNavigationCancellation = CancellationTokenSource.CreateLinkedTokenSource(EditorSession.RevisionCancellationToken);
        var snapshot = EditorTextSnapshotStore.GetSnapshot(document);
        (int Offset, int Length) match = (-1, 0);
        try
        {
            var regexText = regex is null ? null : await snapshot.GetTextAsync(cancellation.Token).ConfigureAwait(false);
            match = await EditorBackgroundWork.RunAsync(_ =>
            {
                var searchSource = regexText;
                (int Offset, int Length) Find(int start, bool isForward) => searchSource is null
                    ? SearchEngine.FindNextMatch(snapshot.Source, query, start, isForward, comparison, wholeWord, null, cancellation.Token)
                    : SearchEngine.FindNextMatch(searchSource, query, start, isForward, comparison, wholeWord, regex, cancellation.Token);
                if (forward)
                {
                    var found = Find(caretOffset + 1, true);
                    return found.Offset < 0
                        ? Find(0, true)
                        : found;
                }
                var previous = Find(Math.Max(0, caretOffset - 1), false);
                return previous.Offset < 0
                    ? Find(snapshot.Source.TextLength - 1, false)
                    : previous;
            }, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_findNavigationCancellation, cancellation)) _findNavigationCancellation = null;
            cancellation.Dispose();
            return;
        }
        catch (RegexMatchTimeoutException ex)
        {
            KodoDiagnostics.LogDebug("Find in editor stopped: the search pattern took too long to evaluate.", ex);
            await Dispatcher.UIThread.InvokeAsync(() => SearchStatusText = "That pattern is too expensive to search with - try a simpler one.");
            if (ReferenceEquals(_findNavigationCancellation, cancellation)) _findNavigationCancellation = null;
            cancellation.Dispose();
            return;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Find in editor failed.", ex);
            if (ReferenceEquals(_findNavigationCancellation, cancellation)) _findNavigationCancellation = null;
            cancellation.Dispose();
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (cancellation.IsCancellationRequested || !ReferenceEquals(_findNavigationCancellation, cancellation) ||
                !ReferenceEquals(_activeEditorPane, requestPane) || !ReferenceEquals(EditorTextBox, requestEditor) ||
                !ReferenceEquals(requestPane.ActiveTab, requestTab) || !ReferenceEquals(requestEditor.Document, document) ||
                !ReferenceEquals(document.Version, documentVersion) || EditorSession.Revision != revision ||
                requestEditor.TextArea.Caret.Offset != caretOffset || !string.Equals(FindText, query, StringComparison.Ordinal)) return;
            if (match.Offset < 0) return;
            requestEditor.TextArea.Caret.Offset = match.Offset;
            requestEditor.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(requestEditor.TextArea, match.Offset, match.Offset + match.Length);
            requestEditor.ScrollToLine(requestEditor.Document.GetLineByOffset(match.Offset).LineNumber);
            if (_findMatchOffsets.Count > 0)
            {
                _currentFindMatchIndex = _findMatchOffsets.BinarySearch(match.Offset);
                if (_currentFindMatchIndex < 0)
                    _currentFindMatchIndex = ~_currentFindMatchIndex - 1;
                if (_currentFindMatchIndex < 0)
                    _currentFindMatchIndex = _findMatchOffsets.Count - 1;
                UpdateFindStatusText();
            }
        });
        if (ReferenceEquals(_findNavigationCancellation, cancellation)) _findNavigationCancellation = null;
        cancellation.Dispose();
    }

    private CancellationTokenSource? _findHighlightCancellation;
    private CancellationTokenSource? _findNavigationCancellation;

    private static void CancelSearchOperation(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void UpdateFindHighlights()
    {
        CancelSearchOperation(_findHighlightCancellation);
        _findHighlightCancellation = null;
        if (EditorTextBox?.Document is not { } document) return;

        var requestPane = _activeEditorPane;
        var requestEditor = EditorTextBox;
        var requestTab = requestPane.ActiveTab;
        var documentVersion = document.Version;

        var query = FindText;
        var mode = IsFindInFileSearchMode;
        var regex = BuildFindRegex();
        if (_findRegexInvalid)
        {
            ClearFindHighlightState("Invalid regular expression.");
            return;
        }
        if (!mode || string.IsNullOrEmpty(query))
        {
            ClearFindHighlightState(string.Empty);
            return;
        }

        var comparison = IsSearchMatchCaseEnabled ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var wholeWord = IsSearchWholeWordEnabled;
        var revision = EditorSession.Revision;
        var snapshot = EditorTextSnapshotStore.GetSnapshot(document);
        var cancellation = _findHighlightCancellation = CancellationTokenSource.CreateLinkedTokenSource(EditorSession.RevisionCancellationToken);
        _ = ApplyFindHighlightsAsync(requestPane, requestEditor, requestTab, document, documentVersion,
            snapshot, revision, query, comparison, wholeWord, regex, cancellation);
    }

    private void ClearFindHighlightState(string status)
    {
        _findHighlightRenderer.Clear();
        _findMatchOffsets.Clear();
        _currentFindMatchIndex = -1;
        SearchStatusText = status;
        EditorTextBox?.TextArea?.TextView?.InvalidateLayer(KnownLayer.Background);
        var otherEditor = ReferenceEquals(EditorTextBox, SecondaryEditorTextBox)
            ? PrimaryEditorTextBox
            : SecondaryEditorTextBox;
        if (otherEditor is not null && EditorTextBox?.Document is { } document && ReferenceEquals(otherEditor.Document, document))
        {
            (ReferenceEquals(otherEditor, SecondaryEditorTextBox)
                ? _secondaryFindHighlightRenderer
                : _primaryFindHighlightRenderer).Clear();
            otherEditor?.TextArea?.TextView?.InvalidateLayer(KnownLayer.Background);
        }
    }

    private async Task ApplyFindHighlightsAsync(
        EditorPaneState requestPane,
        AvaloniaEdit.TextEditor requestEditor,
        EditorTab? requestTab,
        AvaloniaEdit.Document.TextDocument document,
        AvaloniaEdit.Document.ITextSourceVersion documentVersion,
        EditorTextSnapshot snapshot,
        long revision,
        string query,
        StringComparison comparison,
        bool wholeWord,
        Regex? regex,
        CancellationTokenSource cancellation)
    {
        (List<(int Offset, int Length)> Matches, List<int> Offsets) result;
        try
        {
            if (regex is null)
                result = await EditorBackgroundWork.RunAsync(_ => BuildFindHighlightResults(
                    SearchEngine.EnumerateFindMatches(snapshot.Source, query, comparison, wholeWord, null, cancellation.Token), cancellation.Token), cancellation.Token).ConfigureAwait(false);
            else
            {
                var text = await snapshot.GetTextAsync(cancellation.Token).ConfigureAwait(false);
                result = await EditorBackgroundWork.RunAsync(_ => BuildFindHighlightResults(
                    SearchEngine.EnumerateFindMatches(text, query, comparison, wholeWord, regex, cancellation.Token), cancellation.Token), cancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_findHighlightCancellation, cancellation)) _findHighlightCancellation = null;
            cancellation.Dispose();
            return;
        }
        catch (RegexMatchTimeoutException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ReferenceEquals(_findHighlightCancellation, cancellation) && FindText == query &&
                    ReferenceEquals(_activeEditorPane, requestPane) && ReferenceEquals(EditorTextBox, requestEditor) &&
                    ReferenceEquals(requestPane.ActiveTab, requestTab) && ReferenceEquals(requestEditor.Document, document) &&
                    ReferenceEquals(document.Version, documentVersion) && EditorSession.Revision == revision)
                    ClearFindHighlightState("That pattern is too expensive to search with - try a simpler one.");
            });
            if (ReferenceEquals(_findHighlightCancellation, cancellation)) _findHighlightCancellation = null;
            cancellation.Dispose();
            return;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Find highlight calculation failed.", ex);
            if (ReferenceEquals(_findHighlightCancellation, cancellation)) _findHighlightCancellation = null;
            cancellation.Dispose();
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (cancellation.IsCancellationRequested || !ReferenceEquals(_findHighlightCancellation, cancellation) ||
                !ReferenceEquals(_activeEditorPane, requestPane) || !ReferenceEquals(EditorTextBox, requestEditor) ||
                !ReferenceEquals(requestPane.ActiveTab, requestTab) || !ReferenceEquals(requestEditor.Document, document) ||
                !ReferenceEquals(document.Version, documentVersion) || EditorSession.Revision != revision ||
                !IsFindInFileSearchMode || !string.Equals(FindText, query, StringComparison.Ordinal)) return;

            var primaryRenderer = ReferenceEquals(requestEditor, SecondaryEditorTextBox)
                ? _secondaryFindHighlightRenderer
                : _primaryFindHighlightRenderer;
            primaryRenderer.Clear();
            _findMatchOffsets = result.Offsets;
            primaryRenderer.SetMatches(result.Matches);
            _currentFindMatchIndex = _findMatchOffsets.Count == 0
                ? -1
                : _findMatchOffsets.BinarySearch(requestEditor.TextArea.Caret.Offset);
            if (_currentFindMatchIndex < 0 && _findMatchOffsets.Count > 0)
                _currentFindMatchIndex = Math.Max(0, ~_currentFindMatchIndex - 1);
            UpdateFindStatusText();
            requestEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            var otherEditor = ReferenceEquals(requestEditor, SecondaryEditorTextBox)
                ? PrimaryEditorTextBox
                : SecondaryEditorTextBox;
            if (otherEditor is not null && ReferenceEquals(otherEditor.Document, document))
            {
                var otherRenderer = ReferenceEquals(otherEditor, SecondaryEditorTextBox)
                    ? _secondaryFindHighlightRenderer
                    : _primaryFindHighlightRenderer;
                otherRenderer.SetMatches(result.Matches);
                otherEditor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            }
            _findHighlightCancellation = null;
        });
        if (ReferenceEquals(_findHighlightCancellation, cancellation))
            _findHighlightCancellation = null;
        cancellation.Dispose();
    }

    private static (List<(int Offset, int Length)> Matches, List<int> Offsets) BuildFindHighlightResults(
        IEnumerable<(int Offset, int Length)> sourceMatches,
        CancellationToken cancellationToken)
    {
        var matches = sourceMatches as List<(int Offset, int Length)> ?? sourceMatches.ToList();
        var offsets = new List<int>(matches.Count);
        for (var index = 0; index < matches.Count; index++)
        {
            if ((index & 0x3fff) == 0) cancellationToken.ThrowIfCancellationRequested();
            offsets.Add(matches[index].Offset);
        }
        return (matches, offsets);
    }

    private Regex? _cachedFindRegex;
    private string _cachedFindText = "";
    private bool _cachedFindMatchCase;
    private bool _cachedFindRegexEnabled;
    private bool _cachedFindWholeWord;
    private bool _findRegexInvalid;

    private Regex? BuildFindRegex()
    {
        if (!IsSearchRegexEnabled || string.IsNullOrEmpty(FindText))
        {
            _findRegexInvalid = false;
            return null;
        }
        if (_cachedFindText == FindText && _cachedFindMatchCase == IsSearchMatchCaseEnabled && _cachedFindRegexEnabled == IsSearchRegexEnabled && _cachedFindWholeWord == IsSearchWholeWordEnabled)
        {
            _findRegexInvalid = _cachedFindRegex is null;
            return _cachedFindRegex;
        }
        _cachedFindText = FindText;
        _cachedFindMatchCase = IsSearchMatchCaseEnabled;
        _cachedFindRegexEnabled = IsSearchRegexEnabled;
        _cachedFindWholeWord = IsSearchWholeWordEnabled;
        try
        {
            var options = IsSearchMatchCaseEnabled ? RegexOptions.None : RegexOptions.IgnoreCase;
            var regex = new Regex(FindText, options | RegexOptions.Compiled, TimeSpan.FromSeconds(2));
            _cachedFindRegex = regex;
            _findRegexInvalid = false;
            return regex;
        }
        catch
        {
            _cachedFindRegex = null;
            _findRegexInvalid = true;
            return null;
        }
    }

    private void UpdateFindStatusText()
    {
        if (!IsFindInFileSearchMode) return;
        var total = _findMatchOffsets.Count;
        if (total == 0)
            SearchStatusText = string.IsNullOrEmpty(FindText) ? string.Empty : "No matches.";
        else
            SearchStatusText = $"{_currentFindMatchIndex + 1} of {total}";
    }

    private async void BookmarkAllSearchResultsMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsFolderOpen || string.IsNullOrWhiteSpace(_currentFolderPath))
        {
            ShowStatusBarMessage("Open a folder to bookmark search results.");
            return;
        }

        var groups = _searchResults
            .Where(result => !string.IsNullOrWhiteSpace(result.Path) && result.LineNumber > 0)
            .GroupBy(result => result.Path, FileSystemPaths.Comparer)
            .ToList();
        if (groups.Count == 0)
        {
            ShowStatusBarMessage("There are no search results to bookmark.");
            return;
        }

        var added = 0;
        foreach (var group in groups)
        {
            var relative = BookmarkService.TryMakeRelativePath(group.Key, _currentFolderPath);
            if (relative is null) continue;

            string[] lines;
            try
            {
                if (!File.Exists(group.Key) || new FileInfo(group.Key).Length > MaxFileSizeForFullLoad) continue;
                lines = await File.ReadAllLinesAsync(group.Key);
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug($"Search results could not be read for bookmarks: '{group.Key}'", ex);
                continue;
            }

            foreach (var line in group.Select(result => result.LineNumber).Distinct().OrderBy(number => number))
            {
                if (line < 1 || line > lines.Length) continue;
                if (BookmarkService.ToggleBookmark(relative, line, lines[line - 1])) added++;
            }
        }

        InvalidateBookmarkMargins();
        RefreshBookmarksList();
        ShowStatusBarMessage(added == 0
            ? "Search results were already bookmarked."
            : $"Added {added} bookmark{(added == 1 ? string.Empty : "s")} from search results.");
    }
}
