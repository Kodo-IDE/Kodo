// Licensed under the GNU GPL-v3.0
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Kodo;

internal enum SmartSyntaxDocumentKind
{
    Code,
    Markdown,
    PlainText,
}

internal sealed record SmartSyntaxContext(
    bool IsEnabled,
    SmartSyntaxDocumentKind DocumentKind,
    bool InsertSpaces,
    int TabSize,
    bool BracketAutoCloseEnabled,
    string? LineCommentToken,
    LoadedExtension? LanguageExtension)
{
    public bool IsCode => DocumentKind == SmartSyntaxDocumentKind.Code;
    public string IndentUnit => InsertSpaces ? new string(' ', Math.Clamp(TabSize, 1, 16)) : "\t";
}

internal static class SmartSyntaxContextFactory
{
    public static bool IsPlainTextFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        var ext = System.IO.Path.GetExtension(filePath);
        return ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".text", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".log", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMarkdownFile(string? filePath, LoadedExtension? languageExtension = null)
    {
        if (KodoExtensionIds.IsMarkdown(languageExtension?.Id))
            return true;
        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        var ext = System.IO.Path.GetExtension(filePath);
        return ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
    }

    public static SmartSyntaxContext Create(
        string? filePath,
        bool isUntitled,
        bool isImagePreview,
        LoadedExtension? languageExtension,
        bool smartSyntaxEnabled,
        bool insertSpaces,
        int tabSize)
    {
        var kind = isUntitled || isImagePreview || IsPlainTextFile(filePath)
            ? SmartSyntaxDocumentKind.PlainText
            : IsMarkdownFile(filePath, languageExtension)
                ? SmartSyntaxDocumentKind.Markdown
                : SmartSyntaxDocumentKind.Code;
        var enabled = smartSyntaxEnabled &&
                      !isUntitled &&
                      !isImagePreview &&
                      !string.IsNullOrWhiteSpace(filePath) &&
                      kind != SmartSyntaxDocumentKind.PlainText;
        var bracketAutoCloseEnabled = languageExtension is null || !languageExtension.IsFeatureDisabled("bracketAutoClose");
        var commentToken = string.IsNullOrWhiteSpace(languageExtension?.CommentLine)
            ? null
            : languageExtension!.CommentLine;
        return new SmartSyntaxContext(
            enabled,
            kind,
            insertSpaces,
            tabSize,
            bracketAutoCloseEnabled,
            commentToken,
            languageExtension);
    }
}

internal readonly record struct SmartSyntaxSelection(int Offset, int Length)
{
    public int EndOffset => Offset + Length;
    public bool IsEmpty => Length == 0;
}

internal interface ISmartSyntaxSurface
{
    TextDocument? Document { get; }
    int CaretOffset { get; set; }
    SmartSyntaxSelection Selection { get; }
    void Select(int offset, int length);
}

internal sealed class TextAreaSmartSyntaxSurface : ISmartSyntaxSurface
{
    private readonly TextArea _textArea;

    public TextAreaSmartSyntaxSurface(TextArea textArea)
    {
        _textArea = textArea;
    }

    public TextDocument? Document => _textArea.Document;

    public int CaretOffset
    {
        get => _textArea.Caret.Offset;
        set
        {
            var document = _textArea.Document;
            var offset = document is null ? value : Math.Clamp(value, 0, document.TextLength);
            _textArea.Caret.Offset = offset;
            if (_textArea.Selection is { IsEmpty: false })
                _textArea.Selection = AvaloniaEdit.Editing.Selection.Create(_textArea, offset, offset);
            try { _textArea.Caret.BringCaretToView(); } catch { }
        }
    }

    public SmartSyntaxSelection Selection
    {
        get
        {
            var selection = _textArea.Selection;
            if (selection is null || selection.IsEmpty)
                return new SmartSyntaxSelection(_textArea.Caret.Offset, 0);
            var segment = selection.SurroundingSegment;
            return segment is null
                ? new SmartSyntaxSelection(_textArea.Caret.Offset, 0)
                : new SmartSyntaxSelection(segment.Offset, segment.Length);
        }
    }

    public void Select(int offset, int length)
    {
        var document = _textArea.Document;
        if (document is null)
            return;
        var start = Math.Clamp(offset, 0, document.TextLength);
        var end = Math.Clamp(offset + length, start, document.TextLength);
        _textArea.Selection = AvaloniaEdit.Editing.Selection.Create(_textArea, start, end);
    }
}

internal sealed class SmartSyntax
{
    private const char NoPendingCharacter = '\0';
    private static readonly Dictionary<char, char> PairOpenings = new()
    {
        { '(', ')' },
        { '[', ']' },
        { '{', '}' },
        { '"', '"' },
        { '\'', '\'' },
        { '`', '`' },
    };
    private static readonly Dictionary<char, char> ClosingToOpening = new()
    {
        { ')', '(' },
        { ']', '[' },
        { '}', '{' },
    };

    private readonly ISmartSyntaxSurface _surface;
    private readonly Func<SmartSyntaxContext> _contextProvider;
    private TextDocument? _pendingUndoDocument;
    private char _pendingOpenCharacter;
    private char _pendingCloseCharacter;

    public SmartSyntax(ISmartSyntaxSurface surface, Func<SmartSyntaxContext> contextProvider)
    {
        _surface = surface;
        _contextProvider = contextProvider;
    }

    public bool HandleTextEntering(string? text)
    {
        ClosePendingUndoGroup();
        var context = _contextProvider();
        if (!context.IsEnabled || !context.IsCode || !context.BracketAutoCloseEnabled)
            return false;
        if (string.IsNullOrEmpty(text) || text.Length != 1)
            return false;

        var document = _surface.Document;
        if (document is null)
            return false;

        var ch = text[0];
        var selection = _surface.Selection;
        if (!selection.IsEmpty)
        {
            if (!PairOpenings.TryGetValue(ch, out var selectionClosing) || IsSelectionMasked(document, selection, context))
                return false;
            return WrapSelection(document, ch, selectionClosing, selection);
        }

        var offset = Math.Clamp(_surface.CaretOffset, 0, document.TextLength);
        var caretMasked = IsCaretMasked(document, context, offset);
        if (ch is ')' or ']' or '}')
        {
            if (caretMasked)
                return false;
            if (ch == '}' && AlignClosingDelimiterBeforeInsert(document, context, offset))
                offset = Math.Clamp(_surface.CaretOffset, 0, document.TextLength);

            if (offset < document.TextLength && document.GetCharAt(offset) == ch)
            {
                ClosePendingUndoGroup();
                _surface.CaretOffset = offset + 1;
                return true;
            }
            return false;
        }

        if (IsQuoteCharacter(ch) &&
            offset < document.TextLength &&
            document.GetCharAt(offset) == ch &&
            CanSkipQuote(document, context, offset, ch))
        {
            _surface.CaretOffset = offset + 1;
            return true;
        }

        if (!PairOpenings.TryGetValue(ch, out var closing))
            return false;
        if (caretMasked)
            return false;
        if (IsQuoteCharacter(ch) && !CanAutoPairQuote(document, offset))
            return false;
        if (closing != ch && offset < document.TextLength && document.GetCharAt(offset) == closing)
            return false;

        BeginPendingUndo(document, ch, closing);
        return false;
    }

    public void HandleTextEntered(string? text)
    {
        try
        {
            var document = _surface.Document;
            if (document is null ||
                _pendingUndoDocument is null ||
                !ReferenceEquals(document, _pendingUndoDocument) ||
                string.IsNullOrEmpty(text) ||
                text.Length != 1 ||
                _pendingOpenCharacter == NoPendingCharacter ||
                text[0] != _pendingOpenCharacter ||
                _pendingCloseCharacter == NoPendingCharacter)
            {
                return;
            }

            var offset = Math.Clamp(_surface.CaretOffset, 0, document.TextLength);
            if (offset <= 0 || offset > document.TextLength || document.GetCharAt(offset - 1) != _pendingOpenCharacter)
                return;

            document.Insert(offset, _pendingCloseCharacter.ToString());
            _surface.CaretOffset = offset;
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            KodoDiagnostics.LogDebug("SmartSyntax.HandleTextEntered: visual line race suppressed.", ex);
        }
        finally
        {
            ClosePendingUndoGroup();
        }
    }

    public bool HandleEnter()
    {
        ClosePendingUndoGroup();
        var context = _contextProvider();
        if (!context.IsEnabled || context.DocumentKind == SmartSyntaxDocumentKind.PlainText)
            return false;

        var document = _surface.Document;
        if (document is null)
            return false;

        var selection = _surface.Selection;
        var start = selection.IsEmpty ? ClampOffset(document, _surface.CaretOffset) : ClampOffset(document, selection.Offset);
        var end = selection.IsEmpty ? start : Math.Clamp(selection.EndOffset, start, document.TextLength);
        var startLine = document.GetLineByOffset(start);
        var endLine = document.GetLineByOffset(end);
        var textBeforeCaret = document.GetText(startLine.Offset, start - startLine.Offset);
        var textAfterCaret = document.GetText(end, endLine.EndOffset - end);
        var indent = SmartSyntaxText.GetLeadingWhitespace(textBeforeCaret);
        var trimmedBefore = textBeforeCaret.TrimEnd();
        var closingOffset = 0;
        while (closingOffset < textAfterCaret.Length &&
               char.IsWhiteSpace(textAfterCaret[closingOffset]) &&
               textAfterCaret[closingOffset] is not '\r' and not '\n')
        {
            closingOffset++;
        }

        var trimmedAfter = textAfterCaret[closingOffset..];
        var closingChar = trimmedAfter.Length > 0 && trimmedAfter[0] is ')' or ']' or '}'
            ? trimmedAfter[0]
            : NoPendingCharacter;
        bool[]? masked = context.IsCode ? InsightEngine.GetMaskedPositions(document.Text, context.LanguageExtension) : null;
        var triggerOffset = trimmedBefore.Length > 0 ? startLine.Offset + trimmedBefore.Length - 1 : -1;
        var triggerMasked = triggerOffset >= 0 && IsMaskedAt(masked, triggerOffset);
        var newLine = SmartSyntaxText.GetNewLine(document, start);
        var indentUnit = context.IndentUnit;
        var structuredBlock = context.IsCode &&
                              !triggerMasked &&
                              closingChar != NoPendingCharacter &&
                              trimmedBefore.Length > 0 &&
                              PairOpenings.TryGetValue(trimmedBefore[^1], out var pairClosing) &&
                              pairClosing == closingChar &&
                              closingChar is ')' or ']' or '}';
        string inserted;
        int caretOffset;
        int editStart = start;
        int editLength = end - start;

        if (structuredBlock)
        {
            inserted = newLine + indent + indentUnit + newLine + indent;
            if (selection.IsEmpty && trimmedBefore.Length > 0)
            {
                editStart = startLine.Offset + trimmedBefore.Length;
                editLength = (end - editStart) + closingOffset;
                caretOffset = editStart + newLine.Length + indent.Length + indentUnit.Length;
            }
            else
            {
                caretOffset = start + newLine.Length + indent.Length + indentUnit.Length;
            }
        }
        else if (context.IsCode && !triggerMasked && closingChar != NoPendingCharacter)
        {
            var closingIndent = FindMatchingOpeningIndent(document, start - 1, closingChar, context) ??
                                SmartSyntaxText.RemoveOneIndentUnit(indent, context);
            inserted = newLine + closingIndent;
            if (selection.IsEmpty && string.IsNullOrWhiteSpace(textBeforeCaret))
            {
                editStart = startLine.Offset;
                editLength = start - startLine.Offset;
                caretOffset = editStart + inserted.Length;
            }
            else
            {
                caretOffset = start + inserted.Length;
            }
        }
        else
        {
            var extraIndent = context.IsCode && !triggerMasked && ShouldIncreaseIndentAfter(trimmedBefore)
                ? indentUnit
                : string.Empty;
            inserted = newLine + indent + extraIndent;
            caretOffset = start + inserted.Length;
        }

        try
        {
            RunInUndoGroup(document, () =>
            {
                document.Replace(editStart, editLength, inserted);
                _surface.CaretOffset = caretOffset;
            });
            return true;
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            KodoDiagnostics.LogDebug("SmartSyntax.HandleEnter: visual line race suppressed.", ex);
            return false;
        }
    }

    public bool HandleBackspace()
    {
        ClosePendingUndoGroup();
        var context = _contextProvider();
        if (!context.IsEnabled || !context.IsCode)
            return false;

        var document = _surface.Document;
        if (document is null || !_surface.Selection.IsEmpty)
            return false;

        var offset = ClampOffset(document, _surface.CaretOffset);
        if (offset <= 0 || offset >= document.TextLength)
            return false;

        var opening = document.GetCharAt(offset - 1);
        if (!PairOpenings.TryGetValue(opening, out var closing) || document.GetCharAt(offset) != closing)
            return false;
        var masked = InsightEngine.GetMaskedPositions(document.Text, context.LanguageExtension);
        if (IsMaskedAt(masked, offset - 1) || IsMaskedAt(masked, offset))
            return false;

        try
        {
            RunInUndoGroup(document, () =>
            {
                document.Remove(offset - 1, 2);
                _surface.CaretOffset = offset - 1;
            });
            return true;
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            KodoDiagnostics.LogDebug("SmartSyntax.HandleBackspace: visual line race suppressed.", ex);
            return false;
        }
    }

    public bool HandleTab()
    {
        ClosePendingUndoGroup();
        var context = _contextProvider();
        if (!context.IsEnabled || context.DocumentKind == SmartSyntaxDocumentKind.PlainText)
            return false;

        var document = _surface.Document;
        if (document is null)
            return false;

        var selection = _surface.Selection;
        if (selection.IsEmpty)
        {
            var offset = ClampOffset(document, _surface.CaretOffset);
            try
            {
                RunInUndoGroup(document, () =>
                {
                    document.Insert(offset, context.IndentUnit);
                    _surface.CaretOffset = offset + context.IndentUnit.Length;
                });
            }
            catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
            {
                KodoDiagnostics.LogDebug("SmartSyntax.HandleTab: visual line race suppressed.", ex);
            }
            return true;
        }

        return IndentSelectedLines(document, context, selection);
    }

    public bool HandleOutdent()
    {
        ClosePendingUndoGroup();
        var context = _contextProvider();
        if (!context.IsEnabled || context.DocumentKind == SmartSyntaxDocumentKind.PlainText)
            return false;

        var document = _surface.Document;
        if (document is null)
            return false;

        var selection = _surface.Selection;
        if (selection.IsEmpty)
        {
            var offset = ClampOffset(document, _surface.CaretOffset);
            var line = document.GetLineByOffset(offset);
            var lineText = document.GetText(line);
            var caretColumn = Math.Clamp(offset - line.Offset, 0, lineText.Length);
            var removable = SmartSyntaxText.GetOutdentLength(lineText.AsSpan(0, caretColumn), context);
            if (removable <= 0)
                return true;

            try
            {
                RunInUndoGroup(document, () =>
                {
                    document.Remove(line.Offset, removable);
                    _surface.CaretOffset = offset <= line.Offset + removable ? line.Offset : offset - removable;
                });
            }
            catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
            {
                KodoDiagnostics.LogDebug("SmartSyntax.HandleOutdent: visual line race suppressed.", ex);
            }
            return true;
        }

        return OutdentSelectedLines(document, context, selection);
    }

    public bool HandlePaste(string? text)
    {
        ClosePendingUndoGroup();
        var context = _contextProvider();
        if (!context.IsEnabled || context.DocumentKind == SmartSyntaxDocumentKind.PlainText || string.IsNullOrEmpty(text))
            return false;

        var document = _surface.Document;
        if (document is null)
            return false;

        var selection = _surface.Selection;
        var insertionStart = selection.IsEmpty ? ClampOffset(document, _surface.CaretOffset) : ClampOffset(document, selection.Offset);
        var selectionLength = selection.IsEmpty ? 0 : Math.Clamp(selection.Length, 0, document.TextLength - insertionStart);
        var newLine = SmartSyntaxText.GetNewLine(document, insertionStart);
        var normalized = SmartSyntaxText.NormalizeLineEndings(text);
        var insertionText = context.IsCode
            ? ReindentPastedText(normalized, document, insertionStart, newLine)
            : normalized.Replace("\n", newLine, StringComparison.Ordinal);

        try
        {
            RunInUndoGroup(document, () =>
            {
                if (selectionLength > 0)
                    document.Replace(insertionStart, selectionLength, insertionText);
                else
                    document.Insert(insertionStart, insertionText);
                _surface.CaretOffset = insertionStart + insertionText.Length;
            });
            return true;
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            KodoDiagnostics.LogDebug("SmartSyntax.HandlePaste: visual line race suppressed.", ex);
            return false;
        }
    }

    public bool ToggleLineComment()
    {
        ClosePendingUndoGroup();
        var context = _contextProvider();
        if (!context.IsEnabled ||
            !context.IsCode ||
            string.IsNullOrWhiteSpace(context.LineCommentToken))
        {
            return false;
        }

        var document = _surface.Document;
        if (document is null)
            return false;

        var token = context.LineCommentToken!;
        var selection = _surface.Selection;
        var selected = !selection.IsEmpty;
        var (first, last) = selected
            ? GetSelectedLineRange(document, selection)
            : GetCaretLineRange(document, _surface.CaretOffset);
        if (first < 1 || last < first)
            return false;

        var firstLine = document.GetLineByNumber(first);
        var lastLine = document.GetLineByNumber(last);
        var rangeStart = firstLine.Offset;
        var sourceLength = lastLine.EndOffset - rangeStart;
        if (sourceLength <= 0)
            return false;

        var sourceText = document.GetText(rangeStart, sourceLength);
        var lines = new List<(int LocalStart, string Text, string Delimiter)>();
        var hasNonWhitespace = false;
        var allCommented = true;
        var lineStart = 0;
        while (lineStart < sourceText.Length)
        {
            var lineEnd = lineStart;
            while (lineEnd < sourceText.Length && sourceText[lineEnd] is not '\r' and not '\n')
                lineEnd++;
            var delimiterStart = lineEnd;
            if (lineEnd < sourceText.Length)
            {
                var delimiterLength = sourceText[lineEnd] == '\r' &&
                                      lineEnd + 1 < sourceText.Length &&
                                      sourceText[lineEnd + 1] == '\n'
                    ? 2
                    : 1;
                lineEnd += delimiterLength;
            }
            var line = sourceText[lineStart..delimiterStart];
            var delimiter = sourceText[delimiterStart..lineEnd];
            lines.Add((lineStart, line, delimiter));
            if (!string.IsNullOrWhiteSpace(line))
            {
                hasNonWhitespace = true;
                var indent = SmartSyntaxText.GetLeadingWhitespace(line);
                if (!line[indent.Length..].StartsWith(token, StringComparison.Ordinal))
                    allCommented = false;
            }
            lineStart = lineEnd;
        }

        if (!hasNonWhitespace)
            return false;

        var originalCaretOffset = ClampOffset(document, _surface.CaretOffset);
        var mappedCaretOffset = originalCaretOffset;
        var changed = false;
        var builder = new StringBuilder(sourceText.Length);
        foreach (var (localStart, line, delimiter) in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                builder.Append(line).Append(delimiter);
                continue;
            }

            var indent = SmartSyntaxText.GetLeadingWhitespace(line);
            var content = line[indent.Length..];
            if (allCommented)
            {
                var removed = content.StartsWith(token, StringComparison.Ordinal) ? token.Length : 0;
                if (removed > 0 && removed < content.Length && content[removed] == ' ')
                    removed++;
                builder.Append(indent).Append(content[removed..]).Append(delimiter);
                changed |= removed > 0;
                if (!selected && localStart == 0 && removed > 0)
                {
                    var removalStart = rangeStart + indent.Length;
                    var removalEnd = removalStart + removed;
                    mappedCaretOffset = originalCaretOffset >= removalEnd
                        ? originalCaretOffset - removed
                        : originalCaretOffset > removalStart ? removalStart : originalCaretOffset;
                }
            }
            else if (content.StartsWith(token, StringComparison.Ordinal))
            {
                builder.Append(line).Append(delimiter);
            }
            else
            {
                builder.Append(indent).Append(token).Append(' ').Append(content).Append(delimiter);
                changed = true;
                if (!selected && localStart == 0 && originalCaretOffset >= rangeStart + indent.Length)
                    mappedCaretOffset = originalCaretOffset + token.Length + 1;
            }
        }

        if (!changed)
            return false;

        var newText = builder.ToString();
        try
        {
            RunInUndoGroup(document, () =>
            {
                document.Replace(rangeStart, sourceLength, newText);
                if (selected)
                    _surface.Select(rangeStart, newText.Length);
                else
                    _surface.CaretOffset = mappedCaretOffset;
            });
            return true;
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            KodoDiagnostics.LogDebug("SmartSyntax.ToggleLineComment: visual line race suppressed.", ex);
            return false;
        }
    }

    public void ClosePendingUndoGroup()
    {
        if (_pendingUndoDocument is not { } document)
            return;
        _pendingUndoDocument = null;
        _pendingOpenCharacter = NoPendingCharacter;
        _pendingCloseCharacter = NoPendingCharacter;
        try { document.UndoStack.EndUndoGroup(); } catch { }
    }

    private void BeginPendingUndo(TextDocument document, char openCharacter, char closeCharacter)
    {
        ClosePendingUndoGroup();
        document.UndoStack.StartUndoGroup();
        _pendingUndoDocument = document;
        _pendingOpenCharacter = openCharacter;
        _pendingCloseCharacter = closeCharacter;
    }

    private bool WrapSelection(TextDocument document, char opening, char closing, SmartSyntaxSelection selection)
    {
        var start = ClampOffset(document, selection.Offset);
        var length = Math.Clamp(selection.Length, 0, document.TextLength - start);
        if (length <= 0)
            return false;
        var selectedText = document.GetText(start, length);
        try
        {
            RunInUndoGroup(document, () =>
            {
                document.Replace(start, length, $"{opening}{selectedText}{closing}");
                _surface.CaretOffset = start + selectedText.Length + 1;
            });
            return true;
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            KodoDiagnostics.LogDebug("SmartSyntax.WrapSelection: visual line race suppressed.", ex);
            return false;
        }
    }

    private bool AlignClosingDelimiterBeforeInsert(TextDocument document, SmartSyntaxContext context, int offset)
    {
        var line = document.GetLineByOffset(offset);
        var lineText = document.GetText(line);
        var caretColumn = Math.Clamp(offset - line.Offset, 0, lineText.Length);
        var textBeforeCaret = lineText[..caretColumn];
        if (textBeforeCaret.Length == 0 || !string.IsNullOrWhiteSpace(textBeforeCaret))
            return false;

        var alignedIndent = FindMatchingOpeningIndent(document, offset - 1, '}', context) ??
                            SmartSyntaxText.RemoveOneIndentUnit(textBeforeCaret, context);
        if (string.Equals(alignedIndent, textBeforeCaret, StringComparison.Ordinal))
            return false;

        try
        {
            BeginPendingUndo(document, NoPendingCharacter, NoPendingCharacter);
            document.Replace(line.Offset, textBeforeCaret.Length, alignedIndent);
            _surface.CaretOffset = line.Offset + alignedIndent.Length;
            return true;
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            ClosePendingUndoGroup();
            KodoDiagnostics.LogDebug("SmartSyntax.AlignClosingDelimiter: visual line race suppressed.", ex);
            return false;
        }
    }

    private bool IndentSelectedLines(TextDocument document, SmartSyntaxContext context, SmartSyntaxSelection selection)
    {
        var (first, last) = GetSelectedLineRange(document, selection);
        if (first < 1)
            return true;
        var firstLine = document.GetLineByNumber(first);
        var lastLine = document.GetLineByNumber(last);
        var startOffset = firstLine.Offset;
        var sourceLength = lastLine.EndOffset - startOffset;
        if (sourceLength <= 0)
            return true;
        var sourceText = document.GetText(startOffset, sourceLength);
        var builder = new StringBuilder(sourceText.Length + context.IndentUnit.Length * (last - first + 1));
        var changed = false;
        var lineStart = 0;
        while (lineStart < sourceText.Length)
        {
            var lineEnd = lineStart;
            while (lineEnd < sourceText.Length && sourceText[lineEnd] is not '\r' and not '\n')
                lineEnd++;
            var lineLength = lineEnd - lineStart;
            if (lineLength > 0 && !sourceText.AsSpan(lineStart, lineLength).IsWhiteSpace())
            {
                builder.Append(context.IndentUnit);
                changed = true;
            }
            builder.Append(sourceText, lineStart, lineLength);
            if (lineEnd < sourceText.Length)
            {
                var delimiterLength = sourceText[lineEnd] == '\r' &&
                                      lineEnd + 1 < sourceText.Length &&
                                      sourceText[lineEnd + 1] == '\n'
                    ? 2
                    : 1;
                builder.Append(sourceText, lineEnd, delimiterLength);
                lineStart = lineEnd + delimiterLength;
            }
            else
            {
                lineStart = sourceText.Length;
            }
        }

        if (!changed)
            return true;

        var newText = builder.ToString();
        try
        {
            RunInUndoGroup(document, () =>
            {
                document.Replace(startOffset, sourceLength, newText);
                _surface.Select(startOffset, newText.Length);
            });
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            KodoDiagnostics.LogDebug("SmartSyntax.IndentSelectedLines: visual line race suppressed.", ex);
        }
        return true;
    }

    private bool OutdentSelectedLines(TextDocument document, SmartSyntaxContext context, SmartSyntaxSelection selection)
    {
        var (first, last) = GetSelectedLineRange(document, selection);
        if (first < 1)
            return true;
        var firstLine = document.GetLineByNumber(first);
        var lastLine = document.GetLineByNumber(last);
        var startOffset = firstLine.Offset;
        var sourceLength = lastLine.EndOffset - startOffset;
        if (sourceLength <= 0)
            return true;
        var sourceText = document.GetText(startOffset, sourceLength);
        var builder = new StringBuilder(sourceText.Length);
        var changed = false;
        var lineStart = 0;
        while (lineStart < sourceText.Length)
        {
            var lineEnd = lineStart;
            while (lineEnd < sourceText.Length && sourceText[lineEnd] is not '\r' and not '\n')
                lineEnd++;
            var line = sourceText.AsSpan(lineStart, lineEnd - lineStart);
            var removable = SmartSyntaxText.GetOutdentLength(line, context);
            builder.Append(line[removable..]);
            changed |= removable > 0;
            if (lineEnd < sourceText.Length)
            {
                var delimiterLength = sourceText[lineEnd] == '\r' &&
                                      lineEnd + 1 < sourceText.Length &&
                                      sourceText[lineEnd + 1] == '\n'
                    ? 2
                    : 1;
                builder.Append(sourceText, lineEnd, delimiterLength);
                lineStart = lineEnd + delimiterLength;
            }
            else
            {
                lineStart = sourceText.Length;
            }
        }

        if (!changed)
            return true;

        var newText = builder.ToString();
        try
        {
            RunInUndoGroup(document, () =>
            {
                document.Replace(startOffset, sourceLength, newText);
                _surface.Select(startOffset, newText.Length);
            });
        }
        catch (ArgumentException ex) when (SmartSyntaxText.IsVisualLineRace(ex))
        {
            KodoDiagnostics.LogDebug("SmartSyntax.OutdentSelectedLines: visual line race suppressed.", ex);
        }
        return true;
    }

    private string ReindentPastedText(string normalized, TextDocument document, int offset, string newLine)
    {
        var pasteLines = normalized.Split('\n');
        if (pasteLines.Length <= 1)
            return normalized;

        var line = document.GetLineByOffset(ClampOffset(document, offset));
        var lineText = document.GetText(line);
        var caretColumn = Math.Clamp(offset - line.Offset, 0, lineText.Length);
        var textBeforeCaret = lineText[..caretColumn];
        var baseIndent = SmartSyntaxText.GetLeadingWhitespace(textBeforeCaret);
        if (baseIndent.Length == 0)
            return string.Join(newLine, pasteLines);

        var caretInsideIndent = textBeforeCaret.Length == baseIndent.Length;
        var firstNonEmptyIndex = Array.FindIndex(pasteLines, static value => !string.IsNullOrWhiteSpace(value));
        if (firstNonEmptyIndex < 0)
            return string.Join(newLine, pasteLines);

        var commonIndent = SmartSyntaxText.GetLeadingWhitespace(pasteLines[firstNonEmptyIndex]);
        for (var index = firstNonEmptyIndex + 1; index < pasteLines.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(pasteLines[index]))
                continue;
            commonIndent = SmartSyntaxText.GetSharedIndent(commonIndent, SmartSyntaxText.GetLeadingWhitespace(pasteLines[index]));
            if (commonIndent.Length == 0)
                break;
        }

        var firstLineIndex = caretInsideIndent ? 0 : 1;
        for (var index = firstLineIndex; index < pasteLines.Length; index++)
        {
            var trimmedLine = pasteLines[index];
            if (trimmedLine.Length == 0)
                continue;
            if (commonIndent.Length > 0 && trimmedLine.StartsWith(commonIndent, StringComparison.Ordinal))
                trimmedLine = trimmedLine[commonIndent.Length..];
            pasteLines[index] = index == 0 && caretInsideIndent ? trimmedLine : baseIndent + trimmedLine;
        }
        return string.Join(newLine, pasteLines);
    }

    private static bool CanAutoPairQuote(TextDocument document, int offset)
    {
        if (offset > 0 && IsWordCharacter(document.GetCharAt(offset - 1)))
            return false;
        if (offset < document.TextLength && IsWordCharacter(document.GetCharAt(offset)))
            return false;
        if (offset < document.TextLength && IsQuoteCharacter(document.GetCharAt(offset)))
            return false;
        return true;
    }

    private static bool CanSkipQuote(TextDocument document, SmartSyntaxContext context, int offset, char quote)
    {
        if (offset > 0 && document.GetCharAt(offset - 1) == quote)
            return true;
        return IsCaretMasked(document, context, offset);
    }

    private static bool IsWordCharacter(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    private static bool IsQuoteCharacter(char ch) => ch is '"' or '\'' or '`';

    private static bool ShouldIncreaseIndentAfter(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        return text.EndsWith(":", StringComparison.Ordinal) ||
               text.EndsWith("{", StringComparison.Ordinal) ||
               text.EndsWith("[", StringComparison.Ordinal) ||
               text.EndsWith("(", StringComparison.Ordinal) ||
               text.EndsWith("=>", StringComparison.Ordinal) ||
               text.EndsWith(" then", StringComparison.OrdinalIgnoreCase) ||
               text.EndsWith(" do", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FindMatchingOpeningIndent(
        TextDocument document,
        int scanFrom,
        char closingChar,
        SmartSyntaxContext context)
    {
        if (!ClosingToOpening.TryGetValue(closingChar, out var openingChar))
            return null;
        var text = document.Text;
        if (text.Length == 0 || scanFrom < 0)
            return null;
        var masked = InsightEngine.GetMaskedPositions(text, context.LanguageExtension);
        var depth = 0;
        for (var index = Math.Min(scanFrom, text.Length - 1); index >= 0; index--)
        {
            var ch = text[index];
            if (ch != openingChar && ch != closingChar)
                continue;
            if (IsMaskedAt(masked, index))
                continue;
            if (ch == closingChar)
            {
                depth++;
                continue;
            }
            if (depth == 0)
            {
                var line = document.GetLineByOffset(index);
                return SmartSyntaxText.GetLeadingWhitespace(document.GetText(line));
            }
            depth--;
        }
        return null;
    }

    private static bool IsCaretMasked(TextDocument document, SmartSyntaxContext context, int offset)
    {
        var text = document.Text;
        if (text.Length == 0)
            return false;
        var masked = InsightEngine.GetMaskedPositions(text, context.LanguageExtension);
        var clamped = Math.Clamp(offset, 0, text.Length);
        if (clamped > 0 && IsMaskedAt(masked, clamped - 1))
            return true;
        if (clamped < text.Length && IsMaskedAt(masked, clamped))
            return true;
        if (clamped > 0 && clamped < text.Length)
        {
            var previous = text[clamped - 1];
            if (IsQuoteCharacter(previous) && text[clamped] == previous && !IsEscaped(text, clamped - 1))
                return true;
        }
        return false;
    }

    private static bool IsSelectionMasked(TextDocument document, SmartSyntaxSelection selection, SmartSyntaxContext context)
    {
        if (selection.IsEmpty)
            return IsCaretMasked(document, context, selection.Offset);
        var text = document.Text;
        if (text.Length == 0)
            return false;
        var masked = InsightEngine.GetMaskedPositions(text, context.LanguageExtension);
        return IsMaskedAt(masked, selection.Offset) ||
               IsMaskedAt(masked, selection.Offset + selection.Length - 1);
    }

    private static bool IsEscaped(string text, int index)
    {
        var backslashes = 0;
        for (var scan = index - 1; scan >= 0 && text[scan] == '\\'; scan--)
            backslashes++;
        return backslashes % 2 == 1;
    }

    private static bool IsMaskedAt(bool[]? maskedPositions, int index) =>
        maskedPositions is not null &&
        index >= 0 &&
        index < maskedPositions.Length &&
        maskedPositions[index];

    private static int ClampOffset(TextDocument document, int offset) => Math.Clamp(offset, 0, document.TextLength);

    private static (int First, int Last) GetSelectedLineRange(TextDocument document, SmartSyntaxSelection selection)
    {
        var startOffset = ClampOffset(document, selection.Offset);
        var endOffset = ClampOffset(document, selection.EndOffset);
        var lastOffset = endOffset > startOffset && document.GetCharAt(endOffset - 1) is '\r' or '\n'
            ? endOffset - 1
            : endOffset;
        var first = document.GetLineByOffset(startOffset).LineNumber;
        var last = document.GetLineByOffset(lastOffset).LineNumber;
        return (first, last);
    }

    private static (int First, int Last) GetCaretLineRange(TextDocument document, int caretOffset)
    {
        var line = document.GetLineByOffset(ClampOffset(document, caretOffset));
        return (line.LineNumber, line.LineNumber);
    }

    private static bool RunInUndoGroup(TextDocument document, Action action)
    {
        document.UndoStack.StartUndoGroup();
        try
        {
            action();
            return true;
        }
        finally
        {
            try { document.UndoStack.EndUndoGroup(); } catch { }
        }
    }
}

internal static class SmartSyntaxText
{
    public static string GetLeadingWhitespace(string text)
    {
        var length = 0;
        while (length < text.Length && char.IsWhiteSpace(text[length]) && text[length] is not '\r' and not '\n')
            length++;
        return text[..length];
    }

    public static string GetNewLine(TextDocument document, int offset)
    {
        if (document.TextLength == 0 || document.LineCount == 0)
            return Environment.NewLine;
        var line = document.GetLineByOffset(Math.Clamp(offset, 0, document.TextLength));
        for (var number = line.LineNumber; number >= 1; number--)
        {
            var candidate = document.GetLineByNumber(number);
            if (candidate.DelimiterLength > 0)
                return document.GetText(candidate.EndOffset, candidate.DelimiterLength);
        }
        for (var number = line.LineNumber + 1; number <= document.LineCount; number++)
        {
            var candidate = document.GetLineByNumber(number);
            if (candidate.DelimiterLength > 0)
                return document.GetText(candidate.EndOffset, candidate.DelimiterLength);
        }
        return Environment.NewLine;
    }

    public static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    public static string GetSharedIndent(string left, string right)
    {
        var max = Math.Min(left.Length, right.Length);
        var length = 0;
        while (length < max && left[length] == right[length])
            length++;
        return left[..length];
    }

    public static string RemoveOneIndentUnit(string indent, SmartSyntaxContext context)
    {
        var indentUnit = context.IndentUnit;
        if (indent.EndsWith(indentUnit, StringComparison.Ordinal))
            return indent[..^indentUnit.Length];
        return indent.Length > 0 ? indent[..^1] : indent;
    }

    public static int GetOutdentLength(ReadOnlySpan<char> lineText, SmartSyntaxContext context)
    {
        if (lineText.IsEmpty)
            return 0;
        var indentUnit = context.IndentUnit;
        if (indentUnit.Length > 0 && lineText.StartsWith(indentUnit.AsSpan(), StringComparison.Ordinal))
            return indentUnit.Length;
        if (lineText[0] == '\t')
            return 1;
        var maxSpaces = Math.Min(Math.Max(1, context.TabSize), lineText.Length);
        var spaces = 0;
        while (spaces < maxSpaces && lineText[spaces] == ' ')
            spaces++;
        return spaces;
    }

    public static bool IsVisualLineRace(ArgumentException exception) =>
        exception.Message.Contains("visual line", StringComparison.OrdinalIgnoreCase);
}
