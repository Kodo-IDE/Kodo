// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Kodo.Models;
using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{
    private bool TryHandleEditorHorizontalScrollKey(KeyEventArgs e)
    {
        if (MatchesKeybind(e, "ScrollEditorLeft", record: false))
        {
            if (ScrollEditorHorizontally(-EditorHorizontalScrollStep))
            {
                RecordShortcutAction("ScrollEditorLeft");
                return ConsumeKey(e);
            }
            return false;
        }

        if (MatchesKeybind(e, "ScrollEditorRight", record: false))
        {
            if (ScrollEditorHorizontally(EditorHorizontalScrollStep))
            {
                RecordShortcutAction("ScrollEditorRight");
                return ConsumeKey(e);
            }
            return false;
        }

        if (MatchesKeybind(e, "ScrollEditorPageLeft", record: false))
        {
            if (ScrollEditorHorizontallyByPage(-1))
            {
                RecordShortcutAction("ScrollEditorPageLeft");
                return ConsumeKey(e);
            }
            return false;
        }

        if (MatchesKeybind(e, "ScrollEditorPageRight", record: false))
        {
            if (ScrollEditorHorizontallyByPage(1))
            {
                RecordShortcutAction("ScrollEditorPageRight");
                return ConsumeKey(e);
            }
            return false;
        }

        return false;
    }

    private static bool ConsumeKey(KeyEventArgs e)
    {
        e.Handled = true;
        return true;
    }

    private void MainWindow_EditorKeyIntercept_OnKeyDown(object? sender, KeyEventArgs e)
    {
        var targetEditor = GetEditorForKeyEvent(e);
        if (targetEditor is not null && !ReferenceEquals(targetEditor, EditorTextBox))
            ActivateEditorPane(ReferenceEquals(targetEditor, SecondaryEditorTextBox) ? _secondaryEditorPane : _editorPane, focusEditor: false);
        if (_completionWindow is not null && !ReferenceEquals(_completionEditor, EditorTextBox))
            CloseCompletionWindow();

        if (DiagnosticPopup.IsOpen && IsEditorKeyEvent(e))
            HideDiagnosticPopup();

        if (_completionWindow is not null && e.Key == Key.Tab)
        {
            var firstSuggestion = _completionWindow.CompletionList.CompletionData
                .OfType<InsightSuggestion>()
                .FirstOrDefault();
            if (firstSuggestion is not null && EditorTextBox?.IsReadOnly != true && EditorTextBox?.Document is not null)
            {
                var segment = new TextSegment
                {
                    StartOffset = _completionWindow.StartOffset,
                    EndOffset = EditorTextBox.TextArea.Caret.Offset,
                };
                firstSuggestion.Complete(EditorTextBox.TextArea, segment, EventArgs.Empty);
            }
            CloseCompletionWindow();
            e.Handled = true;
            return;
        }

        if (_completionWindow is not null && e.Key is Key.Escape or Key.Enter
            or Key.Up or Key.Down or Key.PageUp or Key.PageDown)
        {
            if (e.Key == Key.Escape)
            {
                _completionDismissedDocument = EditorTextBox?.Document;
                _completionDismissedWordStart = _completionWindow.StartOffset;
                var rejected = _completionSuggestions ??
                    _completionWindow.CompletionList.CompletionData.OfType<InsightSuggestion>().ToList();
                UserInsight.RecordCompletionRejection(rejected, DateTime.UtcNow);
            }
            return;
        }

        if (IsTerminalVisible && ActiveTerminalSession is not null)
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            var isTerminalFocused = focused is not null &&
                (ReferenceEquals(focused, TerminalHostControl) ||
                 focused.GetSelfAndVisualAncestors().Any(v => ReferenceEquals(v, TerminalHostControl)));

            if (isTerminalFocused)
                return;
        }

        if (targetEditor is null)
            return;

        if (TryHandleEditorHorizontalScrollKey(e))
            return;

        if (targetEditor.Document is not { } doc || targetEditor.TextArea is not { } textArea)
            return;

        var caret = textArea.Caret;
        var isReadOnly = targetEditor.IsReadOnly;
        var smartSyntax = GetSmartSyntax(targetEditor);
        if (MatchesKeybind(e, "FindInProject", record: false))
        {
            e.Handled = true;
            if (CanShowSearchPanelForMode(SearchMode.ProjectSearch))
            {
                OpenSearchPanel(SearchMode.ProjectSearch, recordObservation: false);
                RecordShortcutAction("FindInProject");
            }
            return;
        }
        if (MatchesKeybind(e, "FindInFile", record: false))
        {
            e.Handled = true;
            if (CanShowFindInFile)
            {
                OpenSearchPanel(SearchMode.FindInFile, recordObservation: false);
                RecordShortcutAction("FindInFile");
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Enter when !isReadOnly && IsSmartSyntaxEnabledFor(targetEditor) && e.KeyModifiers == KeyModifiers.None:
                smartSyntax.HandleEnter();
                e.Handled = true;
                return;

            case Key.Tab when !isReadOnly && IsSmartSyntaxEnabledFor(targetEditor) && e.KeyModifiers == KeyModifiers.Shift:
                smartSyntax.HandleOutdent();
                e.Handled = true;
                return;

            case Key.Tab when !isReadOnly && IsSmartSyntaxEnabledFor(targetEditor) && e.KeyModifiers == KeyModifiers.None:
                smartSyntax.HandleTab();
                e.Handled = true;
                return;

            case Key.Back when !isReadOnly && IsSmartSyntaxEnabledFor(targetEditor):
                if (smartSyntax.HandleBackspace())
                {
                    e.Handled = true;
                    return;
                }
                break;

            case Key.V when !isReadOnly && IsSmartSyntaxEnabledFor(targetEditor) && e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true;
                _ = HandleSmartPasteAsync(smartSyntax, targetEditor, textArea);
                return;
        }

        if (TryHandleUndoRedoKey(e, doc, isReadOnly))
            return;

        if (TryHandleEditorLineAndNavigationKeys(e, isReadOnly))
            return;

        if (IsSmartSyntaxEnabledFor(targetEditor) && MatchesKeybind(e, "ToggleLineComment"))
        {
            if (!isReadOnly)
                ToggleLineCommentForActiveEditor(targetEditor);
            e.Handled = true;
        }
    }

    private bool TryHandleUndoRedoKey(KeyEventArgs e, AvaloniaEdit.Document.TextDocument doc, bool isReadOnly)
    {
        if (MatchesConfiguredUndoRedoGesture(e, "Undo", out var undoEnabled))
        {
            if (!isReadOnly && undoEnabled && MatchesKeybind(e, "Undo") && doc.UndoStack.CanUndo)
                doc.UndoStack.Undo();
            e.Handled = true;
            return true;
        }
        if (MatchesConfiguredUndoRedoGesture(e, "Redo", out var redoEnabled))
        {
            if (!isReadOnly && redoEnabled && MatchesKeybind(e, "Redo") && doc.UndoStack.CanRedo)
                doc.UndoStack.Redo();
            e.Handled = true;
            return true;
        }
        if (IsLegacyUndoRedoGesture(e) && !IsAnyEnabledKeybindGesture(e))
        {
            e.Handled = true;
            return true;
        }
        return false;
    }

    private bool MatchesConfiguredUndoRedoGesture(KeyEventArgs e, string id, out bool enabled)
    {
        enabled = false;
        if (!_keybinds.TryGetValue(id, out var gesture) ||
            e.Key != gesture.Key || e.KeyModifiers != gesture.KeyModifiers)
            return false;
        enabled = IsKeybindEnabled(id);
        return true;
    }

    private static bool IsLegacyUndoRedoGesture(KeyEventArgs e) =>
        (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.Z or Key.Y) ||
        (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Z);

    private bool IsAnyEnabledKeybindGesture(KeyEventArgs e)
    {
        foreach (var definition in KeybindDefinitions)
        {
            if (!IsKeybindEnabled(definition.Id)) continue;
            if (!_keybinds.TryGetValue(definition.Id, out var gesture)) continue;
            if (e.Key == gesture.Key && e.KeyModifiers == gesture.KeyModifiers)
                return true;
        }
        return false;
    }

    private bool TryHandleEditorLineAndNavigationKeys(KeyEventArgs e, bool isReadOnly)
    {
        var textArea = EditorTextBox?.TextArea;
        var doc = EditorTextBox?.Document;
        if (textArea is null || doc is null) return false;

        if (MatchesKeybind(e, "EditorGoBack")) { _ = NavigateEditorHistoryAsync(true); e.Handled = true; return true; }
        if (MatchesKeybind(e, "EditorGoForward")) { _ = NavigateEditorHistoryAsync(false); e.Handled = true; return true; }
        if (MatchesKeybind(e, "NextProblem", record: false))
        {
            if (HasDiagnostics)
            {
                RecordShortcutAction("NextProblem");
                NavigateEditorDiagnostic(1);
            }
            e.Handled = true;
            return true;
        }
        if (MatchesKeybind(e, "PreviousProblem", record: false))
        {
            if (HasDiagnostics)
            {
                RecordShortcutAction("PreviousProblem");
                NavigateEditorDiagnostic(-1);
            }
            e.Handled = true;
            return true;
        }
        if (MatchesKeybind(e, "MoveLineUp")) { if (!isReadOnly) EditorMoveLines(doc, textArea, -1); e.Handled = true; return true; }
        if (MatchesKeybind(e, "MoveLineDown")) { if (!isReadOnly) EditorMoveLines(doc, textArea, 1); e.Handled = true; return true; }
        if (MatchesKeybind(e, "DuplicateLineUp")) { if (!isReadOnly) EditorDuplicateLines(doc, textArea, -1); e.Handled = true; return true; }
        if (MatchesKeybind(e, "DuplicateLineDown")) { if (!isReadOnly) EditorDuplicateLines(doc, textArea, 1); e.Handled = true; return true; }
        if (MatchesKeybind(e, "DeleteLine")) { if (!isReadOnly) EditorDeleteLines(doc, textArea); e.Handled = true; return true; }
        if (MatchesKeybind(e, "InsertLineAbove")) { if (!isReadOnly) EditorInsertLine(doc, textArea, false); e.Handled = true; return true; }
        if (MatchesKeybind(e, "InsertLineBelow")) { if (!isReadOnly) EditorInsertLine(doc, textArea, true); e.Handled = true; return true; }
        if (MatchesKeybind(e, "ChangeAllOccurrences", record: false))
        {
            if (!isReadOnly && EditorTextBox?.TextArea?.Selection is { IsEmpty: false })
            {
                RecordShortcutAction("ChangeAllOccurrences");
                EditorChangeAllOccurrencesMenuItem_OnClick(null, null!);
            }
            e.Handled = true;
            return true;
        }
        if (MatchesKeybind(e, "GoToLine")) { _ = EditorGoToLineAsync(doc, textArea); e.Handled = true; return true; }
        if (MatchesKeybind(e, "SelectCurrentLine")) { EditorSelectCurrentLine(doc, textArea); e.Handled = true; return true; }
        if (MatchesKeybind(e, "ToggleHighlightCurrentLine")) { EditorToggleHighlightCurrentLine(); e.Handled = true; return true; }
        return false;
    }

    private void EditorInvalidateEditorLayers(AvaloniaEdit.Editing.TextArea? textArea = null)
    {
        var textView = (textArea ?? EditorTextBox?.TextArea)?.TextView;
        if (textView is null) return;
        textView.InvalidateLayer(KnownLayer.Background);
        textView.InvalidateLayer(KnownLayer.Text);
    }

    private (int First, int Last) EditorGetLineOperationRange(AvaloniaEdit.Document.TextDocument doc, AvaloniaEdit.Editing.TextArea textArea)
    {
        var selection = textArea.Selection;
        if (selection is not null && !selection.IsEmpty && selection.SurroundingSegment is not null)
        {
            var startOffset = Math.Clamp(selection.SurroundingSegment.Offset, 0, doc.TextLength);
            var endOffset = Math.Clamp(selection.SurroundingSegment.EndOffset, 0, doc.TextLength);
            var lastOffset = endOffset > startOffset && doc.GetCharAt(endOffset - 1) is '\r' or '\n'
                ? endOffset - 1
                : endOffset;
            var first = doc.GetLineByOffset(startOffset).LineNumber;
            var last = doc.GetLineByOffset(lastOffset).LineNumber;
            return (first, last);
        }

        var caret = textArea.Caret;
        if (caret is null) return (-1, -1);
        var line = doc.GetLineByOffset(Math.Clamp(caret.Offset, 0, doc.TextLength));
        return (line.LineNumber, line.LineNumber);
    }

    private void EditorRestoreLineSelection(AvaloniaEdit.Document.TextDocument doc, AvaloniaEdit.Editing.TextArea textArea, int firstLine, int lastLine)
    {
        var clampedFirst = Math.Clamp(firstLine, 1, doc.LineCount);
        var clampedLast = Math.Clamp(lastLine, clampedFirst, doc.LineCount);
        var startLine = doc.GetLineByNumber(clampedFirst);
        var endLine = doc.GetLineByNumber(clampedLast);
        var start = startLine.Offset;
        var end = clampedLast >= doc.LineCount ? endLine.EndOffset : endLine.Offset;
        SetCaretOffsetSafely(textArea.Caret, doc, start);
        textArea.Caret.Offset = Math.Clamp(end, start, doc.TextLength);
    }

    private void EditorMoveLines(AvaloniaEdit.Document.TextDocument doc, AvaloniaEdit.Editing.TextArea textArea, int direction)
    {
        if (EditorTextBox?.IsReadOnly == true) return;
        var (first, last) = EditorGetLineOperationRange(doc, textArea);
        if (first < 0) return;
        if (direction < 0 && first == 1) return;
        if (direction > 0 && last >= doc.LineCount) return;

        var regionFirst = direction > 0 ? first : first - 1;
        var regionLast = direction > 0 ? last + 1 : last;
        var (texts, delimiters, start, length) = ReadEditorLineBlock(doc, regionFirst, regionLast);
        var reordered = new string[texts.Length];
        if (direction > 0)
        {
            reordered[0] = texts[^1];
            for (var i = 0; i < texts.Length - 1; i++)
                reordered[i + 1] = texts[i];
        }
        else
        {
            for (var i = 1; i < texts.Length; i++)
                reordered[i - 1] = texts[i];
            reordered[^1] = texts[0];
        }

        var builder = new StringBuilder(length);
        for (var i = 0; i < reordered.Length; i++)
            builder.Append(reordered[i]).Append(delimiters[i]);

        doc.UndoStack.StartUndoGroup();
        try
        {
            doc.Replace(start, length, builder.ToString());
        }
        finally
        {
            doc.UndoStack.EndUndoGroup();
        }

        EditorRestoreLineSelection(doc, textArea, first + direction, last + direction);
        EditorInvalidateEditorLayers(textArea);
        RecordObservedAction(direction > 0 ? "MoveLineDown" : "MoveLineUp");
    }

    private static (string[] Texts, string[] Delimiters, int Start, int Length) ReadEditorLineBlock(
        AvaloniaEdit.Document.TextDocument doc, int firstLine, int lastLine)
    {
        var count = lastLine - firstLine + 1;
        var texts = new string[count];
        var delimiters = new string[count];
        for (var i = 0; i < count; i++)
        {
            var line = doc.GetLineByNumber(firstLine + i);
            texts[i] = doc.GetText(line.Offset, line.Length);
            delimiters[i] = doc.GetText(line.EndOffset, line.DelimiterLength);
        }

        var regionFirst = doc.GetLineByNumber(firstLine);
        var regionLast = doc.GetLineByNumber(lastLine);
        var length = regionLast.EndOffset + regionLast.DelimiterLength - regionFirst.Offset;
        return (texts, delimiters, regionFirst.Offset, length);
    }

    private void EditorDuplicateLines(AvaloniaEdit.Document.TextDocument doc, AvaloniaEdit.Editing.TextArea textArea, int direction)
    {
        if (EditorTextBox?.IsReadOnly == true) return;
        var (first, last) = EditorGetLineOperationRange(doc, textArea);
        if (first < 0) return;
        var span = last - first + 1;
        var firstLine = doc.GetLineByNumber(first);
        var lastLine = doc.GetLineByNumber(last);
        var blockText = doc.GetText(firstLine.Offset, lastLine.EndOffset - firstLine.Offset);
        var delimiter = lastLine.DelimiterLength > 0
            ? doc.GetText(lastLine.EndOffset, lastLine.DelimiterLength)
            : first > 1
                ? doc.GetText(doc.GetLineByNumber(first - 1).EndOffset, doc.GetLineByNumber(first - 1).DelimiterLength)
                : Environment.NewLine;

        var insertOffset = direction > 0
            ? last < doc.LineCount ? lastLine.Offset + lastLine.TotalLength : doc.TextLength
            : firstLine.Offset;
        var insertText = direction > 0 && last >= doc.LineCount
            ? delimiter + blockText
            : blockText + delimiter;

        doc.UndoStack.StartUndoGroup();
        try
        {
            doc.Insert(insertOffset, insertText);
        }
        finally
        {
            doc.UndoStack.EndUndoGroup();
        }

        EditorRestoreLineSelection(doc, textArea,
            direction > 0 ? last + 1 : first,
            direction > 0 ? last + span : first + span - 1);
        EditorInvalidateEditorLayers(textArea);
        if (direction > 0) RecordObservedAction("DuplicateLineDown");
    }

    private void EditorDeleteLines(AvaloniaEdit.Document.TextDocument doc, AvaloniaEdit.Editing.TextArea textArea)
    {
        if (EditorTextBox?.IsReadOnly == true) return;
        var (first, last) = EditorGetLineOperationRange(doc, textArea);
        if (first < 0) return;

        doc.UndoStack.StartUndoGroup();
        try
        {
            if (first == 1 && last >= doc.LineCount)
            {
                doc.Text = string.Empty;
            }
            else if (last >= doc.LineCount)
            {
                doc.Remove(doc.GetLineByNumber(first).Offset, doc.TextLength - doc.GetLineByNumber(first).Offset);
            }
            else
            {
                var start = doc.GetLineByNumber(first).Offset;
                var end = doc.GetLineByNumber(last + 1).Offset;
                doc.Remove(start, end - start);
            }
        }
        finally
        {
            doc.UndoStack.EndUndoGroup();
        }

        if (doc.TextLength == 0)
        {
            textArea.ClearSelection();
            SetCaretOffsetSafely(textArea.Caret, doc, 0);
        }
        else
        {
            var target = Math.Min(first, doc.LineCount);
            var line = doc.GetLineByNumber(target);
            SetCaretOffsetSafely(textArea.Caret, doc, Math.Clamp(line.Offset, 0, doc.TextLength));
        }

        EditorInvalidateEditorLayers(textArea);
        RecordObservedAction("DeleteLine");
    }

    private void EditorInsertLine(AvaloniaEdit.Document.TextDocument doc, AvaloniaEdit.Editing.TextArea textArea, bool below)
    {
        if (EditorTextBox?.IsReadOnly == true) return;
        var caret = textArea.Caret;
        if (caret is null) return;
        var line = doc.GetLineByOffset(Math.Clamp(caret.Offset, 0, doc.TextLength));
        var offset = below ? line.EndOffset : line.Offset;

        doc.UndoStack.StartUndoGroup();
        try
        {
            doc.Insert(offset, Environment.NewLine);
        }
        finally
        {
            doc.UndoStack.EndUndoGroup();
        }

        SetCaretOffsetSafely(caret, doc, offset + Environment.NewLine.Length);
        EditorInvalidateEditorLayers(textArea);
    }

    private Task EditorGoToLineAsync(AvaloniaEdit.Document.TextDocument doc, AvaloniaEdit.Editing.TextArea textArea)
    {
        ShowCommandPalette(prefix: ":");
        return Task.CompletedTask;
    }

    private void EditorSelectCurrentLine(AvaloniaEdit.Document.TextDocument document, AvaloniaEdit.Editing.TextArea textArea)
    {
        var line = document.GetLineByOffset(Math.Clamp(textArea.Caret.Offset, 0, document.TextLength));
        textArea.Selection = AvaloniaEdit.Editing.Selection.Create(textArea, line.Offset, line.Offset + line.TotalLength);
    }

    private bool _isHighlightCurrentLineEnabled = true;

    public bool IsHighlightCurrentLineEnabled => _isHighlightCurrentLineEnabled;

    private void EditorToggleHighlightCurrentLine()
    {
        _isHighlightCurrentLineEnabled = !_isHighlightCurrentLineEnabled;
        foreach (var editor in new[] { PrimaryEditorTextBox, SecondaryEditorTextBox })
        {
            var textView = editor?.TextArea?.TextView;
            if (textView is null) continue;
            textView.CurrentLineBackground = _isHighlightCurrentLineEnabled
                ? EditorBuildCurrentLineBrush()
                : null;
            textView.InvalidateLayer(KnownLayer.Background);
        }
        OnPropertyChanged(nameof(IsHighlightCurrentLineEnabled));
    }

    private Avalonia.Media.IBrush EditorBuildCurrentLineBrush()
    {
        var baseColor = GetTerminalThemeColor(EditorBackgroundBrush, Color.Parse("#121118"));
        var overlay = Color.FromArgb(
            (byte)0x16,
            (byte)Math.Min(baseColor.R + 0x18, 255),
            (byte)Math.Min(baseColor.G + 0x18, 255),
            (byte)Math.Min(baseColor.B + 0x18, 255));
        return new SolidColorBrush(overlay);
    }

    private TextEditor? GetEditorForKeyEvent(KeyEventArgs e)
    {
        if (e.Source is not Visual visual) return null;

        var ancestors = visual.GetSelfAndVisualAncestors();
        if (ancestors.Any(v => ReferenceEquals(v, SecondaryEditorTextBox) || ReferenceEquals(v, SecondaryEditorTextBox.TextArea)))
            return SecondaryEditorTextBox;
        if (ancestors.Any(v => ReferenceEquals(v, PrimaryEditorTextBox) || ReferenceEquals(v, PrimaryEditorTextBox.TextArea)))
            return PrimaryEditorTextBox;
        return null;
    }

    private bool IsEditorKeyEvent(KeyEventArgs e) => GetEditorForKeyEvent(e) is not null;

    private SmartSyntax _primarySmartSyntax = null!;
    private SmartSyntax _secondarySmartSyntax = null!;

    private void InitializeSmartSyntax()
    {
        _primarySmartSyntax = new SmartSyntax(
            new TextAreaSmartSyntaxSurface(PrimaryEditorTextBox.TextArea),
            () => CreateSmartSyntaxContext(PrimaryEditorTextBox));
        _secondarySmartSyntax = new SmartSyntax(
            new TextAreaSmartSyntaxSurface(SecondaryEditorTextBox.TextArea),
            () => CreateSmartSyntaxContext(SecondaryEditorTextBox));
    }

    private SmartSyntax GetSmartSyntax(TextEditor editor) =>
        ReferenceEquals(editor, SecondaryEditorTextBox) ? _secondarySmartSyntax : _primarySmartSyntax;

    private SmartSyntaxContext CreateSmartSyntaxContext(TextEditor editor)
    {
        var pane = ReferenceEquals(editor, SecondaryEditorTextBox) ? _secondaryEditorPane : _editorPane;
        var tab = pane.ActiveTab;
        var isUntitled = tab is null || tab.IsUntitled;
        var filePath = tab is { IsUntitled: false } ? tab.Path : null;
        var languageExtension = string.IsNullOrWhiteSpace(filePath) ? null : GetLanguageExtension(filePath);
        var isImagePreview = !string.IsNullOrWhiteSpace(filePath) && IsImagePreviewFile(filePath);
        return SmartSyntaxContextFactory.Create(
            filePath,
            isUntitled,
            isImagePreview,
            languageExtension,
            SmartSyntaxEnabled,
            InsertSpaces,
            TabSize);
    }

    private bool IsSmartSyntaxEnabledFor(TextEditor editor) =>
        CreateSmartSyntaxContext(editor).IsEnabled;

    private void ClosePendingSmartSyntaxUndoGroups()
    {
        _primarySmartSyntax.ClosePendingUndoGroup();
        _secondarySmartSyntax.ClosePendingUndoGroup();
    }

    private bool ToggleLineCommentForActiveEditor() =>
        ToggleLineCommentForActiveEditor(EditorTextBox);

    private bool ToggleLineCommentForActiveEditor(TextEditor editor)
    {
        if (editor.IsReadOnly)
            return false;
        if (!GetSmartSyntax(editor).ToggleLineComment())
            return false;
        RecordObservedAction("ToggleComment");
        return true;
    }

    private async Task HandleSmartPasteAsync(SmartSyntax smartSyntax, TextEditor editor, TextArea textArea)
    {
        if (editor.IsReadOnly) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null || textArea.Document is not { } document)
            return;

        var caret = textArea.Caret;
        var pane = ReferenceEquals(editor, SecondaryEditorTextBox) ? _secondaryEditorPane : _editorPane;
        var tab = pane.ActiveTab;
        var documentVersion = document.Version;
        var caretOffset = caret.Offset;
        var initialSelection = textArea.Selection;
        var selectedSegment = initialSelection.IsEmpty ? null : initialSelection.SurroundingSegment;
        var selectedText = selectedSegment is null ? null : initialSelection.GetText();

        string? text;
        try
        {
            text = await clipboard.TryGetTextAsync();
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Smart paste could not read the clipboard.", ex);
            return;
        }
        if (string.IsNullOrEmpty(text))
            return;

        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (editor.IsReadOnly ||
                    !ReferenceEquals(editor, GetEditorForTextInput(textArea)) ||
                    !ReferenceEquals(editor, EditorTextBox) ||
                    !ReferenceEquals(_activeEditorPane, pane) ||
                    !ReferenceEquals(pane.ActiveTab, tab) ||
                    !ReferenceEquals(editor.Document, document) ||
                    !ReferenceEquals(textArea.Document, document) ||
                    !ReferenceEquals(document.Version, documentVersion) ||
                    !ReferenceEquals(editor.TextArea, textArea) ||
                    !ReferenceEquals(textArea.Caret, caret) ||
                    caret.Offset != caretOffset)
                    return;

                var selection = textArea.Selection;
                if (selectedSegment is null)
                {
                    if (!selection.IsEmpty)
                        return;
                }
                else if (selection.IsEmpty || selection.SurroundingSegment is not { } currentSegment ||
                         currentSegment.Offset != selectedSegment.Offset || currentSegment.Length != selectedSegment.Length ||
                         !string.Equals(selection.GetText(), selectedText, StringComparison.Ordinal))
                {
                    return;
                }

                smartSyntax.HandlePaste(text);
            });
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Smart paste failed.", ex);
        }
    }

}
