// Licensed under the GNU GPL-v3.0
using AvaloniaEdit.Document;
using Kodo.Models;
using System;
using Xunit;

namespace Kodo.Tests;

public sealed class SmartSyntaxTests
{
    private static readonly string NL = Environment.NewLine;

    private static LoadedExtension Extension(string id, string comment = "//", bool bracketAutoClose = true)
    {
        var extension = new LoadedExtension
        {
            Id = id,
            Name = id,
            CommentLine = comment,
        };
        if (!bracketAutoClose)
            extension.FeatureOverrides["bracketAutoClose"] = false;
        return extension;
    }

    private static (SmartSyntax Syntax, FakeSmartSyntaxSurface Surface) Create(
        string text = "",
        string? path = "test.cs",
        LoadedExtension? extension = null,
        bool enabled = true,
        bool insertSpaces = true,
        int tabSize = 4,
        bool isUntitled = false,
        bool isImagePreview = false)
    {
        var document = new TextDocument(text);
        var surface = new FakeSmartSyntaxSurface(document);
        var context = SmartSyntaxContextFactory.Create(
            path,
            isUntitled,
            isImagePreview,
            extension,
            enabled,
            insertSpaces,
            tabSize);
        return (new SmartSyntax(surface, () => context), surface);
    }

    private static void Type(SmartSyntax syntax, FakeSmartSyntaxSurface surface, string text)
    {
        foreach (var ch in text)
            TypeCharacter(syntax, surface, ch.ToString());
    }

    private static void TypeCharacter(SmartSyntax syntax, FakeSmartSyntaxSurface surface, string text)
    {
        var document = surface.Document;
        var handled = syntax.HandleTextEntering(text);
        if (!handled)
        {
            var selection = surface.Selection;
            var offset = selection.IsEmpty ? surface.CaretOffset : selection.Offset;
            if (!selection.IsEmpty)
                document.Remove(selection.Offset, selection.Length);
            document.Insert(offset, text);
            surface.CaretOffset = offset + text.Length;
        }
        syntax.HandleTextEntered(text);
    }

    [Theory]
    [InlineData("(", "()", 1)]
    [InlineData("[", "[]", 1)]
    [InlineData("{", "{}", 1)]
    [InlineData("\"", "\"\"", 1)]
    [InlineData("'", "''", 1)]
    [InlineData("`", "``", 1)]
    public void Pairing_OpeningDelimiter_InsertsMatchingPair(string opening, string expected, int caret)
    {
        var (syntax, surface) = Create();

        Type(syntax, surface, opening);

        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(caret, surface.CaretOffset);
    }

    [Fact]
    public void Pairing_NestedPairs_AndClosingDelimiterSkipping()
    {
        var (syntax, surface) = Create();

        Type(syntax, surface, "([{");
        Assert.Equal("([{}])", surface.Document.Text);
        Assert.Equal(3, surface.CaretOffset);

        Type(syntax, surface, "}])");
        Assert.Equal("([{}])", surface.Document.Text);
        Assert.Equal(6, surface.CaretOffset);
    }

    [Theory]
    [InlineData(")", "()")]
    [InlineData("]", "[]")]
    [InlineData("}", "{}")]
    [InlineData("\"", "\"\"")]
    [InlineData("'", "''")]
    [InlineData("`", "``")]
    public void Pairing_ExistingClosingDelimiter_IsSkipped(string closing, string text)
    {
        var (syntax, surface) = Create(text);
        surface.CaretOffset = 1;

        Type(syntax, surface, closing);

        Assert.Equal(text, surface.Document.Text);
        Assert.Equal(2, surface.CaretOffset);
    }

    [Fact]
    public void Pairing_OpeningBeforeExistingMatchingClose_DoesNotDuplicateCloser()
    {
        var (syntax, surface) = Create(")");
        surface.CaretOffset = 0;

        Type(syntax, surface, "(");

        Assert.Equal("()", surface.Document.Text);
        Assert.Equal(1, surface.CaretOffset);
    }

    [Theory]
    [InlineData("ab", 0, "()ab", 1)]
    [InlineData("ab", 1, "a()b", 2)]
    [InlineData("ab", 2, "ab()", 3)]
    public void Pairing_WorksAtBeginningMiddleAndEndOfLine(string text, int caret, string expected, int expectedCaret)
    {
        var (syntax, surface) = Create(text);
        surface.CaretOffset = caret;

        Type(syntax, surface, "(");

        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expectedCaret, surface.CaretOffset);
    }

    [Theory]
    [InlineData("foo", 3, "\"", "foo\"", 4)]
    [InlineData("foo", 0, "\"", "\"foo", 1)]
    [InlineData("x = ", 4, "'", "x = ''", 5)]
    [InlineData("foo", 3, "`", "foo`", 4)]
    public void Pairing_QuotesNextToWordCharacters_DoNotAutoPair(
        string text,
        int caret,
        string typed,
        string expected,
        int expectedCaret)
    {
        var (syntax, surface) = Create(text);
        surface.CaretOffset = caret;

        Type(syntax, surface, typed);

        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expectedCaret, surface.CaretOffset);
    }

    [Fact]
    public void Pairing_UndoAndRedo_GroupAutomaticInsertion()
    {
        var (syntax, surface) = Create();
        var document = surface.Document;

        Type(syntax, surface, "(");
        Assert.Equal("()", document.Text);

        document.UndoStack.Undo();
        Assert.Equal("", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("()", document.Text);
    }

    [Fact]
    public void Pairing_ConsecutivePairs_AreSeparateUndoGroups()
    {
        var (syntax, surface) = Create();
        var document = surface.Document;

        Type(syntax, surface, "(");
        Type(syntax, surface, "[");
        Assert.Equal("([])", document.Text);

        document.UndoStack.Undo();
        Assert.Equal("()", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("([])", document.Text);
    }

    [Theory]
    [InlineData("(", "(foo)", 4)]
    [InlineData("[", "[foo]", 4)]
    [InlineData("{", "{foo}", 4)]
    [InlineData("\"", "\"foo\"", 4)]
    [InlineData("'", "'foo'", 4)]
    [InlineData("`", "`foo`", 4)]
    public void SelectionWrapping_SurroundsSelectedText(string opening, string expected, int caret)
    {
        var (syntax, surface) = Create("foo");
        surface.SetSelection(0, 3);

        Type(syntax, surface, opening);

        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(caret, surface.CaretOffset);
    }

    [Fact]
    public void SelectionWrapping_MultilineSelection_SurroundsWholeSelection()
    {
        var (syntax, surface) = Create("a\nb");
        surface.SetSelection(0, 3);

        Type(syntax, surface, "{");

        Assert.Equal("{a\nb}", surface.Document.Text);
        Assert.Equal(4, surface.CaretOffset);
    }

    [Fact]
    public void SelectionWrapping_UndoAndRedo_RestoresOriginalAndWrappedText()
    {
        var (syntax, surface) = Create("foo");
        var document = surface.Document;
        surface.SetSelection(0, 3);

        Type(syntax, surface, "(");
        Assert.Equal("(foo)", document.Text);

        document.UndoStack.Undo();
        Assert.Equal("foo", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("(foo)", document.Text);
    }

    [Fact]
    public void SelectionWrapping_InsideString_DoesNotWrap()
    {
        var (syntax, surface) = Create("\"foo\"");
        surface.SetSelection(1, 3);

        Type(syntax, surface, "(");

        Assert.Equal("\"(\"", surface.Document.Text);
        Assert.Equal(2, surface.CaretOffset);
    }

    [Fact]
    public void Pairing_InsideString_DoesNotInsertPair()
    {
        var (syntax, surface) = Create("\"ab\"");
        surface.CaretOffset = 2;

        Type(syntax, surface, "(");

        Assert.Equal("\"a(b\"", surface.Document.Text);
        Assert.Equal(3, surface.CaretOffset);
    }

    [Fact]
    public void ClosingDelimiter_InsideString_IsNotSkipped()
    {
        var (syntax, surface) = Create("\"a)b\"");
        surface.CaretOffset = 2;

        Type(syntax, surface, ")");

        Assert.Equal("\"a))b\"", surface.Document.Text);
        Assert.Equal(3, surface.CaretOffset);
    }

    [Fact]
    public void SmartBackspace_InsideStringAndComment_DoesNotDeletePairs()
    {
        var (stringSyntax, stringSurface) = Create("\"()\"");
        stringSurface.CaretOffset = 2;
        Assert.False(stringSyntax.HandleBackspace());
        Assert.Equal("\"()\"", stringSurface.Document.Text);

        var (commentSyntax, commentSurface) = Create("// ()");
        commentSurface.CaretOffset = 4;
        Assert.False(commentSyntax.HandleBackspace());
        Assert.Equal("// ()", commentSurface.Document.Text);
    }

    [Fact]
    public void Pairing_InLineAndBlockComments_DoesNotInsertPair()
    {
        var (lineSyntax, lineSurface) = Create("// ");
        lineSurface.CaretOffset = 3;
        Type(lineSyntax, lineSurface, "(");
        Assert.Equal("// (", lineSurface.Document.Text);

        var (blockSyntax, blockSurface) = Create("/* */");
        blockSurface.CaretOffset = 3;
        Type(blockSyntax, blockSurface, "(");
        Assert.Equal("/* (*/", blockSurface.Document.Text);
    }

    [Fact]
    public void ContextHandling_UsesConfiguredCommentPrefixForMasking()
    {
        var extension = Extension("hash-context", "#");
        var (syntax, surface) = Create("# ", extension: extension);
        surface.CaretOffset = 2;

        Type(syntax, surface, "(");

        Assert.Equal("# (", surface.Document.Text);
    }

    [Fact]
    public void ContextHandling_BacktickStrings_MaskDelimiters()
    {
        var (syntax, surface) = Create("`ab`");
        surface.CaretOffset = 2;

        Type(syntax, surface, "(");

        Assert.Equal("`a(b`", surface.Document.Text);
    }

    [Fact]
    public void ContextHandling_Markdown_DisablesCodePairingAndStructuralEnter()
    {
        var (syntax, surface) = Create("# Title", path: "notes.md");
        surface.CaretOffset = 7;
        Assert.False(syntax.HandleTextEntering("("));
        Assert.Equal("# Title", surface.Document.Text);

        surface.SetSelection(0, 7);
        Assert.False(syntax.HandleTextEntering("("));
        Assert.Equal("# Title", surface.Document.Text);

        var (enterSyntax, enterSurface) = Create("# Title {\nx", path: "notes.md");
        enterSurface.CaretOffset = 9;
        Assert.True(enterSyntax.HandleEnter());
        Assert.Equal("# Title {\n\nx", enterSurface.Document.Text);
        Assert.Equal(10, enterSurface.CaretOffset);
    }

    [Fact]
    public void ContextHandling_MarkdownRecognizedByExtensionId()
    {
        var extension = Extension(KodoExtensionIds.Markdown, "//");
        Assert.True(SmartSyntaxContextFactory.IsMarkdownFile("notes.custom", extension));

        var context = SmartSyntaxContextFactory.Create(
            "notes.custom",
            isUntitled: false,
            isImagePreview: false,
            extension,
            smartSyntaxEnabled: true,
            insertSpaces: true,
            tabSize: 4);
        Assert.Equal(SmartSyntaxDocumentKind.Markdown, context.DocumentKind);
        Assert.True(context.IsEnabled);
        Assert.False(context.IsCode);

        var (syntax, surface) = Create("word", path: "notes.custom", extension: extension);
        surface.SetSelection(0, 4);
        Assert.False(syntax.HandleTextEntering("("));
        Assert.False(syntax.ToggleLineComment());
        Assert.Equal("word", surface.Document.Text);
    }

    [Fact]
    public void ContextHandling_MarkdownTabStillIndents()
    {
        var (syntax, surface) = Create("item", path: "notes.md");
        surface.CaretOffset = 0;

        Assert.True(syntax.HandleTab());
        Assert.Equal("    item", surface.Document.Text);
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("notes.text")]
    [InlineData("notes.log")]
    public void ContextHandling_PlainText_DisablesAllSmartSyntaxOperations(string path)
    {
        var context = SmartSyntaxContextFactory.Create(
            path,
            isUntitled: false,
            isImagePreview: false,
            Extension("plain-test", "//"),
            smartSyntaxEnabled: true,
            insertSpaces: true,
            tabSize: 4);
        Assert.Equal(SmartSyntaxDocumentKind.PlainText, context.DocumentKind);
        Assert.False(context.IsEnabled);

        var (syntax, surface) = Create("()", path: path, extension: Extension("plain-test", "//"));
        var document = surface.Document;
        surface.CaretOffset = 1;

        Assert.False(syntax.HandleTextEntering("("));
        Assert.False(syntax.HandleTextEntering(")"));
        Assert.False(syntax.HandleBackspace());
        Assert.False(syntax.HandleEnter());
        Assert.False(syntax.HandleTab());
        Assert.False(syntax.HandleOutdent());
        Assert.False(syntax.HandlePaste("x"));
        Assert.False(syntax.ToggleLineComment());
        Assert.Equal("()", document.Text);
        Assert.Equal(1, surface.CaretOffset);
    }

    [Fact]
    public void ContextHandling_UntitledAndImagePreview_AreDisabledPlainText()
    {
        var untitled = SmartSyntaxContextFactory.Create(null, true, false, null, true, true, 4);
        Assert.Equal(SmartSyntaxDocumentKind.PlainText, untitled.DocumentKind);
        Assert.False(untitled.IsEnabled);

        var image = SmartSyntaxContextFactory.Create("image.png", false, true, null, true, true, 4);
        Assert.Equal(SmartSyntaxDocumentKind.PlainText, image.DocumentKind);
        Assert.False(image.IsEnabled);
    }

    [Fact]
    public void FeatureOverride_BracketAutoClose_DisablesOnlyPairing()
    {
        var extension = Extension("override-test", "//", bracketAutoClose: false);
        var (syntax, surface) = Create("()", extension: extension);
        surface.CaretOffset = 1;

        Assert.False(syntax.HandleTextEntering(")"));
        Assert.Equal("()", surface.Document.Text);
        Assert.Equal(1, surface.CaretOffset);

        var (selectionSyntax, selectionSurface) = Create("foo", extension: extension);
        selectionSurface.SetSelection(0, 3);
        Assert.False(selectionSyntax.HandleTextEntering("("));
        Assert.Equal("foo", selectionSurface.Document.Text);

        var (enterSyntax, enterSurface) = Create("{\n", extension: extension);
        enterSurface.CaretOffset = 1;
        Assert.True(enterSyntax.HandleEnter());
        Assert.Equal("{\n    \n", enterSurface.Document.Text);

        var (commentSyntax, commentSurface) = Create("x", extension: extension);
        commentSurface.CaretOffset = 1;
        Assert.True(commentSyntax.ToggleLineComment());
        Assert.Equal("// x", commentSurface.Document.Text);
    }

    [Fact]
    public void Settings_DisabledSmartSyntax_DisablesAllOperations()
    {
        var extension = Extension("disabled-test", "//");
        var (syntax, surface) = Create("()", extension: extension, enabled: false);
        var document = surface.Document;
        surface.CaretOffset = 1;

        Assert.False(syntax.HandleTextEntering(")"));
        Assert.False(syntax.HandleBackspace());
        Assert.False(syntax.HandleEnter());
        Assert.False(syntax.HandleTab());
        Assert.False(syntax.HandleOutdent());
        Assert.False(syntax.HandlePaste("x"));
        Assert.False(syntax.ToggleLineComment());
        Assert.Equal("()", document.Text);
        Assert.Equal(1, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_OrdinaryIndentedLine_PreservesIndentAndUsesDocumentNewLine()
    {
        var (syntax, surface) = Create("    foo\nx");
        surface.CaretOffset = 7;

        Assert.True(syntax.HandleEnter());

        Assert.Equal("    foo\n    \nx", surface.Document.Text);
        Assert.Equal(12, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_PreservesCrlfDocumentLineEnding()
    {
        var (syntax, surface) = Create("a\r\nb");
        surface.CaretOffset = 1;

        Assert.True(syntax.HandleEnter());

        Assert.Equal("a\r\n\r\nb", surface.Document.Text);
        Assert.Equal(3, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_AfterOpeningBrace_IndentsNewLine()
    {
        var (syntax, surface) = Create("    {\nx");
        surface.CaretOffset = 5;

        Assert.True(syntax.HandleEnter());

        Assert.Equal("    {\n        \nx", surface.Document.Text);
        Assert.Equal(14, surface.CaretOffset);
    }

    [Theory]
    [InlineData("{}\nx", 1, "{\n    \n}\nx", 6)]
    [InlineData("{   }\nx", 2, "{\n    \n}\nx", 6)]
    [InlineData("{   }\nx", 1, "{\n    \n}\nx", 6)]
    public void SmartEnter_BetweenMatchingDelimiters_CreatesIndentedBlock(
        string text,
        int caret,
        string expected,
        int expectedCaret)
    {
        var (syntax, surface) = Create(text);
        surface.CaretOffset = caret;

        Assert.True(syntax.HandleEnter());

        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expectedCaret, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_BeforeClosingBrace_AlignsClosingBrace()
    {
        var (syntax, surface) = Create("{\n    }");
        surface.CaretOffset = 6;

        Assert.True(syntax.HandleEnter());

        Assert.Equal("{\n\n}", surface.Document.Text);
        Assert.Equal(3, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_NestedBlocks_AlignsClosingBraceWithInnerOpeningBrace()
    {
        var (syntax, surface) = Create("{\n    {\n        }");
        surface.CaretOffset = 16;

        Assert.True(syntax.HandleEnter());

        Assert.Equal("{\n    {\n\n    }", surface.Document.Text);
        Assert.Equal(13, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_BlankIndentedLine_PreservesIndent()
    {
        var (syntax, surface) = Create("    \nfoo");
        surface.CaretOffset = 4;

        Assert.True(syntax.HandleEnter());

        Assert.Equal("    \n    \nfoo", surface.Document.Text);
        Assert.Equal(9, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_EmptyDocument_InsertsSingleNewLine()
    {
        var (syntax, surface) = Create();

        Assert.True(syntax.HandleEnter());

        Assert.Equal(NL, surface.Document.Text);
        Assert.Equal(NL.Length, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_AfterExistingIndentationAtDocumentEnd_PreservesIndent()
    {
        var (syntax, surface) = Create("    foo");
        surface.CaretOffset = 7;

        Assert.True(syntax.HandleEnter());

        Assert.Equal("    foo" + NL + "    ", surface.Document.Text);
        Assert.Equal(7 + NL.Length + 4, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_MultilineSelection_ReplacesSelectionInOneUndoGroup()
    {
        var (syntax, surface) = Create("a\nb");
        var document = surface.Document;
        surface.SetSelection(0, 3);

        Assert.True(syntax.HandleEnter());
        Assert.Equal("\n", document.Text);
        Assert.Equal(1, surface.CaretOffset);

        document.UndoStack.Undo();
        Assert.Equal("a\nb", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("\n", document.Text);
    }

    [Fact]
    public void SmartEnter_SelectionInLine_ReplacesOnlySelection()
    {
        var (syntax, surface) = Create("foo bar");
        surface.SetSelection(4, 3);

        Assert.True(syntax.HandleEnter());

        Assert.Equal("foo " + NL, surface.Document.Text);
        Assert.Equal(4 + NL.Length, surface.CaretOffset);
    }

    [Theory]
    [InlineData(true, 2, "{\n  \nx", 4)]
    [InlineData(true, 4, "{\n    \nx", 6)]
    [InlineData(false, 4, "{\n\t\nx", 3)]
    public void SmartEnter_UsesConfiguredSpacesOrTabs(
        bool insertSpaces,
        int tabSize,
        string expected,
        int expectedCaret)
    {
        var (syntax, surface) = Create("{\nx", insertSpaces: insertSpaces, tabSize: tabSize);
        surface.CaretOffset = 1;

        Assert.True(syntax.HandleEnter());

        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expectedCaret, surface.CaretOffset);
    }

    [Fact]
    public void SmartEnter_AfterColon_IndentsUniversally()
    {
        var (syntax, surface) = Create("if True:\nx");
        surface.CaretOffset = 8;

        Assert.True(syntax.HandleEnter());

        Assert.Equal("if True:\n    \nx", surface.Document.Text);
        Assert.Equal(13, surface.CaretOffset);
    }

    [Fact]
    public void ClosingBraceTyping_AlignsIndentAndGroupsUndoWithInsertion()
    {
        var (syntax, surface) = Create("{\n    ");
        var document = surface.Document;
        surface.CaretOffset = 6;

        Type(syntax, surface, "}");

        Assert.Equal("{\n}", document.Text);
        Assert.Equal(3, surface.CaretOffset);

        document.UndoStack.Undo();
        Assert.Equal("{\n    ", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("{\n}", document.Text);
    }

    [Fact]
    public void ClosingBraceTyping_NestedBlocks_UsesMatchingOpeningIndent()
    {
        var (syntax, surface) = Create("{\n    {\n        ");
        surface.CaretOffset = 16;

        Type(syntax, surface, "}");

        Assert.Equal("{\n    {\n    }", surface.Document.Text);
        Assert.Equal(13, surface.CaretOffset);
    }

    [Fact]
    public void ClosingBraceTyping_IgnoresBracesInsideStrings()
    {
        var (syntax, surface) = Create("if (x) {\n    \"{\"\n        ");
        var document = surface.Document;
        surface.CaretOffset = document.TextLength;

        Type(syntax, surface, "}");

        Assert.Equal("if (x) {\n    \"{\"\n}", document.Text);
        Assert.Equal(document.TextLength, surface.CaretOffset);
    }

    [Theory]
    [InlineData(true, 4, "", 0, "    ", 4)]
    [InlineData(true, 2, "", 0, "  ", 2)]
    [InlineData(false, 4, "", 0, "\t", 1)]
    [InlineData(true, 4, "ab", 1, "a    b", 5)]
    public void Tab_EmptySelection_InsertsIndentUnitAtCaret(
        bool insertSpaces,
        int tabSize,
        string text,
        int caret,
        string expected,
        int expectedCaret)
    {
        var (syntax, surface) = Create(text, insertSpaces: insertSpaces, tabSize: tabSize);
        surface.CaretOffset = caret;

        Assert.True(syntax.HandleTab());

        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expectedCaret, surface.CaretOffset);
    }

    [Fact]
    public void Tab_MultilineSelection_IndentsNonEmptyLinesAndPreservesSelection()
    {
        var (syntax, surface) = Create("a\n\n  b");
        surface.SetSelection(0, 6);

        Assert.True(syntax.HandleTab());

        Assert.Equal("    a\n\n      b", surface.Document.Text);
        Assert.Equal(new SmartSyntaxSelection(0, 14), surface.Selection);
        Assert.Equal(14, surface.CaretOffset);
    }

    [Fact]
    public void Tab_SelectionIncludingTrailingNewLine_DoesNotIndentNextLine()
    {
        var (syntax, surface) = Create("a\nb");
        surface.SetSelection(0, 2);

        Assert.True(syntax.HandleTab());

        Assert.Equal("    a\nb", surface.Document.Text);
        Assert.Equal(new SmartSyntaxSelection(0, 5), surface.Selection);
        Assert.Equal(5, surface.CaretOffset);
    }

    [Fact]
    public void Tab_AndOutdent_UndoAndRedo()
    {
        var (syntax, surface) = Create("a\nb");
        var document = surface.Document;
        surface.SetSelection(0, 3);

        Assert.True(syntax.HandleTab());
        Assert.Equal("    a\n    b", document.Text);

        document.UndoStack.Undo();
        Assert.Equal("a\nb", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("    a\n    b", document.Text);

        Assert.True(syntax.HandleOutdent());
        Assert.Equal("a\nb", document.Text);

        document.UndoStack.Undo();
        Assert.Equal("    a\n    b", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("a\nb", document.Text);
    }

    [Fact]
    public void Outdent_EmptySelection_RemovesOneIndentUnit()
    {
        var (syntax, surface) = Create("      foo");
        surface.CaretOffset = 9;

        Assert.True(syntax.HandleOutdent());

        Assert.Equal("  foo", surface.Document.Text);
        Assert.Equal(5, surface.CaretOffset);
    }

    [Fact]
    public void Outdent_CaretInsideIndentation_RemovesOnlyIndentationBeforeCaret()
    {
        var (syntax, surface) = Create("    foo");
        surface.CaretOffset = 1;

        Assert.True(syntax.HandleOutdent());

        Assert.Equal("   foo", surface.Document.Text);
        Assert.Equal(0, surface.CaretOffset);
    }

    [Fact]
    public void Outdent_CaretAtColumnZero_DoesNotDeleteContent()
    {
        var (syntax, surface) = Create("    foo");
        surface.CaretOffset = 0;

        Assert.True(syntax.HandleOutdent());

        Assert.Equal("    foo", surface.Document.Text);
        Assert.Equal(0, surface.CaretOffset);
    }

    [Theory]
    [InlineData(false, 4, "\t\tfoo", 3, "\tfoo", 2)]
    [InlineData(false, 4, "    foo", 7, "foo", 3)]
    [InlineData(true, 4, "  foo", 5, "foo", 3)]
    public void Outdent_HandlesTabsSpacesAndPartialIndent(
        bool insertSpaces,
        int tabSize,
        string text,
        int caret,
        string expected,
        int expectedCaret)
    {
        var (syntax, surface) = Create(text, insertSpaces: insertSpaces, tabSize: tabSize);
        surface.CaretOffset = caret;

        Assert.True(syntax.HandleOutdent());

        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expectedCaret, surface.CaretOffset);
    }

    [Fact]
    public void Outdent_MultilineSelection_RemovesOneLevelFromEachLineAndPreservesSelection()
    {
        var (syntax, surface) = Create("    a\n\tb\n  c");
        surface.SetSelection(0, 12);

        Assert.True(syntax.HandleOutdent());

        Assert.Equal("a\nb\nc", surface.Document.Text);
        Assert.Equal(new SmartSyntaxSelection(0, 5), surface.Selection);
        Assert.Equal(5, surface.CaretOffset);
    }

    [Fact]
    public void Outdent_LineWithoutIndentation_DoesNotDeleteContent()
    {
        var (syntax, surface) = Create("abc");
        surface.CaretOffset = 3;

        Assert.True(syntax.HandleOutdent());

        Assert.Equal("abc", surface.Document.Text);
        Assert.Equal(3, surface.CaretOffset);
    }

    [Theory]
    [InlineData("()")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("\"\"")]
    [InlineData("''")]
    [InlineData("``")]
    public void SmartBackspace_RemovesEmptyPair(string pair)
    {
        var (syntax, surface) = Create(pair);
        surface.CaretOffset = 1;

        Assert.True(syntax.HandleBackspace());

        Assert.Equal("", surface.Document.Text);
        Assert.Equal(0, surface.CaretOffset);
    }

    [Fact]
    public void SmartBackspace_NestedPair_RemovesOnlyInnerPair()
    {
        var (syntax, surface) = Create("(())");
        surface.CaretOffset = 2;

        Assert.True(syntax.HandleBackspace());

        Assert.Equal("()", surface.Document.Text);
        Assert.Equal(1, surface.CaretOffset);
    }

    [Fact]
    public void SmartBackspace_OrdinaryCharactersAndBoundaries_DelegateToNormalBackspace()
    {
        Assert.False(Create("").Syntax.HandleBackspace());
        Assert.False(Create("(x)").Syntax.HandleBackspace());

        var (boundarySyntax, boundarySurface) = Create("()");
        boundarySurface.CaretOffset = 0;
        Assert.False(boundarySyntax.HandleBackspace());
        Assert.Equal("()", boundarySurface.Document.Text);

        boundarySurface.CaretOffset = 2;
        Assert.False(boundarySyntax.HandleBackspace());
        Assert.Equal("()", boundarySurface.Document.Text);

        var (ordinarySyntax, ordinarySurface) = Create("a");
        ordinarySurface.CaretOffset = 1;
        Assert.False(ordinarySyntax.HandleBackspace());
        Assert.Equal("a", ordinarySurface.Document.Text);
    }

    [Fact]
    public void SmartBackspace_WithSelection_DoesNotDeletePair()
    {
        var (syntax, surface) = Create("()");
        surface.SetSelection(0, 2);

        Assert.False(syntax.HandleBackspace());

        Assert.Equal("()", surface.Document.Text);
        Assert.Equal(new SmartSyntaxSelection(0, 2), surface.Selection);
    }

    [Fact]
    public void SmartBackspace_AfterManualEditBreaksPair_DoesNotDeleteUnrelatedCharacters()
    {
        var (syntax, surface) = Create("(x)");
        surface.CaretOffset = 2;

        Assert.False(syntax.HandleBackspace());

        Assert.Equal("(x)", surface.Document.Text);
    }

    [Fact]
    public void SmartBackspace_UndoAndRedo_RestoresText()
    {
        var (syntax, surface) = Create("()");
        var document = surface.Document;
        surface.CaretOffset = 1;

        Assert.True(syntax.HandleBackspace());
        Assert.Equal("", document.Text);

        document.UndoStack.Undo();
        Assert.Equal("()", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("", document.Text);
    }

    [Fact]
    public void SmartPaste_SingleLine_InsertsAtCaretAndUndoesAsOneOperation()
    {
        var (syntax, surface) = Create("var x = ");
        var document = surface.Document;
        surface.CaretOffset = 8;

        Assert.True(syntax.HandlePaste("42"));

        Assert.Equal("var x = 42", document.Text);
        Assert.Equal(10, surface.CaretOffset);

        document.UndoStack.Undo();
        Assert.Equal("var x = ", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("var x = 42", document.Text);
    }

    [Fact]
    public void SmartPaste_MultilineIntoIndentedBlankLine_AppliesBaseIndentAndKeepsRelativeIndent()
    {
        var (syntax, surface) = Create("    ");
        surface.CaretOffset = 4;

        Assert.True(syntax.HandlePaste("if (x)\n{\n    y();\n}"));

        var expected = "    if (x)" + NL + "    {" + NL + "        y();" + NL + "    }";
        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expected.Length, surface.CaretOffset);
    }

    [Fact]
    public void SmartPaste_IntoEmptyDocument_PreservesContentAndPurposefulIndent()
    {
        var (syntax, surface) = Create();

        Assert.True(syntax.HandlePaste("    a\r\n        b"));

        var expected = "    a" + NL + "        b";
        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expected.Length, surface.CaretOffset);
    }

    [Fact]
    public void SmartPaste_IntoBlankLineInIndentedDocument_PreservesRelativeStructure()
    {
        var (syntax, surface) = Create("x\n    \ny");
        surface.CaretOffset = 6;

        Assert.True(syntax.HandlePaste("a\nb"));

        Assert.Equal("x\n    a\n    b\ny", surface.Document.Text);
        Assert.Equal(13, surface.CaretOffset);
    }

    [Fact]
    public void SmartPaste_ExistingIntentionalIndent_IsNotIndentedAgain()
    {
        var (syntax, surface) = Create("    ");
        surface.CaretOffset = 4;

        Assert.True(syntax.HandlePaste("    a\n        b"));

        var expected = "    a" + NL + "        b";
        Assert.Equal(expected, surface.Document.Text);
        Assert.Equal(expected.Length, surface.CaretOffset);
    }

    [Fact]
    public void SmartPaste_IntoSelection_ReplacesSelectionAndUsesSelectionStartIndent()
    {
        var (syntax, surface) = Create("  old\n    tail");
        surface.SetSelection(2, 12);

        Assert.True(syntax.HandlePaste("a\nb"));

        Assert.Equal("  a\n  b", surface.Document.Text);
        Assert.Equal(7, surface.CaretOffset);
    }

    [Fact]
    public void SmartPaste_NormalizesClipboardLineEndingsToDocumentLineEnding()
    {
        var (syntax, surface) = Create("x\n");
        surface.CaretOffset = 2;

        Assert.True(syntax.HandlePaste("a\r\nb"));

        Assert.Equal("x\na\nb", surface.Document.Text);
        Assert.DoesNotContain("\r", surface.Document.Text, StringComparison.Ordinal);
        Assert.Equal(5, surface.CaretOffset);
    }

    [Fact]
    public void SmartPaste_NormalizesLfClipboardToCrlfDocumentLineEnding()
    {
        var (syntax, surface) = Create("x\r\n");
        surface.CaretOffset = 3;

        Assert.True(syntax.HandlePaste("a\nb"));

        Assert.Equal("x\r\na\r\nb", surface.Document.Text);
        Assert.Equal(7, surface.CaretOffset);
    }

    [Fact]
    public void SmartPaste_Markdown_PreservesContentWithoutCodeReindent()
    {
        var (syntax, surface) = Create("  \nx", path: "notes.md");
        surface.CaretOffset = 2;

        Assert.True(syntax.HandlePaste("a\r\n    b"));

        Assert.Equal("  a\n    b\nx", surface.Document.Text);
        Assert.Equal(9, surface.CaretOffset);
    }

    [Fact]
    public void SmartPaste_PlainTextAndEmptyText_DoNothing()
    {
        var (plainSyntax, plainSurface) = Create("x", path: "notes.txt");
        Assert.False(plainSyntax.HandlePaste("a\nb"));
        Assert.Equal("x", plainSurface.Document.Text);

        var (syntax, surface) = Create("x");
        Assert.False(syntax.HandlePaste(""));
        Assert.False(syntax.HandlePaste(null));
        Assert.Equal("x", surface.Document.Text);
    }

    [Fact]
    public void ToggleLineComment_SingleLine_CommentsAndUncommentsWithCaretMapping()
    {
        var extension = Extension("comment-single", "//");
        var (syntax, surface) = Create("    x = 1", extension: extension);
        var document = surface.Document;
        surface.CaretOffset = 9;

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal("    // x = 1", document.Text);
        Assert.Equal(12, surface.CaretOffset);

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal("    x = 1", document.Text);
        Assert.Equal(9, surface.CaretOffset);
    }

    [Fact]
    public void ToggleLineComment_MultilineSelection_CommentsAndUncommentsPreservingSelection()
    {
        var extension = Extension("comment-multi", "//");
        var (syntax, surface) = Create("a\n  b", extension: extension);
        var document = surface.Document;
        surface.SetSelection(0, 6);

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal("// a\n  // b", document.Text);
        Assert.Equal(new SmartSyntaxSelection(0, 11), surface.Selection);

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal("a\n  b", document.Text);
        Assert.Equal(new SmartSyntaxSelection(0, 5), surface.Selection);
    }

    [Fact]
    public void ToggleLineComment_EmptyLines_ArePreservedAndUnchanged()
    {
        var extension = Extension("comment-empty-lines", "//");
        var (syntax, surface) = Create("a\n\n  b", extension: extension);
        surface.SetSelection(0, 6);

        Assert.True(syntax.ToggleLineComment());

        Assert.Equal("// a\n\n  // b", surface.Document.Text);
        Assert.Equal(new SmartSyntaxSelection(0, 12), surface.Selection);
    }

    [Fact]
    public void ToggleLineComment_PartiallySelectedLine_CommentsWholeLineAndUpdatesSelection()
    {
        var extension = Extension("comment-partial", "//");
        var (syntax, surface) = Create("one\ntwo\nthree", extension: extension);
        surface.SetSelection(5, 1);

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal("one\n// two\nthree", surface.Document.Text);
        Assert.Equal(new SmartSyntaxSelection(4, 6), surface.Selection);

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal("one\ntwo\nthree", surface.Document.Text);
        Assert.Equal(new SmartSyntaxSelection(4, 3), surface.Selection);
    }

    [Fact]
    public void ToggleLineComment_MixedSelection_CommentsOnlyUncommentedLines()
    {
        var extension = Extension("comment-mixed", "//");
        var (syntax, surface) = Create("// a\nb", extension: extension);
        surface.SetSelection(0, 6);

        Assert.True(syntax.ToggleLineComment());

        Assert.Equal("// a\n// b", surface.Document.Text);
        Assert.Equal(new SmartSyntaxSelection(0, 9), surface.Selection);
    }

    [Theory]
    [InlineData("comment-hash", "#")]
    [InlineData("comment-sql", "--")]
    [InlineData("comment-semicolon", ";")]
    public void ToggleLineComment_UsesConfiguredLanguagePrefix(string id, string token)
    {
        var extension = Extension(id, token);
        var (syntax, surface) = Create("x", extension: extension);
        surface.CaretOffset = 1;

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal(token + " x", surface.Document.Text);

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal("x", surface.Document.Text);
    }

    [Fact]
    public void ToggleLineComment_WithoutLineCommentToken_DoesNothing()
    {
        var (noExtensionSyntax, noExtensionSurface) = Create("x");
        noExtensionSurface.CaretOffset = 1;
        Assert.False(noExtensionSyntax.ToggleLineComment());
        Assert.Equal("x", noExtensionSurface.Document.Text);

        var (emptyTokenSyntax, emptyTokenSurface) = Create("x", extension: Extension("comment-none", ""));
        emptyTokenSurface.CaretOffset = 1;
        Assert.False(emptyTokenSyntax.ToggleLineComment());
        Assert.Equal("x", emptyTokenSurface.Document.Text);
    }

    [Fact]
    public void ToggleLineComment_EmptyDocument_ReturnsFalse()
    {
        var extension = Extension("comment-empty-doc", "//");
        var (syntax, surface) = Create("", extension: extension);

        Assert.False(syntax.ToggleLineComment());
        Assert.Equal("", surface.Document.Text);
    }

    [Fact]
    public void ToggleLineComment_UndoAndRedo()
    {
        var extension = Extension("comment-undo", "//");
        var (syntax, surface) = Create("code", extension: extension);
        var document = surface.Document;
        surface.CaretOffset = 4;

        Assert.True(syntax.ToggleLineComment());
        Assert.Equal("// code", document.Text);

        document.UndoStack.Undo();
        Assert.Equal("code", document.Text);

        document.UndoStack.Redo();
        Assert.Equal("// code", document.Text);
    }

    [Fact]
    public void PendingPairUndoGroup_CanBeClosedWithoutCompletion()
    {
        var (syntax, surface) = Create("code");
        var document = surface.Document;
        surface.CaretOffset = 4;

        Assert.False(syntax.HandleTextEntering("("));
        document.Insert(4, "(");
        surface.CaretOffset = 5;
        syntax.ClosePendingUndoGroup();
        syntax.ClosePendingUndoGroup();

        document.Insert(5, "x");
        surface.CaretOffset = 6;

        document.UndoStack.Undo();
        Assert.Equal("code(", document.Text);

        document.UndoStack.Undo();
        Assert.Equal("code", document.Text);
    }

    [Fact]
    public void UndoStack_IsCleanAfterEnterTabOutdentAndPaste()
    {
        var (enterSyntax, enterSurface) = Create("{\n");
        enterSurface.CaretOffset = 1;
        Assert.True(enterSyntax.HandleEnter());
        enterSurface.Document.UndoStack.Undo();
        Assert.Equal("{\n", enterSurface.Document.Text);

        var (tabSyntax, tabSurface) = Create("x");
        tabSurface.CaretOffset = 0;
        Assert.True(tabSyntax.HandleTab());
        tabSurface.Document.UndoStack.Undo();
        Assert.Equal("x", tabSurface.Document.Text);

        var (outdentSyntax, outdentSurface) = Create("    x");
        outdentSurface.CaretOffset = 5;
        Assert.True(outdentSyntax.HandleOutdent());
        outdentSurface.Document.UndoStack.Undo();
        Assert.Equal("    x", outdentSurface.Document.Text);

        var (pasteSyntax, pasteSurface) = Create("x\n");
        pasteSurface.CaretOffset = 2;
        Assert.True(pasteSyntax.HandlePaste("a\nb"));
        pasteSurface.Document.UndoStack.Undo();
        Assert.Equal("x\n", pasteSurface.Document.Text);
    }

    [Fact]
    public void EditorPanes_HaveIndependentDocumentsAndPendingState()
    {
        var primary = Create("a", path: "primary.cs");
        var secondary = Create("b", path: "secondary.cs");
        var primaryDocument = primary.Surface.Document;
        var secondaryDocument = secondary.Surface.Document;
        primary.Surface.CaretOffset = 0;
        secondary.Surface.CaretOffset = 0;

        Assert.False(primary.Syntax.HandleTextEntering("("));
        primaryDocument.Insert(0, "(");
        primary.Surface.CaretOffset = 1;

        Type(secondary.Syntax, secondary.Surface, "(");

        Assert.Equal("()b", secondaryDocument.Text);
        Assert.Equal("(a", primaryDocument.Text);

        primary.Syntax.HandleTextEntered("(");

        Assert.Equal("()a", primaryDocument.Text);
        Assert.Equal("()b", secondaryDocument.Text);

        primaryDocument.UndoStack.Undo();
        Assert.Equal("a", primaryDocument.Text);
        Assert.Equal("()b", secondaryDocument.Text);

        secondaryDocument.UndoStack.Undo();
        Assert.Equal("b", secondaryDocument.Text);
    }

    [Fact]
    public void EditorPanes_UseEachPanesOwnDocumentKindAndSettings()
    {
        var plainPrimary = Create("word", path: "notes.txt");
        var codeSecondary = Create("word", path: "code.cs");
        plainPrimary.Surface.CaretOffset = 0;
        codeSecondary.Surface.CaretOffset = 0;

        Assert.False(plainPrimary.Syntax.HandleTextEntering("("));
        Type(codeSecondary.Syntax, codeSecondary.Surface, "(");

        Assert.Equal("word", plainPrimary.Surface.Document.Text);
        Assert.Equal("()word", codeSecondary.Surface.Document.Text);
    }

    [Fact]
    public void EdgeCases_EmptyDocument_EnterTabOutdentAndBackspace()
    {
        var extension = Extension("edge-empty", "//");
        var (syntax, surface) = Create("", extension: extension);

        Assert.False(syntax.HandleBackspace());
        Assert.False(syntax.ToggleLineComment());
        Assert.True(syntax.HandleOutdent());
        Assert.Equal("", surface.Document.Text);

        Assert.True(syntax.HandleEnter());
        Assert.Equal(NL, surface.Document.Text);
    }

    [Fact]
    public void EdgeCases_IncompleteCode_ClosingBraceFallsBackToOutdentWithoutThrowing()
    {
        var (syntax, surface) = Create("}\n    ");
        var document = surface.Document;
        surface.CaretOffset = document.TextLength;

        Type(syntax, surface, "}");

        Assert.EndsWith("}", document.Text, StringComparison.Ordinal);
        Assert.True(surface.CaretOffset >= 1);
    }
}

internal sealed class FakeSmartSyntaxSurface : ISmartSyntaxSurface
{
    private int _caretOffset;
    private int _selectionOffset;
    private int _selectionLength;

    public FakeSmartSyntaxSurface(TextDocument document)
    {
        Document = document;
    }

    public TextDocument Document { get; }

    TextDocument? ISmartSyntaxSurface.Document => Document;

    public int CaretOffset
    {
        get => _caretOffset;
        set
        {
            _caretOffset = Math.Clamp(value, 0, Document.TextLength);
            _selectionOffset = _caretOffset;
            _selectionLength = 0;
        }
    }

    public SmartSyntaxSelection Selection =>
        _selectionLength > 0
            ? new SmartSyntaxSelection(_selectionOffset, _selectionLength)
            : new SmartSyntaxSelection(_caretOffset, 0);

    public void Select(int offset, int length)
    {
        var start = Math.Clamp(offset, 0, Document.TextLength);
        var end = Math.Clamp(offset + length, start, Document.TextLength);
        _selectionOffset = start;
        _selectionLength = end - start;
        _caretOffset = end;
    }

    public void SetSelection(int offset, int length) => Select(offset, length);
}
