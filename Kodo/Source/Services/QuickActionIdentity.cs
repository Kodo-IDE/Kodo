// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Linq;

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
    };

    private static readonly HashSet<string> SuppressedQuickActionCommandIds = new(StringComparer.Ordinal)
    {
        "cmd.atlas-rebuild",
        "cmd.atlas-expand-related",
    };

    public static IReadOnlySet<string> CoveredCommandIds { get; } =
        new HashSet<string>(CommandAliases.Keys.Concat(SuppressedQuickActionCommandIds), StringComparer.Ordinal);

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

    public static bool IsObservedByExecution(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return false;
        var trimmed = commandId.Trim();
        return CommandAliases.ContainsKey(trimmed) || ExecutionObservedCommandIds.Contains(trimmed);
    }

    public static string ForCommand(string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return string.Empty;
        var trimmed = commandId.Trim();
        if (CommandAliases.TryGetValue(trimmed, out var actionId)) return actionId;
        return ActionAliases.TryGetValue(trimmed, out actionId) ? actionId : trimmed;
    }
}
