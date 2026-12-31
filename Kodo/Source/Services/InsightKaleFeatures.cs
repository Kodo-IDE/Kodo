// Licensed under the GNU GPL-v3.0
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Kodo.Insight;

internal static class InsightKaleFeatures
{
    public static string[] QuickAction(string actionId, double preferenceStrength, IEnumerable<string>? learningFeatures)
    {
        var features = new List<string>(26)
        {
            $"item:{actionId}",
            $"pref:{StrengthBucket(preferenceStrength)}",
        };
        var count = 0;
        foreach (var raw in learningFeatures ?? Array.Empty<string>())
        {
            var feature = Clean(raw);
            if (feature.Length == 0) continue;
            features.Add($"f:{feature}");
            var cross = $"x:{actionId}|{feature}";
            if (cross.Length <= 80) features.Add(cross);
            if (++count >= 12) break;
        }
        return features.ToArray();
    }

    public static string[] Completion(KaleSuggestionView suggestion, string prefix, string extension, bool afterDot)
    {
        var text = suggestion.Text ?? string.Empty;
        var normalizedPrefix = (prefix ?? string.Empty).ToLowerInvariant();
        var normalizedText = text.ToLowerInvariant();
        var ext = string.IsNullOrWhiteSpace(extension) ? "none" : Clean(extension);
        if (ext.Length == 0) ext = "none";
        var kind = suggestion.Kind.ToLowerInvariant();
        var features = new List<string>(18)
        {
            $"kind:{kind}",
            $"source:{Clean(suggestion.Source)}",
            $"ext:{ext}",
            $"prefix-len:{LengthBucket(normalizedPrefix.Length, 1, 2, 3, 5, 8)}",
            $"text-len:{LengthBucket(text.Length, 3, 6, 10, 16, 24)}",
            $"freq:{FrequencyBucket(suggestion.Frequency)}",
            $"case:{(text.Length > 0 && char.IsUpper(text[0]) ? "upper" : "lower")}",
            $"prefix-case:{(text.StartsWith(prefix ?? string.Empty, StringComparison.Ordinal) ? "exact" : "fold")}",
            $"dot:{afterDot}",
            $"kind-ext:{kind}|{ext}",
            $"prefix-text:{(normalizedText.StartsWith(normalizedPrefix, StringComparison.Ordinal) ? "yes" : "no")}",
        };
        return features.ToArray();
    }

    public static string[] PaletteCommandCompact(string commandId, double preferenceStrength)
    {
        var id = Clean(commandId);
        return
        [
            $"item:{id}",
            $"pref:{StrengthBucket(preferenceStrength)}",
        ];
    }

    public static string[] HintText(string text, QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context)
    {
        var value = (text ?? string.Empty).Trim();
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var kind = candidate.Kind.ToString().ToLowerInvariant();
        var group = Clean(candidate.Group);
        var features = new List<string>(16)
        {
            $"kind:{kind}",
            $"len:{LengthBucket(value.Length, 48, 72, 100, 140, 190)}",
            $"words:{LengthBucket(words, 6, 10, 15, 22, 30)}",
            $"urgent:{candidate.Urgent || candidate.Immediate}",
            $"fresh:{candidate.Fresh}",
            $"actionable:{QuickAccessHintScoring.IsActionable(candidate)}",
            $"focus:{Clean(QuickActionContext.NormalizeFocus(context.Focus))}",
            $"shortcut:{value.Contains('+', StringComparison.Ordinal)}",
            $"count:{HasDigit(value)}",
            $"shown:{CountBucket(state?.ShownCount ?? 0)}",
            $"dismissed:{CountBucket(state?.DismissCount ?? 0)}",
        };
        if (group.Length > 0) features.Add($"group:{group}");
        if (candidate.Inputs?.Reason is { Length: > 0 } reason)
            features.Add($"reason:{Clean(reason)}");
        return features.ToArray();
    }

    public static string[] PaletteCommand(
        string commandId,
        string title,
        string category,
        string keywords,
        string detail,
        string query,
        InsightSuggestionContext context,
        double preferenceBoost,
        double recencyBoost,
        double contextBoost)
    {
        var id = Clean(commandId.Length > 0 ? commandId : title);
        var slug = Clean(QuickActionContext.NormalizeCategory(category));
        if (slug.Length == 0) slug = "command";
        var ext = Clean(context.Extension.Length > 0 ? context.Extension : "none");
        if (ext.Length == 0) ext = "none";
        var focus = Clean(context.Focus.Length > 0 ? context.Focus : "app");
        if (focus.Length == 0) focus = "app";
        var normalizedQuery = (query ?? string.Empty).Trim().ToLowerInvariant();
        var features = new List<string>(34)
        {
            $"item:{id}",
            $"category:{slug}",
            $"focus:{focus}",
            $"ext:{ext}",
            $"pref:{StrengthBucket(preferenceBoost)}",
            $"recency:{AmountBucket(recencyBoost, 2, 5, 7)}",
            $"context:{AmountBucket(contextBoost, 8, 20, 35, 50)}",
            $"query-len:{LengthBucket(normalizedQuery.Length, 0, 3, 6, 12)}",
            $"cat-focus:{slug}|{focus}",
            $"cat-ext:{slug}|{ext}",
        };
        if (context.FolderOpen) features.Add("folder");
        if (context.TerminalVisible || context.TerminalFocused) features.Add("terminal");
        if (context.SearchVisible) features.Add("search");
        if (context.SourceControlVisible) features.Add("git");
        if (context.AtlasVisible) features.Add("atlas");
        if (context.HomeVisible) features.Add("home");
        if (context.SplitVisible) features.Add("split");
        if (context.DirtyTabCount > 0) features.Add("dirty");
        if (context.HasSelection) features.Add("selection");
        if (context.HasDiagnostics) features.Add("diagnostics");
        if (context.HasBookmarks) features.Add("bookmarks");
        if (context.EditorFocused) features.Add("editor-focus");
        var cross = $"item-focus:{id}|{focus}";
        if (cross.Length <= 80) features.Add(cross);

        if (normalizedQuery.Length > 0)
        {
            var titleLower = title.ToLowerInvariant();
            var keywordsLower = keywords.ToLowerInvariant();
            var detailLower = detail.ToLowerInvariant();
            var categoryLower = category.ToLowerInvariant();
            if (string.Equals(titleLower, normalizedQuery, StringComparison.Ordinal)) features.Add("title-exact");
            if (titleLower.StartsWith(normalizedQuery, StringComparison.Ordinal)) features.Add("title-prefix");
            var titleMatches = 0;
            var keywordMatches = 0;
            var detailMatches = 0;
            var categoryMatches = 0;
            foreach (var token in normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Take(4))
            {
                if (titleLower.Contains(token, StringComparison.Ordinal)) titleMatches++;
                if (keywordsLower.Contains(token, StringComparison.Ordinal)) keywordMatches++;
                if (detailLower.Contains(token, StringComparison.Ordinal)) detailMatches++;
                if (categoryLower.Contains(token, StringComparison.Ordinal)) categoryMatches++;
            }
            if (titleMatches > 0) features.Add($"title-matches:{CountBucket(titleMatches)}");
            if (keywordMatches > 0) features.Add($"keyword-matches:{CountBucket(keywordMatches)}");
            if (detailMatches > 0) features.Add($"detail-matches:{CountBucket(detailMatches)}");
            if (categoryMatches > 0) features.Add($"category-matches:{CountBucket(categoryMatches)}");
            features.Add($"title-len:{LengthBucket(title.Length, 6, 12, 20, 30)}");
        }
        return features.ToArray();
    }

    public static string[] PaletteFile(
        string fileName,
        string relative,
        string directory,
        string query,
        bool open,
        bool recent,
        int boost)
    {
        var name = fileName ?? string.Empty;
        var nameLower = name.ToLowerInvariant();
        var relativeLower = (relative ?? string.Empty).ToLowerInvariant();
        var directoryLower = (directory ?? string.Empty).ToLowerInvariant();
        var ext = Path.GetExtension(name);
        if (string.IsNullOrWhiteSpace(ext)) ext = "none";
        var normalizedQuery = (query ?? string.Empty).Trim().ToLowerInvariant();
        var features = new List<string>(26)
        {
            $"ext:{Clean(ext)}",
            $"name-len:{LengthBucket(name.Length, 4, 8, 14, 24)}",
            $"depth:{DepthBucket(relativeLower)}",
            $"open:{open}",
            $"recent:{recent}",
            $"boost:{AmountBucket(boost, 1, 30, 60)}",
            $"query-len:{LengthBucket(normalizedQuery.Length, 0, 3, 6, 12)}",
        };
        if (normalizedQuery.Length > 0)
        {
            if (string.Equals(nameLower, normalizedQuery, StringComparison.Ordinal)) features.Add("name-exact");
            if (nameLower.StartsWith(normalizedQuery, StringComparison.Ordinal)) features.Add("name-prefix");
            var nameMatches = 0;
            var pathMatches = 0;
            var directoryMatches = 0;
            foreach (var token in normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Take(4))
            {
                if (nameLower.Contains(token, StringComparison.Ordinal)) nameMatches++;
                if (relativeLower.Contains(token, StringComparison.Ordinal)) pathMatches++;
                if (directoryLower.Contains(token, StringComparison.Ordinal)) directoryMatches++;
            }
            if (nameMatches > 0) features.Add($"name-matches:{CountBucket(nameMatches)}");
            if (pathMatches > 0) features.Add($"path-matches:{CountBucket(pathMatches)}");
            if (directoryMatches > 0) features.Add($"directory-matches:{CountBucket(directoryMatches)}");
        }
        return features.ToArray();
    }

    public static string[] PaletteSymbol(
        string name,
        string kind,
        int lineNumber,
        int currentLine,
        string query)
    {
        var symbolName = name ?? string.Empty;
        var nameLower = symbolName.ToLowerInvariant();
        var kindKey = string.IsNullOrWhiteSpace(kind) ? "symbol" : Clean(kind);
        if (kindKey.Length == 0) kindKey = "symbol";
        var normalizedQuery = (query ?? string.Empty).Trim().ToLowerInvariant();
        var distance = currentLine > 0 && lineNumber > 0 ? Math.Abs(lineNumber - currentLine) : -1;
        var features = new List<string>(22)
        {
            $"kind:{kindKey}",
            $"name-len:{LengthBucket(symbolName.Length, 4, 8, 14, 24)}",
            $"line-dist:{DistanceBucket(distance)}",
            $"seen-document:{distance >= 0}",
            $"query-len:{LengthBucket(normalizedQuery.Length, 0, 3, 6, 12)}",
            $"case:{(symbolName.Length > 0 && char.IsUpper(symbolName[0]) ? "upper" : "lower")}",
        };
        if (normalizedQuery.Length > 0)
        {
            if (string.Equals(nameLower, normalizedQuery, StringComparison.Ordinal)) features.Add("name-exact");
            if (nameLower.StartsWith(normalizedQuery, StringComparison.Ordinal)) features.Add("name-prefix");
            var nameMatches = 0;
            foreach (var token in normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Take(4))
                if (nameLower.Contains(token, StringComparison.Ordinal)) nameMatches++;
            if (nameMatches > 0) features.Add($"name-matches:{CountBucket(nameMatches)}");
        }
        return features.ToArray();
    }

    public static string[] Hint(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context)
    {
        var focus = Clean(InsightSuggestionEngine.ResolveFocus(
            context.HomeVisible,
            context.AtlasVisible,
            context.TerminalFocused,
            context.SearchVisible,
            context.SourceControlVisible,
            context.EditorFocused));
        if (!string.IsNullOrWhiteSpace(context.Focus)) focus = Clean(QuickActionContext.NormalizeFocus(context.Focus));
        if (focus.Length == 0) focus = "app";
        var kind = candidate.Kind.ToString().ToLowerInvariant();
        var group = Clean(candidate.Group);
        var item = Clean(candidate.Id);
        var extension = Clean(context.Extension);
        if (extension.Length == 0) extension = "none";
        var shown = state?.ShownCount ?? 0;
        var dismissed = state?.DismissCount ?? 0;
        var features = new List<string>(32)
        {
            $"kind:{kind}",
            $"focus:{focus}",
            $"ext:{extension}",
            $"fresh:{candidate.Fresh}",
            $"purposeful:{candidate.Purposeful}",
            $"actionable:{QuickAccessHintScoring.IsActionable(candidate)}",
            $"priority:{QuickAccessHintPolicies.For(candidate.Kind).Priority}",
            $"urgent:{candidate.Urgent}",
            $"immediate:{candidate.Immediate}",
            $"workflow:{candidate.WorkflowEvidence}",
            $"shortcut:{candidate.ShortcutId.Length > 0}",
            $"command:{candidate.CommandId.Length > 0}",
            $"shown:{CountBucket(shown)}",
            $"dismissed:{CountBucket(dismissed)}",
            $"discovered:{state?.DiscoveredAtUtc is not null}",
            $"benefit:{AmountBucket(candidate.Benefit, 40, 60, 80)}",
            $"relevance:{AmountBucket(candidate.Relevance, 60, 80, 95)}",
            $"shown-ago:{RecencyBucket(state?.LastShownAtUtc, context.UtcNow)}",
            $"dismissed-ago:{RecencyBucket(state?.DismissedAtUtc, context.UtcNow)}",
        };
        if (shown > 0)
        {
            var dismissRate = dismissed / (double)shown;
            features.Add($"dismiss-rate:{(dismissRate < 0.25 ? "low" : dismissRate < 0.6 ? "mid" : "high")}");
        }
        if (item.Length > 0) features.Add($"item:{item}");
        if (group.Length > 0) features.Add($"group:{group}");
        if (candidate.Inputs?.Reason is { Length: > 0 } reasonToken)
        {
            var cleanReason = Clean(reasonToken);
            if (cleanReason.Length > 0) features.Add($"reason:{cleanReason}");
        }
        features.Add($"file-bookmarks:{CountBucket(context.ActiveFileBookmarkCount)}");
        features.Add($"caret-bookmark:{context.CaretLineHasBookmark}");
        var kindFocus = $"kind-focus:{kind}|{focus}";
        if (kindFocus.Length <= 80) features.Add(kindFocus);
        if (group.Length > 0)
        {
            var groupFocus = $"group-focus:{group}|{focus}";
            if (groupFocus.Length <= 80) features.Add(groupFocus);
        }
        var intent = Clean(candidate.Inputs?.Intent ?? string.Empty);
        if (intent.Length > 0)
        {
            var intentFeature = $"intent:{intent}";
            if (intentFeature.Length <= 80) features.Add(intentFeature);
            var intentFocus = $"intent-focus:{intent}|{focus}";
            if (intentFocus.Length <= 80) features.Add(intentFocus);
        }
        var local = context.UtcNow.ToLocalTime();
        var hour = local.Hour;
        var timePart = hour < 5 ? "night" : hour < 12 ? "morning" : hour < 17 ? "afternoon" : hour < 21 ? "evening" : "night";
        var dayPart = local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? "weekend" : "weekday";
        features.Add($"when:{dayPart}-{timePart}");
        var contextFlags = new List<string>(12);
        if (context.FolderOpen) contextFlags.Add("folder");
        if (context.DirtyTabCount > 0) contextFlags.Add($"dirty{CountBucket(context.DirtyTabCount)}");
        if (context.HasDiagnostics) contextFlags.Add("diag");
        if (context.HasSelection) contextFlags.Add("sel");
        if (context.ActiveFileBookmarkCount > 0) contextFlags.Add($"filebm{CountBucket(context.ActiveFileBookmarkCount)}");
        if (context.CaretLineHasBookmark) contextFlags.Add("bmcaret");
        if (context.SplitVisible || context.HasMultipleOpenEditors) contextFlags.Add("multi");
        if (context.SearchVisible) contextFlags.Add("search");
        if (context.SourceControlVisible) contextFlags.Add("git");
        if (context.MarketplaceVisible) contextFlags.Add("market");
        if (context.TerminalVisible) contextFlags.Add("term");
        if (context.BuildAvailable || context.RunAvailable) contextFlags.Add("build");
        if (context.ExtensionUpdatesAvailable > 0 || context.CompilerUpdatesAvailable > 0 || context.AppUpdateAvailable) contextFlags.Add("updates");
        if (context.QuickActionPreferences.Count == 0 && context.PalettePreferences.Count == 0) contextFlags.Add("noexp");
        var contextSignature = contextFlags.Count == 0 ? "plain" : string.Join("-", contextFlags);
        if (contextSignature.Length <= 72) features.Add($"ctx:{contextSignature}");
        if (context.ExtensionUpdatesAvailable > 0) features.Add($"updates:ext-{CountBucket(context.ExtensionUpdatesAvailable)}");
        if (context.CompilerUpdatesAvailable > 0) features.Add($"updates:compiler-{CountBucket(context.CompilerUpdatesAvailable)}");
        if (context.AppUpdateAvailable) features.Add("updates:app");
        features.Add($"git-ahead:{CountBucket(context.SourceControlAhead)}");
        features.Add($"git-behind:{CountBucket(context.SourceControlBehind)}");
        features.Add($"git-staged:{CountBucket(context.SourceControlStagedCount)}");
        features.Add($"git-unstaged:{CountBucket(context.SourceControlUnstagedCount)}");
        var preference = CommandPreference(candidate.CommandId, context);
        if (preference.Strength > 0)
        {
            features.Add($"pref:{StrengthBucket(preference.Strength)}");
            features.Add($"pref-ago:{RecencyBucket(preference.LastUsedUtc, context.UtcNow)}");
        }
        var quickPreference = QuickActionPreferenceStrength(candidate.CommandId, context);
        if (quickPreference > 0) features.Add($"quick-pref:{StrengthBucket(quickPreference)}");
        var association = QueryAssociationStrength(candidate.CommandId, context);
        if (association > 0) features.Add($"assoc:{StrengthBucket(association)}");
        return features.ToArray();
    }

    private static (double Strength, DateTime? LastUsedUtc) CommandPreference(string commandId, QuickAccessHintContext context)
    {
        if (commandId.Length == 0 || !context.LearningEnabled || !context.PaletteLearningEnabled) return (0, null);
        var best = 0d;
        DateTime? bestUsed = null;
        foreach (var preference in context.PalettePreferences)
        {
            if (!string.Equals(preference.CommandId, commandId, StringComparison.Ordinal)) continue;
            if (!IsRecent(preference.LastUsedUtc, context.UtcNow)) continue;
            if (preference.Strength <= best) continue;
            best = preference.Strength;
            bestUsed = preference.LastUsedUtc;
        }
        return (best, bestUsed);
    }

    private static double QuickActionPreferenceStrength(string commandId, QuickAccessHintContext context)
    {
        if (commandId.Length == 0 || !context.LearningEnabled || !context.QuickActionsLearningEnabled) return 0;
        var best = 0d;
        foreach (var preference in context.QuickActionPreferences)
        {
            if (preference.Strength <= best) continue;
            if (!IsRecent(preference.LastUsedUtc, context.UtcNow)) continue;
            if (!string.Equals(QuickActionIdentity.PaletteCommandForAction(preference.ActionId), commandId, StringComparison.Ordinal)) continue;
            best = preference.Strength;
        }
        return best;
    }

    private static double QueryAssociationStrength(string commandId, QuickAccessHintContext context)
    {
        if (commandId.Length == 0 || !context.LearningEnabled || !context.PaletteLearningEnabled) return 0;
        var best = 0d;
        foreach (var association in context.QueryAssociations)
        {
            if (association.Strength <= best) continue;
            if (!IsRecent(association.LastUsedUtc, context.UtcNow)) continue;
            if (!string.Equals(association.CommandId, commandId, StringComparison.Ordinal)) continue;
            best = association.Strength;
        }
        return best;
    }

    private static bool IsRecent(DateTime lastUsedUtc, DateTime utcNow) =>
        utcNow - lastUsedUtc <= QuickAccessHintScoring.LearnedPreferenceRecency;

    private static string RecencyBucket(DateTime? timestamp, DateTime utcNow)
    {
        if (timestamp is null) return "never";
        var age = utcNow.ToUniversalTime() - timestamp.Value.ToUniversalTime();
        if (age < TimeSpan.Zero) return "never";
        if (age <= TimeSpan.FromMinutes(10)) return "fresh";
        if (age <= TimeSpan.FromHours(1)) return "hour";
        if (age <= TimeSpan.FromDays(1)) return "day";
        if (age <= TimeSpan.FromDays(7)) return "week";
        return "old";
    }

    public static string[] PaletteQuery(
        string normalizedQuery,
        string commandId,
        double associationSimilarity,
        double associationStrength)
    {
        var query = (normalizedQuery ?? string.Empty).ToLowerInvariant();
        var id = Clean(commandId);
        var features = new List<string>(20)
        {
            $"item:{id}",
            $"query-len:{LengthBucket(query.Length, 2, 5, 9, 16)}",
        };
        var family = id.StartsWith("cmd.", StringComparison.Ordinal)
            ? id[4..].Split(['-', '.', '_'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? id
            : id.Split(['-', '.', '_'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? id;
        if (family.Length > 0) features.Add($"family:{Clean(family)}");
        if (associationSimilarity > 0)
        {
            features.Add($"assoc-sim:{StrengthBucket(associationSimilarity)}");
            features.Add($"assoc-strength:{StrengthBucket(associationStrength)}");
        }
        var wordCount = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (wordCount > 0) features.Add($"query-words:{CountBucket(wordCount)}");
        return features.ToArray();
    }

    public static string StrengthBucket(double strength)
    {
        if (!double.IsFinite(strength) || strength <= 0) return "0";
        if (strength < 0.25) return "1";
        if (strength < 0.55) return "2";
        if (strength < 0.85) return "3";
        return "4";
    }

    private static string AmountBucket(double value, double low, double mid, double high, double top = double.MaxValue)
    {
        if (!double.IsFinite(value) || value <= 0) return "0";
        if (value < low) return "1";
        if (value < mid) return "2";
        if (value < high) return "3";
        if (value < top) return "4";
        return "5";
    }

    private static string CountBucket(int count) =>
        count <= 0 ? "0" : count == 1 ? "1" : count <= 3 ? "2" : count <= 6 ? "3" : "4";

    private static string FrequencyBucket(int frequency) =>
        frequency <= 0 ? "0" : frequency == 1 ? "1" : frequency <= 3 ? "2" : "3";

    private static string LengthBucket(int length, int first, int second, int third, int fourth, int fifth = int.MaxValue) =>
        length <= 0 ? "0" : length <= first ? "1" : length <= second ? "2" : length <= third ? "3" : length <= fourth ? "4" : length <= fifth ? "5" : "6";

    private static string DepthBucket(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return "0";
        var depth = relativePath.Count(character => character is '/' or '\\');
        return depth <= 0 ? "0" : depth == 1 ? "1" : depth <= 2 ? "2" : depth <= 4 ? "3" : "4";
    }

    private static string DistanceBucket(int distance) =>
        distance < 0 ? "none" : distance == 0 ? "0" : distance <= 10 ? "1" : distance <= 50 ? "2" : distance <= 200 ? "3" : "4";

    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim().ToLowerInvariant();
        if (trimmed.Length > 64) trimmed = trimmed[..64];
        return IsSafeToken(trimmed) ? trimmed : string.Empty;
    }

    private static bool IsSafeToken(string value) =>
        value.Length > 0 &&
        value.IndexOfAny(['\r', '\n', '\t', '\\', '/', '\u001f']) < 0;

    public static string[] HintTextFeatures(string text, QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context) =>
        HintText(text, candidate, state, context);

    private static bool HasDigit(string value) => value.Any(char.IsDigit);

    internal readonly record struct KaleSuggestionView(
        string Text,
        string Kind,
        string Source,
        int Frequency);
}
