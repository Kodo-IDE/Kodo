// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Kodo.Kale;

public static class KaleHintTextGenerator
{
    private static readonly Dictionary<string, string[]> AllowedPlaceholders = new(StringComparer.Ordinal)
    {
        ["shortcut"] = ["<SHORTCUT>", "<ACTION>"],
        ["intro"] = [],
        ["atlas-filter-fallback"] = [],
        ["atlas-activate"] = [],
        ["atlas-zoom"] = [],
        ["sticky-scroll"] = [],
        ["quick-fix"] = [],
        ["problems"] = ["<DETAIL>", "<SHORTCUT>"],
        ["save-all"] = ["<COUNT>", "<SHORTCUT>", "<ACTION>"],
        ["save-one"] = ["<COUNT>", "<SHORTCUT>"],
        ["symbols-large-file"] = ["<COUNT>"],
        ["bookmark-open"] = ["<SHORTCUT>", "<ACTION>"],
        ["extension-update-one"] = ["<NAME>"],
        ["extension-update-one-generic"] = ["<COUNT>"],
        ["extension-update-one-marketplace"] = ["<NAME>"],
        ["extension-update-one-generic-marketplace"] = ["<COUNT>"],
        ["extension-updates-all"] = ["<COUNT>"],
        ["extension-updates-marketplace"] = ["<COUNT>"],
        ["compiler-update-one"] = ["<NAME>"],
        ["compiler-update-one-generic"] = ["<COUNT>"],
        ["compiler-updates-all"] = ["<COUNT>"],
        ["app-update-install-version"] = ["<DETAIL>"],
        ["app-update-install"] = [],
        ["app-update-check"] = [],
        ["git-push"] = [],
        ["git-push-one"] = ["<COUNT>"],
        ["git-push-many"] = ["<COUNT>"],
        ["git-pull"] = [],
        ["git-pull-one"] = ["<COUNT>"],
        ["git-pull-many"] = ["<COUNT>"],
        ["git-stage-all"] = ["<COUNT>"],
        ["git-stage-one"] = ["<COUNT>"],
        ["git-stage-many"] = ["<COUNT>"],
        ["git-commit-staged"] = ["<COUNT>"],
        ["git-commit-one"] = ["<COUNT>"],
        ["git-commit-many"] = ["<COUNT>"],
        ["next-time-query-shortcut"] = ["<SHORTCUT>", "<ACTION>", "<QUERY>"],
        ["next-time-query-no-shortcut"] = ["<ACTION>", "<QUERY>"],
        ["next-time-action-extension"] = ["<SHORTCUT>", "<ACTION>", "<EXTENSION>"],
        ["next-time-action-here"] = ["<SHORTCUT>", "<ACTION>"],
        ["next-time-action-palette"] = ["<ACTION>"],
        ["favourite-activity-bar-shortcut"] = ["<SHORTCUT>", "<ACTION>"],
        ["favourite-activity-bar-no-shortcut"] = ["<ACTION>"],
        ["favourite-palette-shortcut"] = ["<SHORTCUT>", "<ACTION>"],
        ["favourite-palette-no-shortcut"] = ["<ACTION>"],
        ["favourite-shortcut"] = ["<SHORTCUT>", "<ACTION>"],
        ["favourite-no-shortcut"] = ["<ACTION>"],
        ["build-current"] = [],
        ["run-current"] = [],
        ["search-selection-project"] = [],
        ["search-selection-file"] = [],
    };

    private static readonly Dictionary<string, HashSet<string>> AllowedKeywords = new(StringComparer.Ordinal)
    {
        ["marketplace"] = new(StringComparer.Ordinal)
        {
            "extension-update-one", "extension-update-one-generic", "extension-update-one-marketplace",
            "extension-update-one-generic-marketplace", "extension-updates-all", "extension-updates-marketplace",
        },
        ["compiler"] = new(StringComparer.Ordinal)
        {
            "compiler-update-one", "compiler-update-one-generic", "compiler-updates-all",
            "build-current", "run-current",
        },
        ["compilers"] = new(StringComparer.Ordinal)
        {
            "compiler-update-one", "compiler-update-one-generic", "compiler-updates-all",
        },
        ["command palette"] = new(StringComparer.Ordinal)
        {
            "quick-fix", "symbols-large-file", "next-time-action-palette", "favourite-activity-bar-no-shortcut",
            "favourite-palette-shortcut", "favourite-palette-no-shortcut", "favourite-no-shortcut",
        },
        ["activity bar"] = new(StringComparer.Ordinal)
        {
            "favourite-activity-bar-shortcut", "favourite-activity-bar-no-shortcut",
        },
        ["quick fix"] = new(StringComparer.Ordinal) { "quick-fix" },
        ["problem"] = new(StringComparer.Ordinal) { "problems", "quick-fix" },
        ["problems"] = new(StringComparer.Ordinal) { "problems", "quick-fix" },
        ["bookmark"] = new(StringComparer.Ordinal) { "bookmark-open" },
        ["bookmarks"] = new(StringComparer.Ordinal) { "bookmark-open" },
        ["filter"] = new(StringComparer.Ordinal) { "atlas-filter-fallback" },
        ["double-click"] = new(StringComparer.Ordinal) { "atlas-activate" },
        ["zoom"] = new(StringComparer.Ordinal) { "atlas-zoom" },
        ["pan"] = new(StringComparer.Ordinal) { "atlas-zoom" },
        ["map"] = new(StringComparer.Ordinal) { "atlas-filter-fallback", "atlas-activate", "atlas-zoom" },
        ["sticky scroll"] = new(StringComparer.Ordinal) { "sticky-scroll" },
        ["extension"] = new(StringComparer.Ordinal)
        {
            "extension-update-one", "extension-update-one-generic", "extension-update-one-marketplace",
            "extension-update-one-generic-marketplace", "extension-updates-all", "extension-updates-marketplace",
        },
        ["extensions"] = new(StringComparer.Ordinal)
        {
            "extension-update-one", "extension-update-one-generic", "extension-update-one-marketplace",
            "extension-update-one-generic-marketplace", "extension-updates-all", "extension-updates-marketplace",
        },
        ["branch"] = new(StringComparer.Ordinal)
        {
            "git-push", "git-push-one", "git-push-many", "git-pull", "git-pull-one", "git-pull-many",
        },
        ["remote"] = new(StringComparer.Ordinal)
        {
            "git-push", "git-push-one", "git-push-many", "git-pull", "git-pull-one", "git-pull-many",
        },
        ["commit"] = new(StringComparer.Ordinal)
        {
            "git-stage-all", "git-stage-one", "git-stage-many", "git-commit-staged", "git-commit-one",
            "git-commit-many", "git-push", "git-push-one", "git-push-many", "git-pull-one", "git-pull-many",
        },
        ["commits"] = new(StringComparer.Ordinal)
        {
            "git-push", "git-push-one", "git-push-many", "git-pull-one", "git-pull-many",
        },
        ["staged"] = new(StringComparer.Ordinal)
        {
            "git-commit-staged", "git-commit-one", "git-commit-many", "git-stage-all", "git-stage-one",
            "git-stage-many", "git-push-one", "git-push-many",
        },
        ["unstaged"] = new(StringComparer.Ordinal)
        {
            "git-stage-all", "git-stage-one", "git-stage-many",
        },
        ["stage"] = new(StringComparer.Ordinal)
        {
            "git-stage-all", "git-stage-one", "git-stage-many",
        },
        ["push"] = new(StringComparer.Ordinal)
        {
            "git-push", "git-push-one", "git-push-many",
        },
        ["pull"] = new(StringComparer.Ordinal)
        {
            "git-pull", "git-pull-one", "git-pull-many",
        },
        ["symbol"] = new(StringComparer.Ordinal) { "symbols-large-file" },
        ["symbols"] = new(StringComparer.Ordinal) { "symbols-large-file" },
        ["@"] = new(StringComparer.Ordinal) { "symbols-large-file" },
        ["kodo"] = new(StringComparer.Ordinal)
        {
            "intro", "app-update-install-version", "app-update-install", "app-update-check",
        },
        ["insight"] = new(StringComparer.Ordinal)
        {
            "favourite-activity-bar-shortcut", "favourite-activity-bar-no-shortcut",
            "favourite-palette-shortcut", "favourite-palette-no-shortcut",
            "favourite-shortcut", "favourite-no-shortcut",
        },
        ["next time"] = new(StringComparer.Ordinal)
        {
            "next-time-query-shortcut", "next-time-query-no-shortcut", "next-time-action-extension",
            "next-time-action-here", "next-time-action-palette", "favourite-activity-bar-shortcut",
        },
    };

    private static readonly string[] ForbiddenFeatureWords =
    [
        "terminal", "git", "github", "editor", "sidebar", "explorer", "search panel", "settings",
        "theme", "extension manager", "marketplace tab", "shortcut editor", "account", "login",
    ];

    private static readonly Dictionary<string, string[]> RequiredTopicWords = new(StringComparer.Ordinal)
    {
        ["intro"] = ["hint", "hints"],
        ["atlas-filter-fallback"] = ["filter"],
        ["atlas-activate"] = ["file", "folder"],
        ["atlas-zoom"] = ["zoom", "pan"],
        ["sticky-scroll"] = ["sticky scroll"],
        ["quick-fix"] = ["quick fix"],
        ["app-update-install-version"] = ["install", "update"],
        ["app-update-install"] = ["install"],
        ["app-update-check"] = ["check"],
        ["git-push"] = ["push"],
        ["git-push-one"] = ["push"],
        ["git-push-many"] = ["push"],
        ["git-pull"] = ["pull"],
        ["git-pull-one"] = ["pull"],
        ["git-pull-many"] = ["pull"],
        ["git-stage-all"] = ["stage", "staged", "unstaged"],
        ["git-stage-one"] = ["stage", "staged", "unstaged"],
        ["git-stage-many"] = ["stage", "staged", "unstaged"],
        ["git-commit-staged"] = ["commit"],
        ["git-commit-one"] = ["commit"],
        ["git-commit-many"] = ["commit"],
        ["build-current"] = ["build", "compiler"],
        ["run-current"] = ["run", "compiler"],
        ["search-selection-project"] = ["search", "find"],
        ["search-selection-file"] = ["search", "find"],
    };

    public static KaleGenerationOptions DefaultOptions { get; } = new()
    {
        MaxTokens = 96,
        MaxCharacters = 220,
        Temperature = 0.35f,
        TopK = 40,
        TopP = 0.95f,
        RepetitionPenalty = 1.15f,
        Seed = 2606,
    };

    public static bool IsKnownIntent(string? intent) =>
        !string.IsNullOrWhiteSpace(intent) && AllowedPlaceholders.ContainsKey(intent);

    public static string NormalizeTone(string? tone) =>
        string.Equals(tone, "urgent", StringComparison.Ordinal) ? "urgent" : "calm";

    public static string BuildPrompt(QuickAccessHintInputs inputs, string tone) =>
        $"[H {inputs.Intent} {NormalizeTone(tone)}] ";

    public static string Generate(
        QuickAccessHintInputs inputs,
        string tone,
        KaleLanguageModel? model,
        KaleGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (model is null || !IsKnownIntent(inputs.Intent)) return string.Empty;
        return KaleTextGenerator.GenerateAccepted(
            model,
            BuildPrompt(inputs, tone),
            options ?? DefaultOptions,
            6,
            raw => ValidateAndDecode(inputs, tone, raw, out var text) ? text : null,
            cancellationToken) ?? string.Empty;
    }

    public static bool ValidateAndDecode(
        QuickAccessHintInputs inputs,
        string tone,
        string rawText,
        out string text)
    {
        text = string.Empty;
        if (!IsKnownIntent(inputs.Intent)) return false;
        var raw = (rawText ?? string.Empty).Trim();
        if (raw.Length == 0 || raw.Length > 240) return false;
        if (!KaleTextValidation.IsAsciiPrintable(raw)) return false;
        if (KaleTextValidation.HasUnsafeCharacters(raw, out var containsDigit) || containsDigit) return false;
        if (KaleTextValidation.ContainsUnsuitableContent(raw)) return false;
        if (KaleTextValidation.HasRunawayRepetition(raw)) return false;
        if (!KaleTextValidation.HasBalancedParenthesesAndQuotes(raw)) return false;
        if (!KaleTextValidation.EndsWithSentencePunctuation(raw)) return false;
        if (KaleTextValidation.HasSingleWordSentence(raw)) return false;
        if (raw.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3) return false;

        var expectedPlaceholders = AllowedPlaceholders[inputs.Intent];
        var expectedSet = expectedPlaceholders.ToHashSet(StringComparer.Ordinal);
        if (!KaleTextValidation.HasOnlyAllowedPlaceholders(raw, expectedSet, out var found) ||
            found.Distinct(StringComparer.Ordinal).Count() != found.Count)
            return false;
        var foundSet = found.ToHashSet(StringComparer.Ordinal);
        if (!expectedSet.SetEquals(foundSet)) return false;
        if (!ValidateFeatureClaims(inputs.Intent, raw)) return false;
        if (!ValidateTopicAndDirection(inputs.Intent, raw)) return false;
        if (!InputsAreSafe(inputs)) return false;

        var resolved = raw;
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var placeholder in expectedPlaceholders)
        {
            var value = ValueFor(placeholder, inputs);
            if (value.Length == 0) return false;
            replacements[placeholder] = value;
        }
        foreach (var pair in replacements)
            resolved = KaleTextValidation.ReplacePlaceholder(resolved, pair.Key, pair.Value);
        resolved = KaleTextValidation.CollapseWhitespace(resolved);
        if (resolved.Length == 0 || resolved.Length > 280) return false;
        if (KaleTextValidation.HasLeftoverPlaceholder(resolved)) return false;
        if (KaleTextValidation.ContainsUnsuitableContent(resolved)) return false;
        if (KaleTextValidation.HasRunawayRepetition(resolved)) return false;
        if (!KaleTextValidation.EndsWithSentencePunctuation(resolved)) return false;
        if (!KaleTextValidation.HasBalancedParenthesesAndQuotes(resolved)) return false;

        if (expectedSet.Contains("<SHORTCUT>") && !resolved.Contains(inputs.Shortcut, StringComparison.Ordinal)) return false;
        if (expectedSet.Contains("<ACTION>") && !resolved.Contains(inputs.Action, StringComparison.OrdinalIgnoreCase)) return false;
        if (expectedSet.Contains("<QUERY>") && !resolved.Contains(inputs.Query, StringComparison.Ordinal)) return false;
        if (expectedSet.Contains("<DETAIL>") && !resolved.Contains(inputs.Detail, StringComparison.Ordinal)) return false;
        if (expectedSet.Contains("<EXTENSION>") && !resolved.Contains(inputs.Extension, StringComparison.Ordinal)) return false;
        if (expectedSet.Contains("<NAME>") && !resolved.Contains(inputs.Name, StringComparison.Ordinal)) return false;
        if (expectedSet.Contains("<COUNT>") &&
            !KaleTextValidation.ContainsWord(resolved, inputs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            return false;

        text = resolved;
        return true;
    }

    private static bool ValidateFeatureClaims(string intent, string raw)
    {
        var lower = raw.ToLowerInvariant();
        foreach (var pair in AllowedKeywords)
        {
            if (!KaleTextValidation.ContainsWord(lower, pair.Key) && !KaleTextValidation.ContainsPhrase(lower, pair.Key))
                continue;
            if (!pair.Value.Contains(intent)) return false;
        }
        foreach (var word in ForbiddenFeatureWords)
        {
            if (KaleTextValidation.ContainsWord(lower, word) || KaleTextValidation.ContainsPhrase(lower, word))
                return false;
        }
        if (lower.Contains(" ctrl", StringComparison.Ordinal) || lower.Contains(" shift", StringComparison.Ordinal) ||
            lower.Contains(" alt", StringComparison.Ordinal) || lower.Contains(" cmd", StringComparison.Ordinal))
            return false;
        return true;
    }

    private static bool ValidateTopicAndDirection(string intent, string raw)
    {
        var lower = raw.ToLowerInvariant();
        if (RequiredTopicWords.TryGetValue(intent, out var required) &&
            !required.Any(word => KaleTextValidation.ContainsWord(lower, word) || KaleTextValidation.ContainsPhrase(lower, word)))
            return false;
        if (intent.StartsWith("git-push", StringComparison.Ordinal))
        {
            if (KaleTextValidation.ContainsWord(lower, "behind") || KaleTextValidation.ContainsWord(lower, "pull"))
                return false;
            if (!KaleTextValidation.ContainsWord(lower, "unpushed") && !KaleTextValidation.ContainsWord(lower, "branch"))
                return false;
        }
        if (intent.StartsWith("git-pull", StringComparison.Ordinal))
        {
            if (KaleTextValidation.ContainsWord(lower, "unpushed") || KaleTextValidation.ContainsWord(lower, "push"))
                return false;
            if (!KaleTextValidation.ContainsWord(lower, "remote") && !KaleTextValidation.ContainsWord(lower, "branch"))
                return false;
        }
        return true;
    }

    private static bool InputsAreSafe(QuickAccessHintInputs inputs)
    {
        foreach (var value in new[] { inputs.Shortcut, inputs.Action, inputs.Query, inputs.Detail, inputs.Extension, inputs.Name })
        {
            if (value.Length == 0) continue;
            if (value.Length > 260) return false;
            if (value.Any(character => character is '\r' or '\n' or '\0' || (char.IsControl(character) && character != '\t')))
                return false;
        }
        return inputs.Count >= 0;
    }

    private static string ValueFor(string placeholder, QuickAccessHintInputs inputs) => placeholder switch
    {
        "<SHORTCUT>" => (inputs.Shortcut ?? string.Empty).Trim(),
        "<ACTION>" => (inputs.Action ?? string.Empty).Trim(),
        "<QUERY>" => (inputs.Query ?? string.Empty).Trim(),
        "<DETAIL>" => (inputs.Detail ?? string.Empty).Trim(),
        "<EXTENSION>" => (inputs.Extension ?? string.Empty).Trim(),
        "<NAME>" => (inputs.Name ?? string.Empty).Trim(),
        "<COUNT>" => inputs.Count > 0 ? inputs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty,
        _ => string.Empty,
    };
}
