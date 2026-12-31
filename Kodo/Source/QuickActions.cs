// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kodo.Insight;
using Kodo.Models;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{
    private bool _isQuickActionsEnabled = true;
    private bool _isQuickActionsLearningEnabled = true;
    private bool _isPaletteLearningEnabled = true;
    private bool _isInsightSkipAnalysisPeriod;
    private InsightUserIntelligence? _userInsight;
    private InsightUserIntelligence UserInsight
    {
        get
        {
            if (_userInsight is not null) return _userInsight;
            var loaded = InsightUserIntelligence.Load(KodoPaths.SettingsWritePath("quick-actions-learning.json"));
            loaded.IsQuickActionsLearningEnabled = _isQuickActionsLearningEnabled;
            loaded.IsPaletteLearningEnabled = _isPaletteLearningEnabled;
            loaded.IsLearningEnabled = _isInsightLearningEnabled;
            loaded.SkipAnalysisPeriod = SafeModeSession.Policy.AllowPersonalization && _isInsightSkipAnalysisPeriod;
            _userInsight = loaded;
            return loaded;
        }
    }
    private readonly DispatcherTimer _insightSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
    public ObservableCollection<QuickActionItem> QuickActions { get; } = new();
    private readonly Dictionary<string, DiscoveredQuickAction> _discoveredQuickActions = new(StringComparer.Ordinal);
    private List<PaletteCommand>? _quickActionCommandSource;
    private readonly QuickActionObservationPool _observedQuickActions = new();
    private readonly QuickActionObservationLog _quickActionObservations = new();
    private static readonly TimeSpan PendingShortcutActionLifetime = TimeSpan.FromSeconds(30);
    private readonly PendingShortcutActionTracker _pendingShortcutActions = new(PendingShortcutActionLifetime);
    private int _suppressPassiveLearning;
    public bool IsQuickActionsEnabled
    {
        get => _isQuickActionsEnabled;
        set
        {
            if (_isQuickActionsEnabled == value) return;
            _isQuickActionsEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasQuickActions));
            SaveSettings();
            RefreshQuickActions();
        }
    }

    public bool HasQuickActions => IsQuickActionsEnabled && QuickActions.Count > 0;
    public bool IsQuickActionsLearningEnabled
    {
        get => _isQuickActionsLearningEnabled;
        set
        {
            if (value && !SafeModeSession.Policy.AllowPersonalization)
            {
                ShowStatusBarMessage(RegionalSpelling.Apply("Personalization is paused in Safe Mode. Restart Kodo normally to use it."));
                return;
            }
            if (_isQuickActionsLearningEnabled == value) return;
            _isQuickActionsLearningEnabled = value;
            if (_userInsight is not null) _userInsight.IsQuickActionsLearningEnabled = value;
            OnPropertyChanged();
            SaveSettings();
            RefreshQuickActions();
            RefreshInsightDashboard();
            RefreshQuickAccessHintsAfterSettingsChange();
            ShowStatusBarMessage(RegionalSpelling.Apply(value ? "Quick Actions personalization enabled." : "Quick Actions personalization disabled."));
        }
    }

    public bool IsPaletteLearningEnabled
    {
        get => _isPaletteLearningEnabled;
        set
        {
            if (value && !SafeModeSession.Policy.AllowPersonalization)
            {
                ShowStatusBarMessage(RegionalSpelling.Apply("Personalization is paused in Safe Mode. Restart Kodo normally to use it."));
                return;
            }
            if (_isPaletteLearningEnabled == value) return;
            _isPaletteLearningEnabled = value;
            if (_userInsight is not null) _userInsight.IsPaletteLearningEnabled = value;
            OnPropertyChanged();
            SaveSettings();
            RefreshOpenCommandPaletteRanking();
            RefreshInsightDashboard();
            RefreshQuickAccessHintsAfterSettingsChange();
            ShowStatusBarMessage(RegionalSpelling.Apply(value ? "Command Palette personalization enabled." : "Command Palette personalization disabled."));
        }
    }

    public bool IsInsightSkipAnalysisPeriod
    {
        get => _isInsightSkipAnalysisPeriod;
        set
        {
            if (value && !SafeModeSession.Policy.AllowPersonalization)
            {
                ShowStatusBarMessage(RegionalSpelling.Apply("Personalization is paused in Safe Mode. Restart Kodo normally to use it."));
                return;
            }
            if (_isInsightSkipAnalysisPeriod == value) return;
            _isInsightSkipAnalysisPeriod = value;
            if (_userInsight is not null) _userInsight.SkipAnalysisPeriod = value && SafeModeSession.Policy.AllowPersonalization;
            OnPropertyChanged();
            SaveSettings();
            RefreshQuickActions();
            RefreshOpenCommandPaletteRanking();
            RefreshInsightDashboard();
            RefreshQuickAccessHintsAfterSettingsChange();
            ShowStatusBarMessage(value
                ? "Insight Analysis Period skipped. Results appear immediately."
                : "Insight Analysis Period restored.");
        }
    }

    public bool IsQuickAccessHintsEnabled
    {
        get => _isQuickAccessHintsEnabled;
        set
        {
            if (_isQuickAccessHintsEnabled == value) return;
            _isQuickAccessHintsEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(InsightHintsStatusText));
            OnPropertyChanged(nameof(InsightHintsStatusDetail));
            SaveSettings();
            RefreshQuickAccessHintsAfterSettingsChange();
            ShowStatusBarMessage(value ? "Quick Access Hints enabled." : "Quick Access Hints disabled.");
        }
    }

    public bool HasQuickAccessHintData => UserInsight.HasHintData;

    private async void ResetQuickAccessHintHistoryButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!await ShowConfirmationDialogAsync("Reset Quick Access Hint History", "Kodo will forget which Quick Access Hints it showed, learned and skipped.", "Reset", "Cancel", isDestructive: true)) return;
        UserInsight.ResetHintStates();
        _insightSaveTimer.Stop();
        OnPropertyChanged(nameof(HasQuickAccessHintData));
        RefreshQuickAccessHintsAfterSettingsChange();
        RefreshInsightDashboard();
        SetInsightOperationStatus("Quick Access Hint history reset.");
        ShowStatusBarMessage("Quick Access Hint history reset.");
        await SaveInsightAsync();
    }

    public bool HasQuickActionLearningData => _userInsight?.HasQuickActionLearningData == true;

    public bool HasPaletteLearningData => _userInsight?.HasPaletteLearningData == true;

    private void InitializeInsightLearning()
    {
        var personalizationEnabled = SafeModeSession.Policy.AllowPersonalization;
        if (!personalizationEnabled)
        {
            SafeModeSession.LogSkipped("personalization", RegionalSpelling.Apply("Insight learning and personalization are paused in Safe Mode."));
            _insightSaveTimer.Tick += InsightSaveTimer_OnTick;
            RefreshInsightBackupState();
            return;
        }
        if (UserInsight.LoadFailed)
            KodoDiagnostics.LogDebug("Insight learning data could not be read; using defaults.");
        KodoDiagnostics.LogDebug($"Insight learning loaded: file={UserInsight.FilePath} quickActions={UserInsight.HasQuickActionLearningData} palette={UserInsight.HasPaletteLearningData} queries={UserInsight.HasQueryAssociationData}");
        _insightSaveTimer.Tick += InsightSaveTimer_OnTick;
        RefreshInsightBackupState();
    }

    private void InsightSaveTimer_OnTick(object? sender, EventArgs e)
    {
        _insightSaveTimer.Stop();
        _ = SaveInsightAsync();
    }

    private async Task SaveInsightAsync()
    {
        try { await Task.Run(UserInsight.Save); }
        catch (Exception ex) { KodoDiagnostics.LogWarning("Insight learning data could not be saved.", ex); }
    }

    private void ScheduleInsightSave()
    {
        _quickAccessInsightSnapshot = null;
        if (SafeModeSession.IsActive)
            return;
        _insightSaveTimer.Stop();
        _insightSaveTimer.Start();
    }

    private void RefreshOpenCommandPaletteRanking()
    {
        if (_commandPaletteOverlay is not { IsVisible: true }) return;
        _commandPaletteCommands = BuildCommandPaletteCommands();
        RefreshCommandPaletteResults();
    }

    private double GetPaletteCommandAdjustment(string commandId) =>
        UserInsight.GetPaletteCommandAdjustment(commandId, DateTime.UtcNow);

    private void RecordPaletteCommandSelection(string commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId) || QuickActionIdentity.IsSettingsChangeCommand(commandId)) return;
        UserInsight.RecordPaletteCommandSelection(commandId, DateTime.UtcNow);
        OnPropertyChanged(nameof(HasPaletteLearningData));
        if (IsInsightPageVisible) RefreshInsightDashboard();
        ScheduleInsightSave();
    }

    private void RecordPaletteQuerySelection(string? query, string commandId)
    {
        if (QuickActionIdentity.IsSettingsChangeCommand(commandId)) return;
        if (!UserInsight.RecordPaletteQuerySelection(query, commandId, DateTime.UtcNow)) return;
        OnPropertyChanged(nameof(HasPaletteLearningData));
        if (IsInsightPageVisible) RefreshInsightDashboard();
        ScheduleInsightSave();
    }

    private void RecordPaletteQueryChoice(string? query, string commandId, IEnumerable<string>? alternativeCommandIds)
    {
        if (QuickActionIdentity.IsSettingsChangeCommand(commandId)) return;
        var now = DateTime.UtcNow;
        if (UserInsight.RecordPaletteQueryChoice(query, commandId, alternativeCommandIds, now))
        {
            OnPropertyChanged(nameof(HasPaletteLearningData));
            if (IsInsightPageVisible) RefreshInsightDashboard();
        }
        ScheduleInsightSave();
    }

    private async void ResetQuickActionLearningButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!await ShowConfirmationDialogAsync("Reset Quick Actions learning", "Quick Actions will return to their default order. Command Palette learning is kept.", "Reset", "Cancel", isDestructive: true)) return;
        UserInsight.ResetQuickActionLearning();
        RestartInsightAnalysisAfterClear();
        _insightSaveTimer.Stop();
        OnPropertyChanged(nameof(HasQuickActionLearningData));
        RefreshQuickActions();
        RefreshInsightDashboard();
        RefreshQuickAccessHintsAfterSettingsChange();
        SetInsightOperationStatus("Quick Actions learning reset.");
        ShowStatusBarMessage("Quick Actions learning reset.");
        await SaveInsightAsync();
    }

    private async void ResetPaletteLearningButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!await ShowConfirmationDialogAsync("Reset Command Palette learning", "Command Palette results will return to their default order. Quick Actions learning is kept.", "Reset", "Cancel", isDestructive: true)) return;
        UserInsight.ResetPaletteLearning();
        RestartInsightAnalysisAfterClear();
        _insightSaveTimer.Stop();
        OnPropertyChanged(nameof(HasPaletteLearningData));
        RefreshOpenCommandPaletteRanking();
        RefreshInsightDashboard();
        RefreshQuickAccessHintsAfterSettingsChange();
        SetInsightOperationStatus("Command Palette learning reset.");
        ShowStatusBarMessage("Command Palette learning reset.");
        await SaveInsightAsync();
    }

    private void RecordQuickActionSelection(string actionId, QuickActionItem? selected = null)
    {
        selected ??= QuickActions.FirstOrDefault(action => action.Id == actionId);
        if (selected is null || !IsQuickActionsLearningEnabled) return;
        var alternatives = QuickActions
            .Where(action => !string.Equals(action.Id, selected.Id, StringComparison.Ordinal) ||
                             !string.Equals(action.ContextKey, selected.ContextKey, StringComparison.Ordinal))
            .ToList();
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsQuickActionsLearningEnabled) return;
            UserInsight.RecordQuickActionSelection(selected, alternatives, DateTime.UtcNow);
            OnPropertyChanged(nameof(HasQuickActionLearningData));
            if (IsInsightPageVisible) RefreshInsightDashboard();
            ScheduleInsightSave();
            RefreshQuickActions();
        });
    }

    private void MainWindow_OnQuickActionsFocusChanged(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused &&
            this.FindControl<StackPanel>("ActivityBarPanel") is { } activityBar &&
            focused.GetSelfAndVisualAncestors().Any(visual => ReferenceEquals(visual, activityBar)))
            return;
        RefreshQuickActions();
        RefreshQuickAccessIdlePlaceholder();
    }

    private bool IsQuickActionsEditorFocused()
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual focused || EditorTextBox is null)
            return false;
        return focused.GetSelfAndVisualAncestors().Any(visual =>
            ReferenceEquals(visual, EditorTextBox) || ReferenceEquals(visual, EditorTextBox.TextArea));
    }

    private string CurrentInsightFocus() =>
        InsightSuggestionEngine.ResolveFocus(
            IsHomePageVisible,
            IsAtlasPageVisible,
            IsQuickAccessTerminalFocused(),
            IsSearchPanelActive,
            IsGitSourceControlPanelOpen,
            IsEditorPageVisible && IsTextEditorVisible);

    private async void OpenQuickActions()
    {
        if (!IsQuickActionsEnabled) return;
        RefreshQuickActions();
        if (QuickActions.Count > 0) await ExecuteQuickAction(QuickActions[0].Id);
    }

    private void RefreshQuickActions()
    {
        if (!IsQuickActionsEnabled)
        {
            _observedQuickActions.Clear();
            if (QuickActions.Count == 0) return;
            QuickActions.Clear();
            OnPropertyChanged(nameof(HasQuickActions));
            return;
        }

        var actions = new List<QuickActionItem>();
        var hasDocument = IsQuickActionsEditorFocused() && IsTextEditorVisible && EditorTextBox?.Document is not null;
        var word = hasDocument ? GetLanguageWordAtCaret() : null;
        var wordMasked = hasDocument && !string.IsNullOrWhiteSpace(word) && IsQuickActionCaretWordMasked();
        var usableWord = QuickActionIdentity.IsUsableSymbolWord(word, wordMasked, CurrentLanguageExtension?.Keywords);
        var rules = CurrentLanguageExtension?.LangRules;
        var extension = hasDocument ? Path.GetExtension(_currentFilePath ?? string.Empty).ToLowerInvariant() : string.Empty;
        var focus = CurrentInsightFocus();
        var dirtyCount = CountDirtyTabs();
        var selection = hasDocument && EditorTextBox?.TextArea?.Selection is { IsEmpty: false };
        var isDiffPreview = IsDiffPreviewFile(_currentFilePath);
        var editorReadOnly = EditorTextBox?.IsReadOnly == true;
        var diagnostic = hasDocument && !isDiffPreview && !editorReadOnly && GetDiagnosticAtCaret() is not null;
        var hasProblems = hasDocument && !isDiffPreview && !editorReadOnly && (_errorHighlightRenderer.Spans.Count > 0 || _deadCodeHighlightRenderer.Spans.Count > 0);
        var hasCodeActions = hasDocument && !editorReadOnly && (rules?.HasCodeActionProvider == true || HasQuickActionLspCapability("textDocument/codeAction"));
        var document = hasDocument ? EditorTextBox!.Document : null;
        string Context(string category) => QuickActionContext.Key(
            category,
            category == "project" ? null : extension,
            focus,
            IsFolderOpen,
            IsTerminalSupported);

        void AddQuickAction(List<QuickActionItem> target, string id, string title, string icon, string contextKey, double baseRelevance)
        {
            var category = QuickActionContext.TryParse(contextKey, out var contextInfo) ? contextInfo.Category : contextKey;
            var fileType = string.IsNullOrWhiteSpace(extension) ? "unknown" : extension;
            var reason = category switch
            {
                "diagnostic" => diagnostic ? "the caret is on a problem" : "problems were found in this file",
                "selection" => "text is selected",
                "symbol" => string.IsNullOrWhiteSpace(word) ? "a document is open" : "the caret is on a symbol",
                "project" => "a project is open",
                _ => fileType == "unknown" ? "a document is open" : $"suggested for {fileType.TrimStart('.')} files",
            };
            target.Add(new QuickActionItem
            {
                Id = id,
                Title = title,
                Icon = icon,
                ContextKey = contextKey,
                BaseRelevance = baseRelevance,
                Reason = $"suggested because {reason}",
                LearningFeatures =
                [
                    $"category:{category}",
                    $"file:{fileType}",
                    $"category-file:{category}|{fileType}",
                    $"focus:{focus}",
                    $"category-focus:{category}|{focus}",
                    $"selection:{selection}",
                    $"diagnostic:{diagnostic}",
                    $"symbol:{!string.IsNullOrWhiteSpace(word)}",
                    $"dirty:{dirtyCount > 0}",
                    $"split:{IsSplitScreenVisible}",
                    $"terminal-visible:{IsTerminalVisible}",
                    $"explorer:{IsFileExplorerVisible}",
                    $"bookmarks:{HasBookmarks}",
                    $"search:{IsSearchPanelActive}",
                    $"source-control:{IsGitSourceControlPanelOpen}",
                    $"project:{IsFolderOpen}",
                    $"terminal:{IsTerminalSupported}",
                ],
            });
        }

        if (diagnostic && hasCodeActions)
            AddQuickAction(actions, "QuickFix", "Quick Fix", KodoIcons.QuickFix, Context("diagnostic"), 120);
        if (hasProblems)
            AddQuickAction(actions, "NextProblem", "Go to Next Problem", KodoIcons.NextProblem, Context("diagnostic"), 115);
        if (hasProblems && (_errorHighlightRenderer.Spans.Count + _deadCodeHighlightRenderer.Spans.Count) > 1)
            AddQuickAction(actions, "PreviousProblem", "Go to Previous Problem", KodoIcons.PreviousProblem, Context("diagnostic"), 108);

        if (selection)
        {
            if (!editorReadOnly)
                AddQuickAction(actions, "ChangeOccurrences", "Change All Occurrences", KodoIcons.ChangeOccurrences, Context("selection"), 105);
            AddQuickAction(actions, "SearchSelection", "Search Selected Text", KodoIcons.SearchSelection, Context("selection"), 104);
        }

        if (!string.IsNullOrWhiteSpace(word))
        {
            if (!editorReadOnly && HasQuickActionLspCapability("textDocument/rename"))
                AddQuickAction(actions, "Rename", "Rename Symbol", KodoIcons.RenameSymbol, Context("symbol"), 100);
            if (rules?.HasDefinitionProvider == true || HasQuickActionLspCapability("textDocument/definition"))
                AddQuickAction(actions, "Definition", "Go to Definition", KodoIcons.GoToDefinition, Context("symbol"), 99);
            if (rules?.HasReferenceProvider == true || HasQuickActionLspCapability("textDocument/references"))
                AddQuickAction(actions, "References", "Find References", KodoIcons.FindReferences, Context("symbol"), 98);
            if (HasQuickActionLspCapability("textDocument/typeDefinition"))
                AddQuickAction(actions, "TypeDefinition", "Go to Type Definition", KodoIcons.TypeDefinition, Context("symbol"), 97);
            if (HasQuickActionLspCapability("textDocument/implementation"))
                AddQuickAction(actions, "Implementation", "Go to Implementation", KodoIcons.Implementation, Context("symbol"), 96);
        }

        if (hasDocument && HasQuickActionLspCapability("textDocument/documentSymbol"))
            AddQuickAction(actions, "DocumentSymbols", "Show Document Symbols", KodoIcons.DocumentSymbols, Context("editor"), 79);

        if (document is not null && EditorTextBox?.TextArea is { } lineArea && !editorReadOnly)
        {
            var (firstLine, lastLine) = EditorGetLineOperationRange(document, lineArea);
            if (firstLine > 1)
                AddQuickAction(actions, "MoveLineUp", "Move Line Up", KodoIcons.MoveLineUp, Context("editor"), 84);
            if (lastLine > 0 && lastLine < document.LineCount)
                AddQuickAction(actions, "MoveLineDown", "Move Line Down", KodoIcons.MoveLineDown, Context("editor"), 83);
            AddQuickAction(actions, "DuplicateLineDown", "Duplicate Line Down", KodoIcons.DuplicateLineDown, Context("editor"), 81);
            if (document.TextLength > 0)
                AddQuickAction(actions, "DeleteLine", "Delete Line", KodoIcons.DeleteLine, Context("editor"), 80);
        }

        if (hasDocument && !editorReadOnly &&
            (rules?.HasFormatter == true || HasQuickActionLspCapability("textDocument/formatting")))
            AddQuickAction(actions, "Format", "Format Document", KodoIcons.FormatDocument, Context("format"), 85);
        if (hasDocument)
            AddQuickAction(actions, "FindInFile", "Find in File", KodoIcons.FindInFile, Context("editor"), 75);
        if (hasDocument && !editorReadOnly && IsSmartSyntaxEnabled())
            AddQuickAction(actions, "ToggleComment", "Toggle Line Comment", KodoIcons.ToggleComment, Context("editor"), 74);
        if (hasDocument && ActiveRelativePath() is not null)
            AddQuickAction(actions, "ToggleBookmark", "Toggle Bookmark", KodoIcons.ToggleBookmark, Context("editor"), 70);

        if (ActiveEditorTab is not null && IsTextEditorVisible)
            AddQuickAction(actions, "OpenActiveFileToSide", "Open Active File to the Side", KodoIcons.OpenActiveFileToSide, Context("view"), 68);
        if (ActiveEditorTab is { IsUntitled: false })
        {
            AddQuickAction(actions, "RevealActiveFile", "Reveal Active File in File Manager", KodoIcons.RevealActiveFile, Context("file"), 66);
            AddQuickAction(actions, "CopyActiveFilePath", "Copy Active File Path", KodoIcons.CopyActiveFilePath, Context("file"), 63);
        }
        if (OpenTabs.Count > 1)
            AddQuickAction(actions, "CloseOtherTabs", "Close Other Tabs", KodoIcons.CloseOtherTabs, Context("file"), 61);
        if (ActiveEditorTab is { IsUntitled: false } && IsTerminalSupported)
            AddQuickAction(actions, "OpenActiveFileFolderInTerminal", "Open Active File Folder in Terminal", KodoIcons.OpenActiveFileFolderInTerminal, Context("terminal"), 61);
        if (ActiveEditorTab is not null)
            AddQuickAction(actions, "PinActiveTab", "Pin or Unpin Active Tab", KodoIcons.PinActiveTab, Context("view"), 60);

        if (IsFolderOpen && !string.IsNullOrWhiteSpace(_currentFolderPath))
        {
            if (IsTerminalSupported)
                AddQuickAction(actions, "ProjectTerminal", "Open Project Terminal", KodoIcons.ProjectTerminal, Context("project"), 65);
            AddQuickAction(actions, "ProjectSearch", "Search Across Project", KodoIcons.ProjectSearch, Context("project"), 64);
            if (ActiveEditorTab is { IsUntitled: false })
                AddQuickAction(actions, "AtlasRevealFile", "Reveal File in Atlas", KodoIcons.AtlasRevealActive, Context("project"), 62);
        }

        if (hasDocument && _currentFilePath is { Length: > 0 } atlasPath)
        {
            if (usableWord && AtlasPathHasReferenceAnalysis(atlasPath))
                AddQuickAction(actions, "AtlasReferences", "Find References in Atlas", KodoIcons.AtlasFindReferences, Context("symbol"), 89);
            if (usableWord && AtlasPathHasCallAnalysis(atlasPath) && AtlasCaretMethodMatch(atlasPath) != false)
            {
                AddQuickAction(actions, "AtlasShowCallers", "Show Callers in Atlas", KodoIcons.ArrowUturnLeft, Context("symbol"), 88);
                AddQuickAction(actions, "AtlasShowCalledMethods", "Show Called Methods in Atlas", KodoIcons.AtlasCalledMethods, Context("symbol"), 87);
            }
            if (AtlasPathHasDependencyAnalysis(atlasPath, incoming: false))
                AddQuickAction(actions, "AtlasExploreDependencies", "Explore Dependencies in Atlas", KodoIcons.Dependencies, Context("editor"), 68);
            if (AtlasPathHasDependencyAnalysis(atlasPath, incoming: true))
                AddQuickAction(actions, "AtlasExploreReferencingFiles", "Explore Referencing Files in Atlas", KodoIcons.ReferencingFiles, Context("editor"), 67);
        }

        IReadOnlyList<DiscoveredQuickAction> discoveredActions = [];
        if (hasDocument || IsFolderOpen)
            discoveredActions = QuickActionDiscovery.Discover(
                BuildQuickActionCommandRegistrations(),
                new QuickActionDiscoveryContext(
                    extension,
                    hasDocument,
                    IsFolderOpen,
                    IsTerminalSupported,
                    focus,
                    selection,
                    diagnostic || hasProblems,
                    dirtyCount,
                    IsSplitScreenVisible,
                    IsTerminalVisible,
                    IsFileExplorerVisible,
                    HasBookmarks,
                    IsSearchPanelActive,
                    IsGitSourceControlPanelOpen),
                QuickActionIdentity.CoveredCommandIds,
                ex => KodoDiagnostics.LogWarning("A Quick Action command availability check failed.", ex));

        var declaredActionIds = new HashSet<string>(actions.Select(action => action.Id), StringComparer.Ordinal);
        _discoveredQuickActions.Clear();
        foreach (var discovered in discoveredActions)
        {
            if (QuickActionIdentity.IsCoveredByDeclaredAction(discovered.Item.Id, declaredActionIds)) continue;
            _discoveredQuickActions[discovered.Item.Id] = discovered;
            actions.Add(discovered.Item);
        }

        _observedQuickActions.Update(
            $"{_currentFilePath}|{IsFolderOpen}|{IsTerminalSupported}|{focus}|{dirtyCount > 0}|{selection}|" +
            $"{IsTerminalVisible}|{IsSplitScreenVisible}|{IsFileExplorerVisible}|{HasBookmarks}|{IsSearchPanelActive}|{IsGitSourceControlPanelOpen}",
            actions);

        var rankedActions = UserInsight.RankQuickActions(actions, DateTime.UtcNow, maximum: 3);

        if (QuickActions.Count == rankedActions.Count)
        {
            var unchanged = true;
            for (var i = 0; i < rankedActions.Count; i++)
            {
                if (QuickActions[i].Id == rankedActions[i].Id && QuickActions[i].ContextKey == rankedActions[i].ContextKey) continue;
                unchanged = false;
                break;
            }
            if (unchanged) return;
        }

        QuickActions.Clear();
        foreach (var action in rankedActions) QuickActions.Add(action);
        OnPropertyChanged(nameof(HasQuickActions));
    }

    private bool TryOpenWorkspaceInIntegratedTerminal()
    {
        if (!IsFolderOpen || !IsTerminalSupported || string.IsNullOrWhiteSpace(_currentFolderPath) ||
            !Directory.Exists(_currentFolderPath))
            return false;

        if (!CreateTerminalSession(workingDirectoryOverride: _currentFolderPath)) return false;
        RecordObservedAction("ProjectTerminal");
        return true;
    }

    private async Task CloseOtherTabsAsync()
    {
        if (ActiveEditorTab is not { } activeTab) return;
        var others = OpenTabs.Where(tab => !ReferenceEquals(tab, activeTab)).ToList();
        if (others.Count == 0) return;
        RecordObservedAction("CloseOtherTabs");
        foreach (var tab in others)
            if (!await RequestCloseTabAsync(tab)) break;
    }

    private async Task CopyActiveFilePathAsync(bool relative)
    {
        if (ActiveEditorTab is not { IsUntitled: false, Path: { } path } ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(relative ? GetRelativePathOrFullPath(path) : path);
        if (!relative) RecordObservedAction("CopyActiveFilePath");
    }

    private async Task RevealActiveFileAsync()
    {
        if (ActiveEditorTab is not { IsUntitled: false, Path: { } path }) return;
        await OpenPathInSystemExplorer(path, selectItem: true);
        RecordObservedAction("RevealActiveFile");
    }

    private void OpenActiveFileToSide()
    {
        if (ActiveEditorTab is not { } tab) return;
        OpenEditorTabToSide(tab, moveFromSourcePane: true);
        RecordObservedAction("OpenActiveFileToSide");
    }

    private void TogglePinActiveTab()
    {
        if (ActiveEditorTab is not { } tab) return;
        SetEditorTabPinned(tab, !tab.IsPinned);
        RecordObservedAction("PinActiveTab");
    }

    private void OpenActiveFileInTerminal()
    {
        if (ActiveEditorTab is not { IsUntitled: false, Path: { } path }) return;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory) &&
            CreateTerminalSession(workingDirectoryOverride: directory))
            RecordObservedAction("OpenActiveFileFolderInTerminal");
    }

    private async Task ExecuteDiscoveredQuickActionAsync(string id)
    {
        if (!_discoveredQuickActions.TryGetValue(id, out var discovered)) return;

        var execution = QuickActionExecution.Begin();
        var result = await QuickActionRunner.RunAsync(
            async () =>
            {
                if (discovered.Command.IsAvailable?.Invoke() == false) return false;
                await discovered.Command.Execute();
                return true;
            },
            QuickActionIdentity.IsObservedByExecution(id) ? null : () => RecordObservedAction(id, execution.Id));

        if (result.Error is null) return;
        KodoDiagnostics.LogWarning($"Quick Action '{id}' failed.", result.Error);
        ShowStatusBarMessage($"{discovered.Command.Title} failed. See the log for details.");
    }

    private void RecordObservedAction(string actionId) => RecordObservedAction(actionId, QuickActionExecution.Begin().Id, inefficientHintUse: true);

    private void RecordObservedAction(string actionId, bool inefficientHintUse) =>
        RecordObservedAction(actionId, QuickActionExecution.Begin().Id, inefficientHintUse);

    private void RecordObservedAction(string actionId, Guid executionId) =>
        RecordObservedAction(actionId, executionId, inefficientHintUse: true);

    private void RecordObservedAction(string actionId, Guid executionId, bool inefficientHintUse)
    {
        if (string.IsNullOrWhiteSpace(actionId) || SafeModeSession.IsActive) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => RecordObservedAction(actionId, executionId, inefficientHintUse));
            return;
        }

        var resolvedId = QuickActionIdentity.ForCommand(actionId);
        if (resolvedId.Length == 0 || QuickActionIdentity.IsSettingsChangeCommand(resolvedId)) return;
        var commandId = QuickActionIdentity.PaletteCommandForAction(resolvedId);
        if (commandId.Length > 0 && !QuickActionIdentity.IsSettingsChangeCommand(commandId) && IsPendingShortcutDuplicate(commandId)) return;
        var now = DateTime.UtcNow;

        if (IsQuickActionsLearningEnabled)
        {
            var action = ResolveObservedQuickAction(resolvedId);
            if (action is null)
            {
                RefreshQuickActions();
                action = ResolveObservedQuickAction(resolvedId);
            }
            if (action is not null && _quickActionObservations.TryRecord(action.Id, executionId))
                RecordQuickActionSelection(action.Id, action);
        }

        if (commandId.Length == 0 || QuickActionIdentity.IsSettingsChangeCommand(commandId)) return;
        if (IsQuickAccessHintsEnabled && _suppressPassiveLearning == 0)
            NoteQuickAccessCommandUsed(commandId, inefficientHintUse);
        if (_suppressPassiveLearning > 0 || !IsPaletteLearningEnabled || !UserInsight.RecordPalettePassive(commandId, now)) return;
        OnPropertyChanged(nameof(HasPaletteLearningData));
        if (IsInsightPageVisible) RefreshInsightDashboard();
        ScheduleInsightSave();
    }

    internal void RecordPassiveAction(string interactionId, string? shortcutId = null, string source = "", bool noteQuickAccessHint = true)
    {
        if (string.IsNullOrWhiteSpace(interactionId) || SafeModeSession.IsActive || _suppressPassiveLearning > 0) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => RecordPassiveAction(interactionId, shortcutId, source, noteQuickAccessHint));
            return;
        }

        var interaction = interactionId.Trim();
        if (QuickActionIdentity.IsSettingsChangeCommand(interaction)) return;
        var actionIds = QuickActionIdentity.ActionsForAppInteraction(interaction)
            .Where(actionId => !QuickActionIdentity.IsSettingsChangeCommand(actionId))
            .ToList();
        var commandId = QuickActionIdentity.PaletteCommandForInteraction(interaction);
        if (QuickActionIdentity.IsSettingsChangeCommand(commandId)) commandId = string.Empty;
        if (string.IsNullOrWhiteSpace(shortcutId) && commandId.Length > 0 && IsPendingShortcutDuplicate(commandId)) return;
        var now = DateTime.UtcNow;
        var recordedQuickAction = false;
        var recordedPalette = false;
        if (IsQuickActionsEnabled && IsQuickActionsLearningEnabled)
        {
            var shownActions = QuickActions.ToList();
            foreach (var actionId in actionIds)
            {
                var action = ResolvePassiveQuickAction(actionId);
                if (action is null) continue;
                if (UserInsight.RecordQuickActionPassive(action, shownActions, now)) recordedQuickAction = true;
            }
        }

        if (_suppressPassiveLearning == 0 && IsPaletteLearningEnabled && commandId.Length > 0 && UserInsight.RecordPalettePassive(commandId, now, source))
            recordedPalette = true;

        if (IsQuickAccessHintsEnabled && noteQuickAccessHint)
        {
            if (!string.IsNullOrWhiteSpace(shortcutId))
                NoteQuickAccessShortcutUsed(shortcutId!);
            else if (commandId.Length > 0)
                NoteQuickAccessCommandUsed(commandId);
        }

        if (!recordedQuickAction && !recordedPalette) return;
        if (recordedQuickAction) OnPropertyChanged(nameof(HasQuickActionLearningData));
        if (recordedPalette) OnPropertyChanged(nameof(HasPaletteLearningData));
        if (IsInsightPageVisible) RefreshInsightDashboard();
        ScheduleInsightSave();
        if (recordedQuickAction) RefreshQuickActions();
    }

    internal void RecordShortcutAction(string shortcutId)
    {
        if (string.IsNullOrWhiteSpace(shortcutId) || SafeModeSession.IsActive) return;
        ClearPendingShortcutActions();
        var commandId = QuickActionIdentity.PaletteCommandForShortcut(shortcutId);
        if (commandId.Length > 0)
        {
            RecordPassiveAction(commandId, shortcutId);
            _pendingShortcutActions.Mark(commandId, DateTime.UtcNow);
            return;
        }
        if (IsQuickAccessHintsEnabled) NoteQuickAccessShortcutUsed(shortcutId);
    }

    private void ClearPendingShortcutActions() => _pendingShortcutActions.Clear();

    private bool IsPendingShortcutDuplicate(string commandId) =>
        _pendingShortcutActions.Consume(commandId, DateTime.UtcNow);

    private bool IsQuickActionCaretWordMasked()
    {
        if (EditorTextBox?.Document is not { } document || EditorTextBox.TextArea is not { } area) return false;
        var caret = Math.Clamp(area.Caret.Offset, 0, document.TextLength);
        var start = Math.Max(0, caret - 1);
        var end = Math.Min(document.TextLength, caret + 1);
        return InsightEngine.HasMaskedCharacterBetween(document.Text, start, end, CurrentLanguageExtension);
    }

    private QuickActionItem? ResolvePassiveQuickAction(string actionId)
    {
        if (_observedQuickActions.Resolve(actionId) is { } observed) return observed;
        if (QuickActions.FirstOrDefault(action => action.Id == actionId) is { } listed) return listed;
        if (_discoveredQuickActions.TryGetValue(actionId, out var discovered)) return discovered.Item;
        return null;
    }

    private QuickActionItem? ResolveObservedQuickAction(string actionId)
    {
        if (_observedQuickActions.Resolve(actionId) is { } observed) return observed;
        if (_discoveredQuickActions.TryGetValue(actionId, out var discovered)) return discovered.Item;
        return QuickActions.FirstOrDefault(action => action.Id == actionId);
    }

    private Action WrapObservedAction(string actionId, Action? onSuccess, QuickActionExecution? execution = null) =>
        QuickActionObservation.Wrap(actionId, onSuccess, RecordObservedAction, execution);

    private IEnumerable<QuickActionCommandRegistration> BuildQuickActionCommandRegistrations()
    {
        foreach (var command in QuickActionCommandSource())
        {
            if (command.Id.Length == 0) continue;
            yield return new QuickActionCommandRegistration(
                command.Id, command.Title, command.Category, QuickActionIconFor(command.Id, command.Category), command.IsAvailable, command.Execute);
        }

        foreach (var entry in _pluginPaletteCommands.Values
                     .OrderBy(item => item.OwnerName, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(item => item.Command.Title, StringComparer.OrdinalIgnoreCase))
            yield return new QuickActionCommandRegistration(
                entry.Command.Id, entry.Command.Title, entry.Command.Category, QuickActionFallbackIcon, entry.Command.CanExecute, entry.Command.Execute);
    }

    private List<PaletteCommand> QuickActionCommandSource()
    {
        if (_quickActionCommandSource is not null) return _quickActionCommandSource;
        try
        {
            return _quickActionCommandSource = BuildCommandPaletteCommands();
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("Quick Action command discovery could not read the command list.", ex);
            return _quickActionCommandSource = [];
        }
    }

    private static string QuickActionFallbackIcon => KodoIcons.QuickActionGeneral;

    private static string QuickActionIconFor(string commandId, string category) => commandId switch
    {
        "cmd.atlas-collapse" => KodoIcons.ChevronUp,
        "cmd.atlas-copy-selected-path" => KodoIcons.CopyProjectPath,
        "cmd.atlas-expand" => KodoIcons.ChevronDown,
        "cmd.atlas-explore-dependencies" => KodoIcons.AtlasExploreDependencies,
        "cmd.atlas-explore-referencing-files" => KodoIcons.AtlasExploreReferencing,
        "cmd.atlas-find-references" => KodoIcons.AtlasFindReferences,
        "cmd.atlas-fit-map" => KodoIcons.AtlasFit,
        "cmd.atlas-focus-filter" => KodoIcons.AtlasFilter,
        "cmd.atlas-focus-selected" => KodoIcons.AtlasFocus,
        "cmd.atlas-map-codebase" => KodoIcons.Atlas,
        "cmd.atlas-return-to-map" => KodoIcons.Home,
        "cmd.atlas-reveal-active-file" => KodoIcons.AtlasRevealActive,
        "cmd.atlas-reveal-active-folder" => KodoIcons.AtlasRevealFolder,
        "cmd.atlas-settings" => KodoIcons.Gear,
        "cmd.atlas-show-called-methods" => KodoIcons.AtlasCalledMethods,
        "cmd.atlas-show-callers" => KodoIcons.ArrowUturnDown,
        "cmd.atlas-toggle-calls" => KodoIcons.AtlasToggleCalls,
        "cmd.atlas-toggle-dependencies" => KodoIcons.AtlasToggleDependencies,
        "cmd.atlas-toggle-references" => KodoIcons.AtlasToggleReferences,
        "cmd.atlas-zoom-in" => KodoIcons.Plus,
        "cmd.atlas-zoom-out" => KodoIcons.Minus,
        "cmd.clear-all-bookmarks" => KodoIcons.BookmarkClearAll,
        "cmd.clear-file-bookmarks" => KodoIcons.BookmarkClear,
        "cmd.clear-terminal" => KodoIcons.Trash,
        "cmd.close-active-tab" => KodoIcons.CloseTab,
        "cmd.close-all-tabs" => KodoIcons.CloseAllTabs,
        "cmd.close-all-terminal-sessions" => KodoIcons.TerminalCloseAll,
        "cmd.close-overlay" => KodoIcons.XMark,
        "cmd.close-tabs-to-the-right" => KodoIcons.CloseTabsRight,
        "cmd.close-terminal-session" => KodoIcons.TerminalClose,
        "cmd.copy" => KodoIcons.Copy,
        "cmd.copy-active-file-name" => KodoIcons.CopyFileName,
        "cmd.copy-active-file-relative-path" => KodoIcons.CopyRelativePath,
        "cmd.cut" => KodoIcons.Cut,
        "cmd.find-next" => KodoIcons.FindNext,
        "cmd.find-previous" => KodoIcons.FindPrevious,
        "cmd.focus-first-editor-group" => KodoIcons.FocusFirstPane,
        "cmd.focus-other-editor-pane" => KodoIcons.FocusOtherPane,
        "cmd.focus-second-editor-group" => KodoIcons.FocusSecondPane,
        "cmd.focus-terminal" => KodoIcons.TerminalFocus,
        "cmd.git-amend" => KodoIcons.GitAmend,
        "cmd.git-commit" => KodoIcons.GitCommit,
        "cmd.git-discard-all" => KodoIcons.GitDiscardAll,
        "cmd.git-fetch" => KodoIcons.GitFetch,
        "cmd.git-pop-stash" => KodoIcons.GitPopStash,
        "cmd.git-pull" => KodoIcons.GitPull,
        "cmd.git-push" => KodoIcons.GitPush,
        "cmd.git-refresh" => KodoIcons.GitRefresh,
        "cmd.git-stage-all" => KodoIcons.GitStageAll,
        "cmd.git-stash" => KodoIcons.GitStash,
        "cmd.git-switch-branch" => KodoIcons.GitSwitchBranch,
        "cmd.git-undo-last-commit" => KodoIcons.GitUndoCommit,
        "cmd.git-unstage-all" => KodoIcons.GitUnstageAll,
        "cmd.go-back" => KodoIcons.GoBack,
        "cmd.go-forward" => KodoIcons.GoForward,
        "cmd.go-to-line" => KodoIcons.GoToLine,
        "cmd.go-to-symbol-in-file" => KodoIcons.GoToSymbol,
        "cmd.install-update" => KodoIcons.ArrowDownTray,
        "cmd.keyboard-shortcuts" => KodoIcons.Keyboard,
        "cmd.marketplace-open-folder" => KodoIcons.FolderOpen,
        "cmd.marketplace-refresh" => KodoIcons.MarketplaceRefresh,
        "cmd.marketplace-tab-compilers" => KodoIcons.MarketplaceCompilers,
        "cmd.marketplace-tab-installed" => KodoIcons.MarketplaceInstalled,
        "cmd.marketplace-tab-languages" => KodoIcons.Globe,
        "cmd.marketplace-tab-plugins" => KodoIcons.PuzzlePiece,
        "cmd.marketplace-tab-themes" => KodoIcons.Droplet,
        "cmd.marketplace-update-all" => KodoIcons.CloudArrowDown,
        "cmd.new-file-in-workspace" => KodoIcons.PagePlus,
        "cmd.new-folder-in-workspace" => KodoIcons.FolderPlus,
        "cmd.new-terminal" => KodoIcons.CommandLine,
        "cmd.next-bookmark" => KodoIcons.BookmarkNext,
        "cmd.next-tab" => KodoIcons.NextTab,
        "cmd.open-tutorial" => KodoIcons.Tutorial,
        "cmd.open-what-s-new" => KodoIcons.NewsFile,
        "cmd.paste" => KodoIcons.Paste,
        "cmd.previous-bookmark" => KodoIcons.BookmarkPrevious,
        "cmd.previous-tab" => KodoIcons.PreviousTab,
        "cmd.quick-access-commands" => KodoIcons.QuickAccessCommands,
        "cmd.quick-access-line" => KodoIcons.ArrowDownLine,
        "cmd.quick-access-symbols" => KodoIcons.SymbolFunction,
        "cmd.recheck-language-servers" => KodoIcons.Check,
        "cmd.redo" => KodoIcons.Redo,
        "cmd.refresh-file-explorer" => KodoIcons.ArrowPath,
        "cmd.refresh-open-editors" => KodoIcons.RefreshOpenEditors,
        "cmd.rename-terminal-session" => KodoIcons.Pencil,
        "cmd.replace" => KodoIcons.Replace,
        "cmd.replace-all" => KodoIcons.ReplaceAll,
        "cmd.reset-zoom" => KodoIcons.ZoomReset,
        "cmd.restart-language-server" => KodoIcons.LanguageServerRestart,
        "cmd.restart-terminal" => KodoIcons.TerminalRestart,
        "cmd.run-top-quick-action" => KodoIcons.QuickActionRun,
        "cmd.save-all" => KodoIcons.SaveAll,
        "cmd.save-as" => KodoIcons.SaveAs,
        "cmd.scroll-editor-left" => KodoIcons.ScrollLeft,
        "cmd.scroll-editor-left-by-page" => KodoIcons.ScrollLeftPage,
        "cmd.scroll-editor-right" => KodoIcons.ScrollRight,
        "cmd.scroll-editor-right-by-page" => KodoIcons.ScrollRightPage,
        "cmd.search-file-by-name" => KodoIcons.Magnifier,
        "cmd.search-settings" => KodoIcons.SettingsSearch,
        "cmd.select-all-text" => KodoIcons.SelectAll,
        "cmd.terminal-clear-scrollback" => KodoIcons.TerminalClearScrollback,
        "cmd.terminal-copy-cwd" => KodoIcons.TerminalCopyCwd,
        "cmd.terminal-copy-selection" => KodoIcons.TerminalCopy,
        "cmd.terminal-find" => KodoIcons.TerminalFind,
        "cmd.terminal-find-next" => KodoIcons.TerminalFindNext,
        "cmd.terminal-find-previous" => KodoIcons.TerminalFindPrevious,
        "cmd.terminal-paste-selection" => KodoIcons.TerminalPaste,
        "cmd.terminal-scroll-to-live" => KodoIcons.TerminalScrollLive,
        "cmd.terminal-select-all" => KodoIcons.CheckSquare,
        "cmd.terminal-zoom-in" => KodoIcons.TerminalZoomIn,
        "cmd.terminal-zoom-out" => KodoIcons.TerminalZoomOut,
        "cmd.terminal-zoom-reset" => KodoIcons.TerminalZoomReset,
        "cmd.toggle-current-line-highlight" => KodoIcons.SelectLine,
        "cmd.toggle-explorer-expand" => KodoIcons.ExpandAllFolders,
        "cmd.toggle-match-case" => KodoIcons.SearchMatchCase,
        "cmd.toggle-pin-terminal-session" => KodoIcons.Pin,
        "cmd.toggle-regular-expression-search" => KodoIcons.SearchRegex,
        "cmd.toggle-search-filters" => KodoIcons.SearchFilters,
        "cmd.toggle-split-editor" => KodoIcons.SplitEditor,
        "cmd.toggle-whole-word" => KodoIcons.SearchWholeWord,
        "cmd.undo" => KodoIcons.Undo,
        "cmd.zoom-in" => KodoIcons.ZoomIn,
        "cmd.zoom-out" => KodoIcons.ZoomOut,
        _ => category switch
        {
            "Terminal" => KodoIcons.CommandLine,
            "Search" => KodoIcons.Magnifier,
            "Run" or "Build" => KodoIcons.ArrowPath,
            "Editor" => KodoIcons.Pencil,
            "Navigation" => KodoIcons.ChevronRight,
            "View" => KodoIcons.Square,
            "File" => KodoIcons.DocumentText,
            "Appearance" => KodoIcons.Droplet,
            "Git" => KodoIcons.Branch,
            _ => QuickActionFallbackIcon,
        },
    };

    private bool HasQuickActionLspCapability(string method)
    {
        if (!LspEnabled || string.IsNullOrWhiteSpace(_currentFilePath) ||
            ResolveLspExtensionForFile(_currentFilePath) is not { HasLsp: true } extension)
            return false;

        var workspace = GetWorkspaceRootForFile(_currentFilePath);
        foreach (var configuration in extension.AllLspConfigurations)
        {
            var client = _lspManager.TryGetClient(workspace, configuration);
            if (client is { IsInitialized: true } && client.Supports(method)) return true;
        }
        return false;
    }

    private async void QuickAction_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        await ExecuteQuickAction(id);
    }

    private async Task ExecuteQuickAction(string id)
    {
        switch (id)
        {
            case "QuickFix": await RunCodeActionsWithFallbackAsync(CodeActionScope.QuickFix); break;
            case "NextProblem": NavigateEditorDiagnostic(1); break;
            case "PreviousProblem": NavigateEditorDiagnostic(-1); break;
            case "Definition": GoToDefinitionAtCaret(); break;
            case "References": _ = FindReferencesAtCaretAsync(); break;
            case "TypeDefinition": _ = NavigateToTypeDefinitionAsync(); break;
            case "Implementation": _ = NavigateToImplementationAsync(); break;
            case "DocumentSymbols": EditorDocumentSymbolsMenuItem_OnClick(null, new RoutedEventArgs()); break;
            case "Rename": _ = RenameSymbolAsync(); break;
            case "Format": _ = FormatDocumentAsync(); break;
            case "FindInFile": if (EditorTextBox?.Document is not null) OpenSearchPanel(SearchMode.FindInFile); break;
            case "ToggleComment":
                ToggleLineCommentForActiveEditor();
                break;
            case "MoveLineUp": RunEditorLineAction(-1, duplicate: false, delete: false, insertBelow: null); break;
            case "MoveLineDown": RunEditorLineAction(1, duplicate: false, delete: false, insertBelow: null); break;
            case "DuplicateLineDown": RunEditorLineAction(1, duplicate: true, delete: false, insertBelow: null); break;
            case "DeleteLine": RunEditorLineAction(0, duplicate: false, delete: true, insertBelow: null); break;
            case "ToggleBookmark": if (ActiveRelativePath() is not null) ToggleBookmarkAtCaret(); break;
            case "ChangeOccurrences": if (EditorTextBox?.TextArea?.Selection is { IsEmpty: false }) EditorChangeAllOccurrencesMenuItem_OnClick(null, new RoutedEventArgs()); break;
            case "SearchSelection": SearchSelectedText(); break;
            case "ProjectTerminal":
                var terminalResult = await QuickActionRunner.RunAsync(
                    () => Task.FromResult(TryOpenWorkspaceInIntegratedTerminal()));
                if (terminalResult.Error is not null)
                {
                    KodoDiagnostics.LogWarning("Quick Action 'ProjectTerminal' failed.", terminalResult.Error);
                    ShowStatusBarMessage("The workspace terminal could not be opened.");
                }
                break;
            case "ProjectSearch": if (IsFolderOpen) OpenSearchPanel(SearchMode.ProjectSearch); break;
            case "RevealActiveFile": await RevealActiveFileAsync(); break;
            case "CopyActiveFilePath": await CopyActiveFilePathAsync(relative: false); break;
            case "OpenActiveFileToSide": OpenActiveFileToSide(); break;
            case "PinActiveTab": TogglePinActiveTab(); break;
            case "CloseOtherTabs": await CloseOtherTabsAsync(); break;
            case "OpenActiveFileFolderInTerminal": OpenActiveFileInTerminal(); break;
            case "AtlasRevealFile":
                if (ActiveEditorTab is { IsUntitled: false } atlasRevealTab && atlasRevealTab.Path is { Length: > 0 } atlasRevealPath)
                {
                    RecordObservedAction(id);
                    await RevealInAtlasAsync(atlasRevealPath);
                }
                break;
            case "AtlasReferences":
                RecordObservedAction(id);
                await ExploreAtlasFromEditorAsync(AtlasEditorQuickAction.References);
                break;
            case "AtlasShowCallers":
                RecordObservedAction(id);
                await ExploreAtlasFromEditorAsync(AtlasEditorQuickAction.Callers);
                break;
            case "AtlasShowCalledMethods":
                RecordObservedAction(id);
                await ExploreAtlasFromEditorAsync(AtlasEditorQuickAction.CalledMethods);
                break;
            case "AtlasExploreDependencies":
                RecordObservedAction(id);
                await ExploreAtlasFromEditorAsync(AtlasEditorQuickAction.Dependencies);
                break;
            case "AtlasExploreReferencingFiles":
                RecordObservedAction(id);
                await ExploreAtlasFromEditorAsync(AtlasEditorQuickAction.ReferencingFiles);
                break;
            default:
                await ExecuteDiscoveredQuickActionAsync(id);
                break;
        }
    }

    private void RunEditorLineAction(int direction, bool duplicate, bool delete, bool? insertBelow)
    {
        if (EditorTextBox?.Document is not { } document || EditorTextBox.TextArea is not { } area) return;
        if (EditorTextBox.IsReadOnly) return;
        if (insertBelow is { } below) EditorInsertLine(document, area, below);
        else if (delete) EditorDeleteLines(document, area);
        else if (duplicate) EditorDuplicateLines(document, area, direction);
        else EditorMoveLines(document, area, direction);
    }
}

internal sealed class PendingShortcutActionTracker
{
    private readonly Dictionary<string, DateTime> _pending = new(StringComparer.Ordinal);
    private readonly TimeSpan _lifetime;

    public PendingShortcutActionTracker(TimeSpan lifetime) => _lifetime = lifetime;

    public void Mark(string commandId, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return;
        _pending[commandId] = utcNow;
    }

    public bool Consume(string commandId, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return false;
        if (!_pending.Remove(commandId, out var recordedAt)) return false;
        return utcNow - recordedAt <= _lifetime;
    }

    public void Clear() => _pending.Clear();
}
