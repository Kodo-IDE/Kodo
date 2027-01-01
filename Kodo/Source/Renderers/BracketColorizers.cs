// Licensed under the GNU GPL-v3.0
using Avalonia.Media;
using AvaloniaEdit.Rendering;
using Kodo.Editor;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Kodo;

public sealed class RainbowBracketColorizer : DocumentColorizingTransformer
{
    private static bool IsOpeningBracket(char value) => value is '(' or '[' or '{';

    private static bool TryGetOpeningBracket(char value, out char opening)
    {
        opening = value switch
        {
            ')' => '(',
            ']' => '[',
            '}' => '{',
            _ => '\0'
        };
        return opening != '\0';
    }

    private static readonly IBrush[] RainbowBrushes =
    [
        KodoDesignTokens.BracketYellowBrush,
        KodoDesignTokens.BracketTypeBrush,
        KodoDesignTokens.BracketControlBrush,
        KodoDesignTokens.BracketKeywordBrush,
        KodoDesignTokens.TokenCyanBrush,
        KodoDesignTokens.TokenGoldBrush
    ];

    private readonly AsyncDocumentSnapshot<ParseSnapshot> _snapshot = new();
    private string _commentLine = "//";
    private string _commentBlockStart = "/*";
    private string _commentBlockEnd = "*/";
    private string[] _stringDelimiters = ["\"", "'"];
    private string[] _multiLineStringDelimiters = [];
    private bool _isBatch;
    private BracketParseConfiguration _parseConfiguration = new("//", "/*", "*/", ["\"", "'"], []);

    private sealed record BracketParseConfiguration(
        string CommentLine,
        string CommentBlockStart,
        string CommentBlockEnd,
        string[] StringDelimiters,
        string[] MultiLineStringDelimiters);

    public bool IsEnabled { get; set; } = true;

    private static bool IsMarkupLikeExtension(LoadedExtension ext) =>
        ext.CommentBlockStart == "<!--" ||
        ext.Extensions.Any(e =>
            string.Equals(e, ".html", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e, ".htm", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e, ".xml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e, ".svg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e, ".xaml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e, ".axaml", StringComparison.OrdinalIgnoreCase));

    public void UpdateSyntax(LoadedExtension? extension)
    {
        if (extension is null)
        {
            IsEnabled = false;
            _commentLine = "//";
            _commentBlockStart = "/*";
            _commentBlockEnd = "*/";
            _stringDelimiters = ["\"", "'"];
            _multiLineStringDelimiters = [];
            _isBatch = false;
        }
        else if (IsMarkupLikeExtension(extension))
        {
            IsEnabled = false;
            _commentLine = extension.CommentLine;
            _commentBlockStart = extension.CommentBlockStart;
            _commentBlockEnd = extension.CommentBlockEnd;
            _stringDelimiters = extension.StringDelimiters
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct()
                .ToArray();
            _multiLineStringDelimiters = extension.MultiLineStringDelimiters
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct()
                .ToArray();
            _isBatch = false;
        }
        else
        {
            IsEnabled = true;
            _commentLine = extension.CommentLine;
            _commentBlockStart = extension.CommentBlockStart;
            _commentBlockEnd = extension.CommentBlockEnd;
            _stringDelimiters = extension.StringDelimiters
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct()
                .ToArray();
            _multiLineStringDelimiters = extension.MultiLineStringDelimiters
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct()
                .ToArray();
            _isBatch = extension.Extensions.Any(ext => string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase)) ||
                       extension.Id.IndexOf("batch", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        _parseConfiguration = new BracketParseConfiguration(
            _commentLine,
            _commentBlockStart,
            _commentBlockEnd,
            _stringDelimiters,
            _multiLineStringDelimiters);
        InvalidateCache();
    }

    private static readonly Regex BatchEchoPattern = new(
        @"^\s*@?echo[\.:\(]?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex BatchLabelPattern = new(
        @"^\s*::",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex BatchRemPattern = new(
        @"^\s*rem\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));

    private char[] _lineStack = new char[64];
    private int _lineStackCount;

    public void InvalidateCache()
    {
        _snapshot.Invalidate();
    }

    protected override void ColorizeLine(AvaloniaEdit.Document.DocumentLine line)
    {
        if (!IsEnabled)
            return;

        var document = CurrentContext.Document;
        if (document is null || line.Length <= 0 || line.Length > PerformanceBudget.MaximumCustomColorizationLineLength)
            return;
        if (document.TextLength > PerformanceBudget.ViewportCullThreshold)
        {
            var tv = CurrentContext.TextView;
            if (tv != null && tv.VisualLinesValid && tv.VisualLines.Count > 0)
            {
                var first = tv.VisualLines[0].FirstDocumentLine.LineNumber;
                var last = tv.VisualLines[^1].FirstDocumentLine.LineNumber;
                if (line.LineNumber < first || line.LineNumber > last)
                    return;
            }
        }

        var textView = CurrentContext.TextView;
        var configuration = _parseConfiguration;
        var snapshot = _snapshot.GetOrSchedule(
            document,
            (text, lineCount, token) => BuildSnapshot(text, lineCount, token, configuration),
            () => textView?.InvalidateLayer(KnownLayer.Text));
        if (snapshot is null) return;
        var lineState = snapshot.GetLineState(line.LineNumber);
        var text = EditorLineTextCache.GetText(document, line);
        int batchEchoContentStart = -1;
        if (_isBatch)
        {
            var echoMatch = BatchEchoPattern.Match(text);
            if (echoMatch.Success)
                batchEchoContentStart = echoMatch.Length;
            else if (BatchLabelPattern.IsMatch(text))
                return;
            else if (BatchRemPattern.IsMatch(text))
                return;
        }
        EnsureLineStackCapacity(lineState.BracketStack.Length);
        lineState.BracketStack.CopyTo(0, _lineStack, 0, lineState.BracketStack.Length);
        _lineStackCount = lineState.BracketStack.Length;
        var mode = lineState.Mode;
        var activeDelimiter = lineState.Delimiter;

        for (var index = 0; index < text.Length; index++)
        {
            if (batchEchoContentStart >= 0 && index >= batchEchoContentStart)
                break;

            var nextMode = mode;
            var nextDelimiter = activeDelimiter;

            if (mode == ScanMode.LineComment)
                break;

            if (TryConsumeLineBreak(text, ref index, ref nextMode, ref nextDelimiter))
            {
                mode = nextMode;
                activeDelimiter = nextDelimiter;
                continue;
            }

            if (mode == ScanMode.BlockComment)
            {
                if (!string.IsNullOrEmpty(activeDelimiter) && MatchesAt(text, index, activeDelimiter))
                {
                    index += activeDelimiter.Length - 1;
                    mode = ScanMode.Normal;
                    activeDelimiter = null;
                }

                continue;
            }

            if (mode == ScanMode.String)
            {
                if (!string.IsNullOrEmpty(activeDelimiter) &&
                    MatchesAt(text, index, activeDelimiter) &&
                    !IsEscaped(text, index))
                {
                    index += activeDelimiter.Length - 1;
                    mode = ScanMode.Normal;
                    activeDelimiter = null;
                }

                continue;
            }

            if (mode == ScanMode.MultiLineString)
            {
                if (!string.IsNullOrEmpty(activeDelimiter) &&
                    MatchesAt(text, index, activeDelimiter) &&
                    !IsEscaped(text, index))
                {
                    index += activeDelimiter.Length - 1;
                    mode = ScanMode.Normal;
                    activeDelimiter = null;
                }

                continue;
            }

            if (!string.IsNullOrEmpty(_commentLine) && MatchesAt(text, index, _commentLine))
            {
                mode = ScanMode.LineComment;
                index += _commentLine.Length - 1;
                continue;
            }

            if (!string.IsNullOrEmpty(_commentBlockStart) && MatchesAt(text, index, _commentBlockStart))
            {
                mode = ScanMode.BlockComment;
                activeDelimiter = _commentBlockEnd;
                index += _commentBlockStart.Length - 1;
                continue;
            }

            var multiLineDelimiter = MatchDelimiter(text, index, _multiLineStringDelimiters);
            if (multiLineDelimiter is not null)
            {
                mode = ScanMode.MultiLineString;
                activeDelimiter = multiLineDelimiter;
                index += multiLineDelimiter.Length - 1;
                continue;
            }

            var stringDelimiter = MatchDelimiter(text, index, _stringDelimiters);
            if (stringDelimiter is not null)
            {
                mode = ScanMode.String;
                activeDelimiter = stringDelimiter;
                index += stringDelimiter.Length - 1;
                continue;
            }

            var ch = text[index];
            var offset = line.Offset + index;

            if (IsOpeningBracket(ch))
            {
                ApplyBracketColor(offset, GetBrushForDepth(_lineStackCount));
                EnsureLineStackCapacity(_lineStackCount + 1);
                _lineStack[_lineStackCount++] = ch;
                continue;
            }

            if (TryGetOpeningBracket(ch, out var opening) &&
                _lineStackCount > 0 &&
                _lineStack[_lineStackCount - 1] == opening)
            {
                ApplyBracketColor(offset, GetBrushForDepth(_lineStackCount - 1));
                _lineStackCount--;
            }
        }
    }

    private void EnsureLineStackCapacity(int required)
    {
        if (required <= _lineStack.Length)
            return;

        var capacity = _lineStack.Length;
        while (capacity < required)
            capacity = checked(capacity * 2);

        Array.Resize(ref _lineStack, capacity);
    }

    private void ApplyBracketColor(int offset, IBrush brush)
    {
        ChangeLinePart(offset, offset + 1, element =>
        {
            var properties = element.TextRunProperties.Clone();
            properties.SetForegroundBrush(brush);
            VisualLineElementAccess.SetTextRunProperties(element, properties);
        });
    }

    private IBrush GetBrushForDepth(int depth) => RainbowBrushes[Math.Abs(depth) % RainbowBrushes.Length];

    private ParseSnapshot BuildSnapshot(string text, int lineCount, CancellationToken cancellationToken, BracketParseConfiguration configuration)
    {
        var commentLine = configuration.CommentLine;
        var commentBlockStart = configuration.CommentBlockStart;
        var commentBlockEnd = configuration.CommentBlockEnd;
        var stringDelimiters = configuration.StringDelimiters;
        var multiLineStringDelimiters = configuration.MultiLineStringDelimiters;
        if (text.IndexOfAny(['(', ')', '[', ']', '{', '}']) < 0)
        {
            return new ParseSnapshot([], new LineState(string.Empty, ScanMode.Normal, null));
        }

        var lineStates = new List<LineState>(lineCount) { new(string.Empty, ScanMode.Normal, null) };
        var stack = new char[256];
        var depth = 0;
        var lastEmittedStack = string.Empty;
        var stackDirty = true;
        var mode = ScanMode.Normal;
        string? activeDelimiter = null;

        for (var index = 0; index < text.Length; index++)
        {
            if ((index & 0x3fff) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (TryConsumeLineBreak(text, ref index, ref mode, ref activeDelimiter))
            {
                if (stackDirty)
                {
                    lastEmittedStack = new string(stack, 0, depth);
                    stackDirty = false;
                }

                lineStates.Add(new(lastEmittedStack, mode, activeDelimiter));
                continue;
            }

            if (mode == ScanMode.LineComment)
                continue;

            if (mode == ScanMode.BlockComment)
            {
                if (!string.IsNullOrEmpty(activeDelimiter) && MatchesAt(text, index, activeDelimiter))
                    ExitDelimitedState(ref index, ref mode, ref activeDelimiter);

                continue;
            }

            if (mode == ScanMode.String)
            {
                if (!string.IsNullOrEmpty(activeDelimiter) && MatchesAt(text, index, activeDelimiter) && !IsEscaped(text, index))
                    ExitDelimitedState(ref index, ref mode, ref activeDelimiter);

                continue;
            }

            if (mode == ScanMode.MultiLineString)
            {
                if (!string.IsNullOrEmpty(activeDelimiter) && MatchesAt(text, index, activeDelimiter) && !IsEscaped(text, index))
                    ExitDelimitedState(ref index, ref mode, ref activeDelimiter);

                continue;
            }

            if (!string.IsNullOrEmpty(commentLine) && MatchesAt(text, index, commentLine))
            {
                mode = ScanMode.LineComment;
                index += commentLine.Length - 1;
                continue;
            }

            if (!string.IsNullOrEmpty(commentBlockStart) && MatchesAt(text, index, commentBlockStart))
            {
                mode = ScanMode.BlockComment;
                activeDelimiter = commentBlockEnd;
                index += commentBlockStart.Length - 1;
                continue;
            }

            var multiLineDelimiter = MatchDelimiter(text, index, multiLineStringDelimiters);
            if (multiLineDelimiter is not null)
            {
                mode = ScanMode.MultiLineString;
                activeDelimiter = multiLineDelimiter;
                index += multiLineDelimiter.Length - 1;
                continue;
            }

            var stringDelimiter = MatchDelimiter(text, index, stringDelimiters);
            if (stringDelimiter is not null)
            {
                mode = ScanMode.String;
                activeDelimiter = stringDelimiter;
                index += stringDelimiter.Length - 1;
                continue;
            }

            var ch = text[index];
            if (IsOpeningBracket(ch))
            {
                if (depth == stack.Length) Array.Resize(ref stack, stack.Length * 2);
                stack[depth++] = ch;
                stackDirty = true;
            }
            else if (TryGetOpeningBracket(ch, out var opening) &&
                     depth > 0 &&
                     stack[depth - 1] == opening)
            {
                depth--;
                stackDirty = true;
            }
        }

        return new ParseSnapshot(lineStates, null);
    }

    private static void ExitDelimitedState(ref int index, ref ScanMode mode, ref string? activeDelimiter)
    {
        index += activeDelimiter!.Length - 1;
        mode = ScanMode.Normal;
        activeDelimiter = null;
    }

    private static bool TryConsumeLineBreak(string text, ref int index, ref ScanMode mode, ref string? activeDelimiter)
    {
        if (text[index] == '\r')
        {
            if (index + 1 < text.Length && text[index + 1] == '\n')
                index++;

            if (mode is ScanMode.LineComment or ScanMode.String)
            {
                mode = ScanMode.Normal;
                activeDelimiter = null;
            }

            return true;
        }

        if (text[index] == '\n')
        {
            if (mode is ScanMode.LineComment or ScanMode.String)
            {
                mode = ScanMode.Normal;
                activeDelimiter = null;
            }

            return true;
        }

        return false;
    }

    private static bool MatchesAt(string text, int index, string token) =>
        index + token.Length <= text.Length &&
        string.CompareOrdinal(text, index, token, 0, token.Length) == 0;

    private static string? MatchDelimiter(string text, int index, string[] delimiters)
    {
        for (var i = 0; i < delimiters.Length; i++)
        {
            var delimiter = delimiters[i];
            if (MatchesAt(text, index, delimiter)) return delimiter;
        }

        return null;
    }

    private static bool IsEscaped(string text, int index)
    {
        var slashCount = 0;
        for (var i = index - 1; i >= 0 && text[i] == '\\'; i--)
            slashCount++;

        return slashCount % 2 == 1;
    }

    private sealed record ParseSnapshot(IReadOnlyList<LineState> LineStates, LineState? UniformLineState)
    {
        public LineState GetLineState(int lineNumber) =>
            UniformLineState ?? (lineNumber > 0 && lineNumber <= LineStates.Count
                ? LineStates[lineNumber - 1]
                : new LineState(string.Empty, ScanMode.Normal, null));
    }

    private readonly record struct LineState(string BracketStack, ScanMode Mode, string? Delimiter);

    private enum ScanMode
    {
        Normal,
        LineComment,
        BlockComment,
        String,
        MultiLineString
    }
}

public sealed class EmojiTypefaceColorizer : DocumentColorizingTransformer
{
    private static readonly Typeface EmojiTypeface = new(new FontFamily("Noto Color Emoji,Segoe UI Emoji,Apple Color Emoji"));

    private readonly AsyncDocumentSnapshot<EmojiSnapshot> _snapshot = new();

    protected override void ColorizeLine(AvaloniaEdit.Document.DocumentLine line)
    {
        var document = CurrentContext.Document;
        if (document is null || line.Length <= 0 || line.Length > PerformanceBudget.MaximumCustomColorizationLineLength)
            return;

        var textView = CurrentContext.TextView;
        var stateSnapshot = PerformanceBudget.IsLargeFile(document)
            ? null
            : _snapshot.GetOrSchedule(
                document,
                (source, lineCount, token) => BuildSnapshot(source, lineCount, token),
                () => textView?.InvalidateLayer(KnownLayer.Text));

        IEnumerable<(int Start, int End)> ranges;
        if (stateSnapshot is null)
        {
            ranges = EnumerateEmojiRanges(EditorLineTextCache.GetText(document, line));
        }
        else
        {
            ranges = stateSnapshot.GetRanges(line.LineNumber);
            if (ranges is List<(int, int)> { Count: 0 })
                return;
        }

        foreach (var (start, end) in ranges)
        {
            ChangeLinePart(line.Offset + start, line.Offset + end, element =>
            {
                var properties = element.TextRunProperties.Clone();
                properties.SetTypeface(EmojiTypeface);
                VisualLineElementAccess.SetTextRunProperties(element, properties);
            });
        }
    }

    private static EmojiSnapshot BuildSnapshot(string text, int lineCount, CancellationToken cancellationToken)
    {
        var ranges = new List<List<(int Start, int End)>>(lineCount);
        var start = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var end = start;
            while (end < text.Length && text[end] is not '\r' and not '\n')
            {
                if ((end & 0x3fff) == 0) cancellationToken.ThrowIfCancellationRequested();
                end++;
            }
            var lineRanges = new List<(int Start, int End)>();
            foreach (var (rangeStart, rangeEnd) in EnumerateEmojiRanges(text[start..end]))
                lineRanges.Add((rangeStart, rangeEnd));
            ranges.Add(lineRanges);
            if (end == text.Length) break;
            start = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
        }
        return new EmojiSnapshot(ranges);
    }

    private sealed record EmojiSnapshot(List<List<(int Start, int End)>> LineRanges)
    {
        public List<(int Start, int End)> GetRanges(int lineNumber) =>
            lineNumber >= 1 && lineNumber <= LineRanges.Count ? LineRanges[lineNumber - 1] : LineRanges.Count > 0 ? LineRanges[^1] : [];
    }

    private static IEnumerable<(int Start, int End)> EnumerateEmojiRanges(string text)
    {
        var rangeStart = -1;
        var index = 0;

        while (index < text.Length)
        {
            var codePoint = char.ConvertToUtf32(text, index);
            var length = char.IsSurrogatePair(text, index) ? 2 : 1;
            var isEmoji = IsEmojiCodePoint(codePoint) ||
                          codePoint == 0x200D ||
                          codePoint == 0xFE0F ||
                          codePoint == 0x20E3 ||
                          IsRegionalIndicator(codePoint) ||
                          IsEmojiModifier(codePoint);

            if (isEmoji)
            {
                if (rangeStart < 0)
                    rangeStart = index;
            }
            else if (rangeStart >= 0)
            {
                yield return (rangeStart, index);
                rangeStart = -1;
            }

            index += length;
        }

        if (rangeStart >= 0)
            yield return (rangeStart, text.Length);
    }

    private static bool IsEmojiCodePoint(int codePoint) =>
        codePoint is >= 0x1F000 and <= 0x1FAFF ||
        codePoint is >= 0x2600 and <= 0x27BF ||
        codePoint is >= 0x2300 and <= 0x23FF ||
        codePoint is >= 0x2B00 and <= 0x2BFF;

    private static bool IsRegionalIndicator(int codePoint) =>
        codePoint is >= 0x1F1E6 and <= 0x1F1FF;

    private static bool IsEmojiModifier(int codePoint) =>
        codePoint is >= 0x1F3FB and <= 0x1F3FF;
}
