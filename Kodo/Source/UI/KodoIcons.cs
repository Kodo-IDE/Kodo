// Licensed under the GNU GPL-v3.0
using Avalonia.Platform;
using System;
using System.IO;

namespace Kodo;

internal static class KodoIcons
{
    private static string Load(string name)
    {
        var uri = new Uri($"avares://Kodo/Assets/Icons/{name}.svg");
        using var stream = AssetLoader.Open(uri);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Gear { get; } = Load("gear");
    public static string Home { get; } = Load("home");
    public static string Pencil { get; } = Load("pencil");
    public static string GitHub { get; } = Load("github");
    public static string Kodo { get; } = Load("kodo");
    public static string PagePlus { get; } = Load("page-plus");
    public static string ArrowDownTray { get; } = Load("arrow-down-tray");
    public static string FolderPlus { get; } = Load("folder-plus");
    public static string FolderChevronLeft { get; } = Load("folder-chevron-left");
    public static string FolderChevronRight { get; } = Load("folder-chevron-right");
    public static string PuzzlePiece { get; } = Load("puzzle-piece");
    public static string ChevronUpDown { get; } = Load("chevron-up-down");
    public static string FolderX { get; } = Load("folder-x");
    public static string Circle { get; } = Load("circle");
    public static string XMark { get; } = Load("x-mark");
    public static string Folder { get; } = Load("folder");
    public static string FolderOpen { get; } = Load("folder-open");
    public static string Magnifier { get; } = Load("magnifier");
    public static string Minus { get; } = Load("minus");
    public static string Plus { get; } = Load("plus");
    public static string ExclamationTriangle { get; } = Load("exclamation-triangle");
    public static string NewsFile { get; } = Load("news-file");
    public static string Sparkle { get; } = Load("sparkle");
    public static string Pin { get; } = Load("pin");
    public static string Discord { get; } = Load("discord");
    public static string InstagramCircle { get; } = Load("instagram-circle");
    public static string InstagramDot { get; } = Load("instagram-dot");
    public static string InstagramSquare { get; } = Load("instagram-square");
    public static string Globe { get; } = Load("globe");
    public static string Tag { get; } = Load("tag");
    public static string Trash { get; } = Load("trash");
    public static string ArrowPath { get; } = Load("arrow-path");
    public static string RefreshOpenEditors { get; } = Load("refresh-open-editors");
    public static string SplitEditor { get; } = Load("split-editor");
    public static string InformationCircle { get; } = Load("information-circle");
    public static string ChevronUp { get; } = Load("chevron-up");
    public static string ChevronDown { get; } = Load("chevron-down");
    public static string Archive { get; } = Load("archive");
    public static string Keyboard { get; } = Load("keyboard");
    public static string ArrowUp { get; } = Load("arrow-up");
    public static string DocumentText { get; } = Load("document-text");
    public static string ArrowUturnDown { get; } = Load("arrow-uturn-down");
    public static string Indent { get; } = Load("indent");
    public static string Droplet { get; } = Load("droplet");
    public static string CommandLine { get; } = Load("command-line");
    public static string Branch { get; } = Load("branch");
    public static string ArchiveBox { get; } = Load("archive-box");
    public static string ArrowDownLine { get; } = Load("arrow-down-line");
    public static string ArrowTopRightOnSquare { get; } = Load("arrow-top-right-on-square");
    public static string ArrowUturnLeft { get; } = Load("arrow-uturn-left");
    public static string ArrowUpTray { get; } = Load("arrow-up-tray");
    public static string Check { get; } = Load("check");
    public static string CheckSquare { get; } = Load("check-square");
    public static string Cloud { get; } = Load("cloud");
    public static string CloudArrowDown { get; } = Load("cloud-arrow-down");
    public static string CloudArrowUp { get; } = Load("cloud-arrow-up");
    public static string EllipsisHorizontal { get; } = Load("ellipsis-horizontal");
    public static string Square { get; } = Load("square");
    public static string ChevronRight { get; } = Load("chevron-right");
    public static string Atlas { get; } = Load("atlas");
    public static string AtlasReveal { get; } = Load("atlas-reveal");
    public static string AtlasRebuild { get; } = Load("atlas-rebuild");
    public static string AtlasFocus { get; } = Load("atlas-focus");
    public static string AtlasReferences { get; } = Load("atlas-references");
    public static string CalledMethods { get; } = Load("called-methods");
    public static string ReferencingFiles { get; } = Load("referencing-files");
    public static string Dependencies { get; } = Load("dependencies");
    public static string QuickFix { get; } = Load("quick-fix");
    public static string NextProblem { get; } = Load("next-problem");
    public static string GoToDefinition { get; } = Load("go-to-definition");
    public static string FindReferences { get; } = Load("find-references");
    public static string RenameSymbol { get; } = Load("rename-symbol");
    public static string FormatDocument { get; } = Load("format-document");
    public static string ProjectTerminal { get; } = Load("project-terminal");
    public static string ProjectSearch { get; } = Load("project-search");
    public static string CopyProjectPath { get; } = Load("copy-project-path");
    public static string PreviousProblem { get; } = Load("previous-problem");
    public static string ChangeOccurrences { get; } = Load("change-occurrences");
    public static string Cut { get; } = Load("cut");
    public static string Copy { get; } = Load("copy");
    public static string Paste { get; } = Load("paste");
    public static string FindInFile { get; } = Load("find-in-file");
    public static string ToggleComment { get; } = Load("toggle-comment");
    public static string Undo { get; } = Load("undo");
    public static string Redo { get; } = Load("redo");
    public static string SelectLine { get; } = Load("select-line");
    public static string ToggleBookmark { get; } = Load("toggle-bookmark");
    public static string TypeDefinition { get; } = Load("type-definition");
    public static string Implementation { get; } = Load("implementation");
    public static string DocumentSymbols { get; } = Load("document-symbols");
    public static string SignatureHelp { get; } = Load("signature-help");
    public static string MoveLineUp { get; } = Load("move-line-up");
    public static string MoveLineDown { get; } = Load("move-line-down");
    public static string DuplicateLineUp { get; } = Load("duplicate-line-up");
    public static string DuplicateLineDown { get; } = Load("duplicate-line-down");
    public static string DeleteLine { get; } = Load("delete-line");
    public static string InsertLineAbove { get; } = Load("insert-line-above");
    public static string InsertLineBelow { get; } = Load("insert-line-below");

    public static string SymbolVariable { get; } = Load("symbol-variable");
    public static string SymbolFunction { get; } = Load("symbol-function");
    public static string SymbolProperty { get; } = Load("symbol-property");
    public static string SymbolType { get; } = Load("symbol-type");
    public static string SymbolNamespace { get; } = Load("symbol-namespace");
    public static string SymbolKeyword { get; } = Load("symbol-keyword");
}

