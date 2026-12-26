// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Kodo.QuickActions;

public static class QuickActionIdentity
{
    private static readonly Dictionary<string, string> CommandAliases = new(StringComparer.Ordinal)
    {
        ["cmd.quick-fix"] = "QuickFix",
        ["cmd.next-problem"] = "NextProblem",
        ["cmd.previous-problem"] = "PreviousProblem",
        ["cmd.change-all-occurrences"] = "ChangeOccurrences",
        ["cmd.rename-symbol"] = "Rename",
        ["cmd.go-to-definition"] = "Definition",
        ["cmd.find-all-references"] = "References",
        ["cmd.go-to-type-definition"] = "TypeDefinition",
        ["cmd.go-to-implementation"] = "Implementation",
        ["cmd.show-document-symbols"] = "DocumentSymbols",
        ["cmd.show-signature-help"] = "SignatureHelp",
        ["cmd.format-document"] = "Format",
        ["cmd.find-in-file"] = "FindInFile",
        ["cmd.search-selection"] = "SearchSelection",
        ["cmd.toggle-line-comment"] = "ToggleComment",
        ["cmd.select-current-line"] = "SelectLine",
        ["cmd.move-line-up"] = "MoveLineUp",
        ["cmd.move-line-down"] = "MoveLineDown",
        ["cmd.duplicate-line-up"] = "DuplicateLineUp",
        ["cmd.duplicate-line-down"] = "DuplicateLineDown",
        ["cmd.delete-line"] = "DeleteLine",
        ["cmd.insert-line-above"] = "InsertLineAbove",
        ["cmd.insert-line-below"] = "InsertLineBelow",
        ["cmd.toggle-bookmark"] = "ToggleBookmark",
        ["cmd.find-in-project"] = "ProjectSearch",
        ["cmd.open-workspace-in-terminal"] = "ProjectTerminal",
        ["cmd.reveal-active-file-in-file-manager"] = "RevealActiveFile",
        ["cmd.copy-active-file-path"] = "CopyActiveFilePath",
        ["cmd.open-active-file-to-the-side"] = "OpenActiveFileToSide",
        ["cmd.toggle-pin-active-tab"] = "PinActiveTab",
        ["cmd.close-other-tabs"] = "CloseOtherTabs",
        ["cmd.open-active-file-folder-in-terminal"] = "OpenActiveFileFolderInTerminal",
        ["ToggleLineComment"] = "ToggleComment",
        ["ChangeAllOccurrences"] = "ChangeOccurrences",
        ["SelectCurrentLine"] = "SelectLine",
        ["GoToDefinition"] = "Definition",
        ["FindInProject"] = "ProjectSearch",
        ["NewTerminalSession"] = "cmd.new-terminal",
    };

    private static readonly HashSet<string> ExecutionObservedCommandIds = new(StringComparer.Ordinal)
    {
        "cmd.new-terminal",
        "cmd.open-active-file-folder-in-terminal",
        "cmd.search-in-current-folder",
    };

    private static readonly HashSet<string> SuppressedExtraCommandIds = new(StringComparer.Ordinal)
    {
        "cmd.search-selection-in-project",
    };

    private static readonly Dictionary<string, string> ActionAliases = new(StringComparer.Ordinal)
    {
        ["cmd.atlas-find-references"] = "AtlasReferences",
        ["cmd.atlas-show-callers"] = "AtlasShowCallers",
        ["cmd.atlas-show-called-methods"] = "AtlasShowCalledMethods",
        ["cmd.atlas-explore-dependencies"] = "AtlasExploreDependencies",
        ["cmd.atlas-explore-referencing-files"] = "AtlasExploreReferencingFiles",
    };

    private static readonly Dictionary<string, string[]> InteractionActions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["activity:atlas"] = ["AtlasRevealFile"],
        ["cmd.open-atlas"] = ["AtlasRevealFile"],
        ["atlas:references"] = ["AtlasReferences"],
        ["atlas:callers"] = ["AtlasShowCallers"],
        ["atlas:called-methods"] = ["AtlasShowCalledMethods"],
        ["atlas:dependencies"] = ["AtlasExploreDependencies"],
        ["atlas:referencing-files"] = ["AtlasExploreReferencingFiles"],
        ["cmd.atlas-find-references"] = ["AtlasReferences"],
        ["cmd.atlas-show-callers"] = ["AtlasShowCallers"],
        ["cmd.atlas-show-called-methods"] = ["AtlasShowCalledMethods"],
        ["cmd.atlas-explore-dependencies"] = ["AtlasExploreDependencies"],
        ["cmd.atlas-explore-referencing-files"] = ["AtlasExploreReferencingFiles"],
        ["cmd.atlas-reveal-active-file"] = ["AtlasRevealFile"],
    };

    private static readonly Dictionary<string, string> InteractionCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["activity:atlas"] = "cmd.open-atlas",
        ["cmd.open-atlas"] = "cmd.open-atlas",
        ["atlas:references"] = "cmd.atlas-find-references",
        ["atlas:callers"] = "cmd.atlas-show-callers",
        ["atlas:called-methods"] = "cmd.atlas-show-called-methods",
        ["atlas:dependencies"] = "cmd.atlas-explore-dependencies",
        ["atlas:referencing-files"] = "cmd.atlas-explore-referencing-files",
        ["cmd.toggle-search-match-case"] = "cmd.toggle-match-case",
        ["cmd.toggle-search-whole-word"] = "cmd.toggle-whole-word",
        ["cmd.toggle-search-regex"] = "cmd.toggle-regular-expression-search",
        ["cmd.atlas-focus-node"] = "cmd.atlas-focus-selected",
    };

    private static readonly HashSet<string> SettingsChangeCommandIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.toggle-word-wrap",
        "cmd.toggle-insight",
        "cmd.toggle-lsp-diagnostics",
        "cmd.toggle-minimap",
        "cmd.toggle-sticky-scroll",
        "cmd.toggle-auto-save",
        "cmd.toggle-performance-mode",
        "cmd.toggle-status-bar-path",
        "cmd.use-dark-theme",
        "cmd.use-light-theme",
        "cmd.use-system-theme",
        "cmd.use-custom-theme",
        "cmd.atlas-toggle-grid",
        "cmd.atlas-toggle-tips",
    };

    private static readonly string[] SettingsChangeCommandPrefixes =
    [
        "cmd.setting-",
        "cmd.indentation-",
        "cmd.font-size-",
        "cmd.editor-font-",
        "cmd.accent-",
    ];

    private static readonly Dictionary<string, string> ShortcutCommands = new(StringComparer.Ordinal)
    {
        ["GoHome"] = "cmd.go-to-home",
        ["CommandPalette"] = "cmd.command-palette",
        ["QuickAccess"] = "cmd.quick-access",
        ["QuickActions"] = "cmd.run-top-quick-action",
        ["CloseOverlay"] = "cmd.close-overlay",
        ["GoEditor"] = "cmd.go-to-editor",
        ["OpenExtensions"] = "cmd.open-marketplace",
        ["OpenExtensionsAlt"] = "cmd.open-marketplace",
        ["NewFile"] = "cmd.new-file",
        ["OpenFile"] = "cmd.open-file",
        ["OpenFolder"] = "cmd.open-folder",
        ["CloseFolder"] = "cmd.close-folder",
        ["Save"] = "cmd.save",
        ["SaveAs"] = "cmd.save-as",
        ["CloseTab"] = "cmd.close-active-tab",
        ["FindInFile"] = "cmd.find-in-file",
        ["FindInProject"] = "cmd.find-in-project",
        ["ToggleFileExplorer"] = "cmd.toggle-file-explorer",
        ["ToggleSplitEditor"] = "cmd.toggle-split-editor",
        ["FocusFirstEditorGroup"] = "cmd.focus-first-editor-group",
        ["FocusSecondEditorGroup"] = "cmd.focus-second-editor-group",
        ["GoToDefinition"] = "cmd.go-to-definition",
        ["EditorGoBack"] = "cmd.go-back",
        ["EditorGoForward"] = "cmd.go-forward",
        ["NextProblem"] = "cmd.next-problem",
        ["PreviousProblem"] = "cmd.previous-problem",
        ["ToggleLineComment"] = "cmd.toggle-line-comment",
        ["MoveLineUp"] = "cmd.move-line-up",
        ["MoveLineDown"] = "cmd.move-line-down",
        ["DuplicateLineUp"] = "cmd.duplicate-line-up",
        ["DuplicateLineDown"] = "cmd.duplicate-line-down",
        ["DeleteLine"] = "cmd.delete-line",
        ["InsertLineAbove"] = "cmd.insert-line-above",
        ["InsertLineBelow"] = "cmd.insert-line-below",
        ["ChangeAllOccurrences"] = "cmd.change-all-occurrences",
        ["GoToLine"] = "cmd.go-to-line",
        ["SelectCurrentLine"] = "cmd.select-current-line",
        ["ToggleHighlightCurrentLine"] = "cmd.toggle-current-line-highlight",
        ["ToggleBookmark"] = "cmd.toggle-bookmark",
        ["ShowBookmarksPanel"] = "cmd.show-bookmarks",
        ["ScrollEditorLeft"] = "cmd.scroll-editor-left",
        ["ScrollEditorRight"] = "cmd.scroll-editor-right",
        ["ScrollEditorPageLeft"] = "cmd.scroll-editor-left-by-page",
        ["ScrollEditorPageRight"] = "cmd.scroll-editor-right-by-page",
        ["Cut"] = "cmd.cut",
        ["Copy"] = "cmd.copy",
        ["Paste"] = "cmd.paste",
        ["ToggleTerminal"] = "cmd.toggle-terminal",
        ["ToggleTerminalAlt"] = "cmd.toggle-terminal",
        ["NewTerminalSession"] = "cmd.new-terminal",
        ["TerminalCopy"] = "cmd.terminal-copy-selection",
        ["TerminalPaste"] = "cmd.terminal-paste-selection",
        ["TerminalSearch"] = "cmd.terminal-find",
        ["ZoomIn"] = "cmd.zoom-in",
        ["ZoomOut"] = "cmd.zoom-out",
        ["ZoomReset"] = "cmd.reset-zoom",
        ["OpenAtlas"] = "cmd.open-atlas",
        ["AtlasRevealActiveFile"] = "cmd.atlas-reveal-active-file",
        ["AtlasFilter"] = "cmd.atlas-focus-filter",
        ["AtlasFit"] = "cmd.atlas-fit-map",
        ["AtlasCollapse"] = "cmd.atlas-collapse",
        ["AtlasExpand"] = "cmd.atlas-expand",
        ["AtlasRebuild"] = "cmd.atlas-rebuild",
    };

    private static readonly Dictionary<string, string> ActionCommands = BuildActionCommands();

    private static readonly HashSet<string> SuppressedQuickActionCommandIds = new(StringComparer.Ordinal)
    {
        "cmd.atlas-rebuild",
        "cmd.atlas-expand-related",
    };

    private static readonly HashSet<string> ProminentButtonCommandIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.go-to-home",
        "cmd.go-to-editor",
        "cmd.open-atlas",
        "cmd.open-settings",
        "cmd.open-marketplace",
        "cmd.command-palette",
        "cmd.quick-access",
        "cmd.new-file",
        "cmd.open-file",
        "cmd.open-folder",
        "cmd.close-folder",
        "cmd.save",
        "cmd.toggle-file-explorer",
        "cmd.toggle-terminal",
        "cmd.toggle-source-control",
        "cmd.show-bookmarks",
        "cmd.check-for-updates",
        "cmd.open-insight-dashboard",
        "cmd.run-current-file",
        "cmd.build-current-file",
    };

    public static IReadOnlySet<string> CoveredCommandIds { get; } =
        new HashSet<string>(CommandAliases.Keys.Concat(SuppressedQuickActionCommandIds).Concat(SuppressedExtraCommandIds).Concat(ProminentButtonCommandIds), StringComparer.Ordinal);

    public static bool IsProminentButtonCommand(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return false;
        return ProminentButtonCommandIds.Contains(commandId.Trim());
    }

    public static bool IsUsableSymbolWord(string? word, bool inCommentOrString, IReadOnlyCollection<string>? languageKeywords)
    {
        if (inCommentOrString || string.IsNullOrWhiteSpace(word)) return false;
        var trimmed = word.Trim();
        if (languageKeywords is null) return true;
        foreach (var keyword in languageKeywords)
        {
            if (string.Equals(keyword, trimmed, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    public static bool IsCoveredByDeclaredAction(string? commandId, IReadOnlySet<string> declaredActionIds)
    {
        if (string.IsNullOrWhiteSpace(commandId) || declaredActionIds.Count == 0) return false;
        var mappedId = ForCommand(commandId);
        return !string.Equals(mappedId, commandId.Trim(), StringComparison.Ordinal) && declaredActionIds.Contains(mappedId);
    }

    public static IReadOnlyList<string> ActionsForInteraction(string? interactionId)
    {
        if (string.IsNullOrWhiteSpace(interactionId)) return Array.Empty<string>();
        return InteractionActions.TryGetValue(interactionId.Trim(), out var actionIds) ? actionIds : Array.Empty<string>();
    }

    public static bool IsAliased(string? commandId) =>
        !string.IsNullOrWhiteSpace(commandId) && CommandAliases.ContainsKey(commandId.Trim());

    private static Dictionary<string, string> BuildActionCommands()
    {
        var commands = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in CommandAliases)
            if (pair.Key.StartsWith("cmd.", StringComparison.Ordinal)) commands[pair.Value] = pair.Key;
        foreach (var pair in ActionAliases)
            commands[pair.Value] = pair.Key;
        commands["AtlasRevealFile"] = "cmd.atlas-reveal-active-file";
        return commands;
    }

    public static IReadOnlyList<string> ActionsForAppInteraction(string? interactionId)
    {
        if (string.IsNullOrWhiteSpace(interactionId)) return Array.Empty<string>();
        var trimmed = interactionId.Trim();
        if (InteractionActions.TryGetValue(trimmed, out var actionIds)) return actionIds;
        if (trimmed.StartsWith("activity:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("atlas:", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<string>();
        var actionId = ForCommand(trimmed);
        return actionId.Length > 0 ? new[] { actionId } : Array.Empty<string>();
    }

    public static string PaletteCommandForAction(string? actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId)) return string.Empty;
        var trimmed = actionId.Trim();
        if (InteractionCommands.TryGetValue(trimmed, out var mappedCommand)) return mappedCommand;
        if (trimmed.StartsWith("cmd.", StringComparison.Ordinal)) return trimmed;
        return ActionCommands.TryGetValue(trimmed, out var commandId) ? commandId : string.Empty;
    }

    public static bool IsSettingsChangeCommand(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return false;
        var trimmed = commandId.Trim();
        if (SettingsChangeCommandIds.Contains(trimmed)) return true;
        foreach (var prefix in SettingsChangeCommandPrefixes)
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static string SettingCommandId(string settingName) => "cmd.setting-" + Slug(settingName);

    public static string FontCommandId(string fontFamily) => "cmd.editor-font-" + Slug(fontFamily);

    public static string FileCommandId(string path) => "cmd.file-" + StableHash(path);

    public static string SymbolCommandId(string path, string name, int lineNumber) =>
        "cmd.symbol-" + StableHash($"{path}|{name}|{lineNumber.ToString(CultureInfo.InvariantCulture)}");

    public static bool IsPathScopedCommand(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return false;
        var trimmed = commandId.Trim();
        return trimmed.StartsWith("cmd.file-", StringComparison.Ordinal) ||
               trimmed.StartsWith("cmd.symbol-", StringComparison.Ordinal) ||
               trimmed.StartsWith("cmd.recent-file-", StringComparison.Ordinal) ||
               trimmed.StartsWith("cmd.recent-folder-", StringComparison.Ordinal);
    }

    public static string RecentCommandId(bool isFolder, string path) =>
        (isFolder ? "cmd.recent-folder-" : "cmd.recent-file-") + StableHash(path);

    public static string GitBranchCommandId(string branchName) => "cmd.git-branch-" + Slug(branchName);

    private static string Slug(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return StableHash(string.Empty);
        var builder = new StringBuilder();
        var pendingSeparator = false;
        foreach (var character in text.Trim())
        {
            if (char.IsLetterOrDigit(character))
            {
                if (pendingSeparator && builder.Length > 0 && builder.Length < 40) builder.Append('-');
                pendingSeparator = false;
                if (builder.Length < 40) builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                pendingSeparator = true;
            }
        }
        return builder.Length > 0 ? builder.ToString() : StableHash(text);
    }

    private static string StableHash(string? text)
    {
        uint hash = 2166136261;
        foreach (var character in text ?? string.Empty)
        {
            hash ^= char.ToLowerInvariant(character);
            hash *= 16777619;
        }
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    public static string PaletteCommandForInteraction(string? interactionId)
    {
        if (string.IsNullOrWhiteSpace(interactionId)) return string.Empty;
        var trimmed = interactionId.Trim();
        if (InteractionCommands.TryGetValue(trimmed, out var commandId)) return commandId;
        if (trimmed.StartsWith("cmd.", StringComparison.Ordinal)) return trimmed;
        if (trimmed.StartsWith("activity:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("atlas:", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return PaletteCommandForAction(ForCommand(trimmed));
    }

    public static string PaletteCommandForShortcut(string? shortcutId)
    {
        if (string.IsNullOrWhiteSpace(shortcutId)) return string.Empty;
        return ShortcutCommands.TryGetValue(shortcutId.Trim(), out var commandId) ? commandId : string.Empty;
    }

    public static bool IsObservedByExecution(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return false;
        var trimmed = commandId.Trim();
        return CommandAliases.ContainsKey(trimmed) || ExecutionObservedCommandIds.Contains(trimmed);
    }

    public static bool IsLearnedCommand(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return false;
        var trimmed = commandId.Trim();
        if (IsSettingsChangeCommand(trimmed)) return false;
        return trimmed.StartsWith("cmd.", StringComparison.Ordinal) || trimmed.StartsWith("shortcut:", StringComparison.Ordinal);
    }

    public static string ForCommand(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return string.Empty;
        var trimmed = commandId.Trim();
        if (CommandAliases.TryGetValue(trimmed, out var actionId)) return actionId;
        return ActionAliases.TryGetValue(trimmed, out actionId) ? actionId : trimmed;
    }
}
