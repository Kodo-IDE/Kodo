// Licensed under the GNU GPL-v3.0
using Kodo.QuickActions;
using System;
using System.Collections.Generic;

namespace Kodo.Insight;

public sealed record InsightSuggestionContext(
    string Focus,
    string Extension,
    bool FolderOpen,
    bool TerminalSupported,
    bool TerminalVisible,
    bool TerminalFocused,
    bool EditorFocused,
    bool SearchVisible,
    bool SourceControlVisible,
    bool AtlasVisible,
    bool HomeVisible,
    bool SplitVisible,
    bool ExplorerVisible,
    int OpenEditorCount,
    int DirtyTabCount,
    bool HasSelection,
    bool HasDiagnostics,
    bool AutoSaveEnabled,
    bool HasBookmarks,
    int TerminalSessionCount);

public static class InsightSuggestionEngine
{
    public const double MaximumPaletteContextBoost = 48;

    public static string ResolveFocus(
        bool homeVisible,
        bool atlasVisible,
        bool terminalFocused,
        bool searchVisible,
        bool sourceControlVisible,
        bool editorVisible)
    {
        if (homeVisible) return "home";
        if (atlasVisible) return "atlas";
        if (terminalFocused) return "terminal";
        if (searchVisible) return "search";
        if (sourceControlVisible) return "git";
        return editorVisible ? "editor" : "app";
    }

    public static double CategoryAffinity(string? category, InsightSuggestionContext context)
    {
        var slug = QuickActionContext.NormalizeCategory(category);
        var score = context.Focus switch
        {
            "editor" => slug switch
            {
                "editor" => 28,
                "navigation" => 15,
                "search" => 11,
                "file" => 9,
                "git" => 7,
                "terminal" => 6,
                "run" or "build" => 6,
                "view" => 4,
                _ => 0,
            },
            "terminal" => slug switch
            {
                "terminal" => 32,
                "run" or "build" => 9,
                _ => 0,
            },
            "search" => slug switch
            {
                "search" => 30,
                "navigation" => 8,
                "editor" => 6,
                _ => 0,
            },
            "git" => slug switch
            {
                "git" => 32,
                "file" => 7,
                _ => 0,
            },
            "atlas" => slug switch
            {
                "atlas" => 32,
                "navigation" => 7,
                _ => 0,
            },
            "home" => slug switch
            {
                "file" => 12,
                "recent" => 10,
                "help" => 4,
                "view" => 4,
                _ => 0,
            },
            _ => slug is "editor" or "view" ? 4 : 0,
        };

        if (context.FolderOpen)
            score += slug switch
            {
                "git" => 6,
                "search" => 5,
                "terminal" => 4,
                "run" or "build" => 6,
                "file" => 4,
                _ => 0,
            };
        if (context.TerminalVisible || context.TerminalFocused) score += slug == "terminal" ? 8 : 0;
        if (context.SearchVisible) score += slug == "search" ? 8 : 0;
        if (context.SourceControlVisible) score += slug == "git" ? 8 : 0;
        return Math.Clamp(score, 0, 36);
    }

    public static double SpecificCommandBoost(string? commandId, InsightSuggestionContext context)
    {
        if (string.IsNullOrWhiteSpace(commandId)) return 0;
        var id = commandId.Trim();
        var boost = 0d;

        if (!context.AutoSaveEnabled && context.DirtyTabCount > 0)
            boost += id switch
            {
                "cmd.save-all" => 11,
                "cmd.save" => 8,
                "cmd.save-as" => 4,
                _ => 0,
            };

        if (context.HasDiagnostics)
            boost += id switch
            {
                "cmd.quick-fix" => 14,
                "cmd.next-problem" => 10,
                "cmd.previous-problem" => 8,
                _ => 0,
            };

        if (context.HasSelection)
            boost += id switch
            {
                "cmd.change-all-occurrences" => 13,
                "cmd.rename-symbol" => 10,
                "cmd.copy" => 3,
                "cmd.cut" => 3,
                _ => 0,
            };

        if (context.EditorFocused)
        {
            boost += id switch
            {
                "cmd.format-document" => 6,
                "cmd.go-to-definition" => 6,
                "cmd.find-all-references" => 5,
                "cmd.find-in-file" => 5,
                "cmd.toggle-line-comment" => 4,
                "cmd.go-to-line" => context.OpenEditorCount > 0 ? 3 : 0,
                _ => 0,
            };
            if (context.OpenEditorCount > 1) boost += id == "cmd.toggle-split-editor" ? 4 : 0;
        }

        if (context.FolderOpen)
            boost += id switch
            {
                "cmd.find-in-project" => 8,
                "cmd.search-file-by-name" => 6,
                "cmd.new-terminal" => 6,
                "cmd.open-workspace-in-terminal" => 6,
                _ => 0,
            };

        if (context.TerminalFocused || context.TerminalVisible)
            boost += id switch
            {
                "cmd.new-terminal" => context.TerminalSessionCount == 0 ? 12 : 6,
                "cmd.terminal-find" => 8,
                "cmd.close-terminal-session" => 5,
                "cmd.terminal-copy-selection" => 4,
                "cmd.terminal-clear" => 4,
                _ => 0,
            };

        if (context.SearchVisible)
            boost += id switch
            {
                "cmd.find-next" => 8,
                "cmd.find-previous" => 8,
                "cmd.replace" => 6,
                "cmd.replace-all" => 6,
                "cmd.toggle-match-case" => 3,
                "cmd.toggle-whole-word" => 3,
                "cmd.toggle-regular-expression-search" => 3,
                _ => 0,
            };

        if (context.SourceControlVisible)
            boost += id switch
            {
                "cmd.git-refresh" => 8,
                "cmd.git-commit" => 7,
                "cmd.git-stage-all" => 6,
                "cmd.git-pull" => 5,
                "cmd.git-push" => 5,
                _ => 0,
            };

        if (context.AtlasVisible)
            boost += id.StartsWith("cmd.atlas-", StringComparison.Ordinal) ? 12 : 0;

        if (context.SplitVisible)
            boost += id switch
            {
                "cmd.focus-first-editor-group" => 8,
                "cmd.focus-second-editor-group" => 8,
                "cmd.focus-other-editor-pane" => 8,
                "cmd.toggle-split-editor" => 4,
                _ => 0,
            };
        else if (context.OpenEditorCount > 1)
            boost += id == "cmd.toggle-split-editor" ? 8 : 0;

        if (context.HasBookmarks)
            boost += id == "cmd.show-bookmarks" ? 6 : 0;
        else if (context.EditorFocused)
            boost += id == "cmd.toggle-bookmark" ? 3 : 0;

        return Math.Clamp(boost, 0, 24);
    }

    public static IReadOnlyDictionary<string, double> BuildPaletteContextBoosts(
        InsightLearningSnapshot snapshot,
        InsightSuggestionContext context)
    {
        var boosts = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!snapshot.LearningEnabled || !snapshot.QuickActionsLearningEnabled)
            return boosts;

        foreach (var preference in snapshot.QuickActions)
        {
            var commandId = QuickActionIdentity.PaletteCommandForAction(preference.ActionId);
            if (commandId.Length == 0 || QuickActionIdentity.IsSettingsChangeCommand(commandId)) continue;
            var tier = QuickActionContext.Tier(
                preference.ContextKey,
                context.Extension,
                context.Focus,
                context.FolderOpen,
                context.TerminalSupported);
            if (tier < 0) continue;
            var strength = Math.Clamp(preference.Strength, 0d, 1d);
            var boost = strength * (tier == 2 ? 22 : tier == 1 ? 14 : 7);
            if (boost <= 0) continue;
            boosts[commandId] = boosts.TryGetValue(commandId, out var existing)
                ? Math.Max(existing, boost)
                : boost;
        }

        return boosts;
    }

    public static double CommandContextBoost(
        string? commandId,
        string? category,
        InsightSuggestionContext context,
        IReadOnlyDictionary<string, double> learnedBoosts)
    {
        var boost = CategoryAffinity(category, context) + SpecificCommandBoost(commandId, context);
        if (!string.IsNullOrWhiteSpace(commandId) && learnedBoosts.TryGetValue(commandId, out var learned))
            boost += learned;
        return Math.Clamp(boost, 0, MaximumPaletteContextBoost);
    }
}
