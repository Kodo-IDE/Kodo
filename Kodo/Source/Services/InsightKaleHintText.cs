// Licensed under the GNU GPL-v3.0
using Kodo;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Kodo.Insight;

internal enum InsightKaleHintSlot
{
    Shortcut,
    Action,
    Query,
    Detail,
    Count,
    Extension,
    Name,
}

internal static class InsightKaleHintText
{
    private const string StartKey = "start";
    private const string EndKey = "end";
    private const int MaximumTokens = 32;
    private const int MaximumTrainingEpochs = 10;
    private static readonly Lazy<ModelData> Data = new(BuildData);
    private static readonly Lazy<InsightKaleModel> FallbackModel = new(() => new InsightKaleModel());

    internal static string GenerateFallback(QuickAccessHintInputs inputs) =>
        FallbackModel.Value.GenerateHintText(inputs, DateTime.UtcNow);

    internal static string Generate(InsightKaleModel model, QuickAccessHintInputs inputs, DateTime utcNow)
    {
        var data = Data.Value;
        if (string.IsNullOrWhiteSpace(inputs.Intent) || !data.AllowedByIntent.TryGetValue(inputs.Intent, out var allowed))
            return string.Empty;
        var emitted = new List<string>(16);
        var previous = StartKey;
        for (var position = 0; position < MaximumTokens; position++)
        {
            var bestKey = EndKey;
            var bestScore = model.TextLogit(InsightKaleTasks.HintText, Features(inputs.Intent, position, previous, EndKey), utcNow);
            foreach (var key in allowed)
            {
                if (string.Equals(key, EndKey, StringComparison.Ordinal)) continue;
                if (Resolve(key, inputs, data).Length == 0) continue;
                var score = model.TextLogit(InsightKaleTasks.HintText, Features(inputs.Intent, position, previous, key), utcNow);
                if (score <= bestScore) continue;
                bestScore = score;
                bestKey = key;
            }
            if (string.Equals(bestKey, EndKey, StringComparison.Ordinal)) break;
            var value = Resolve(bestKey, inputs, data);
            if (value.Length == 0) break;
            emitted.Add(value);
            previous = bestKey;
        }
        return JoinTokens(emitted);
    }

    internal static void TrainSeed(InsightKaleModel model, DateTime utcNow)
    {
        var data = Data.Value;
        for (var epoch = 0; epoch < MaximumTrainingEpochs; epoch++)
        {
            foreach (var pair in data.SeedSequences.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (!data.AllowedByIntent.ContainsKey(pair.Key)) continue;
                var previous = StartKey;
                for (var position = 0; position < pair.Value.Count; position++)
                {
                    var chosen = pair.Value[position];
                    var chosenFeatures = Features(pair.Key, position, previous, chosen);
                    var alternatives = new List<IEnumerable<string>> { new string[] { "alt" } };
                    if (!string.Equals(chosen, EndKey, StringComparison.Ordinal))
                        alternatives.Add(Features(pair.Key, position, previous, EndKey));
                    model.TrainChoice(InsightKaleTasks.HintText, chosenFeatures, alternatives, utcNow);
                    previous = chosen;
                }
            }
            if (epoch >= 1 && ReproducesSeeds(model, data, utcNow)) break;
        }
    }

    private static bool ReproducesSeeds(InsightKaleModel model, ModelData data, DateTime utcNow)
    {
        foreach (var pair in data.SeedSequences)
        {
            if (!data.AllowedByIntent.TryGetValue(pair.Key, out var allowed)) return false;
            var previous = StartKey;
            for (var position = 0; position < pair.Value.Count; position++)
            {
                var expected = pair.Value[position];
                var bestKey = EndKey;
                var bestScore = model.TextLogit(InsightKaleTasks.HintText, Features(pair.Key, position, previous, EndKey), utcNow);
                foreach (var key in allowed)
                {
                    if (string.Equals(key, EndKey, StringComparison.Ordinal)) continue;
                    var score = model.TextLogit(InsightKaleTasks.HintText, Features(pair.Key, position, previous, key), utcNow);
                    if (score <= bestScore) continue;
                    bestScore = score;
                    bestKey = key;
                }
                if (!string.Equals(bestKey, expected, StringComparison.Ordinal)) return false;
                previous = expected;
            }
        }
        return true;
    }

    private static IEnumerable<string> Features(string intent, int position, string previous, string tokenKey) =>
        [$"tx:{intent}|{position}|{previous}|{tokenKey}"];

    private static string Resolve(string key, QuickAccessHintInputs inputs, ModelData data)
    {
        if (key.StartsWith('w'))
            return data.LiteralByKey.TryGetValue(key, out var literal) ? literal : string.Empty;
        if (!key.StartsWith('r')) return string.Empty;
        if (!int.TryParse(key.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var slotIndex)) return string.Empty;
        return (InsightKaleHintSlot)slotIndex switch
        {
            InsightKaleHintSlot.Shortcut => inputs.Shortcut ?? string.Empty,
            InsightKaleHintSlot.Action => inputs.Action ?? string.Empty,
            InsightKaleHintSlot.Query => inputs.Query ?? string.Empty,
            InsightKaleHintSlot.Detail => inputs.Detail ?? string.Empty,
            InsightKaleHintSlot.Count => inputs.Count > 0 ? inputs.Count.ToString(CultureInfo.InvariantCulture) : string.Empty,
            InsightKaleHintSlot.Extension => inputs.Extension ?? string.Empty,
            InsightKaleHintSlot.Name => inputs.Name ?? string.Empty,
            _ => string.Empty,
        };
    }

    internal static IReadOnlyList<string> RequiredFeatureKeys()
    {
        var data = Data.Value;
        var keys = new List<string>(data.SeedSequences.Count);
        foreach (var pair in data.SeedSequences.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (pair.Value.Count == 0) continue;
            keys.Add(Features(pair.Key, 0, StartKey, pair.Value[0]).First().ToLowerInvariant());
        }
        return keys;
    }

    private static string JoinTokens(IReadOnlyList<string> tokens)
    {
        var builder = new StringBuilder();
        var previous = string.Empty;
        foreach (var token in tokens)
        {
            if (token.Length == 0) continue;
            if (builder.Length > 0 && NeedsSpace(previous, token)) builder.Append(' ');
            builder.Append(token);
            previous = token;
        }
        return builder.ToString();
    }

    private static bool NeedsSpace(string previous, string token)
    {
        if (previous.Length == 0) return false;
        if (previous is "“" or "(") return false;
        if (token is "." or "," or ":" or ";" or "?" or "!" or "”" or ")") return false;
        if (token.Length > 1 && token[0] == '-' && char.IsDigit(previous[^1])) return false;
        return true;
    }

    private static ModelData BuildData()
    {
        var seeds = BuildSeeds();
        var literals = seeds
            .SelectMany(seed => seed.Parts)
            .Where(part => part.Slot is null)
            .Select(part => part.Literal)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(literal => literal, StringComparer.Ordinal)
            .ToList();
        var literalByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        var keyByLiteral = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < literals.Count; index++)
        {
            var key = $"w{index}";
            literalByKey[key] = literals[index];
            keyByLiteral[literals[index]] = key;
        }

        var sequences = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var allowed = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var seed in seeds)
        {
            var keys = seed.Parts
                .Select(part => part.Slot is { } slot ? SlotKey(slot) : keyByLiteral[part.Literal])
                .Append(EndKey)
                .ToList();
            sequences[seed.Intent] = keys;
            allowed[seed.Intent] = keys
                .Distinct(StringComparer.Ordinal)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToList();
        }
        return new ModelData(literalByKey, allowed, sequences);
    }

    private static string SlotKey(InsightKaleHintSlot slot) => $"r{(int)slot}";

    private static IReadOnlyList<HintSeed> BuildSeeds() =>
    [
        Sentence("intro", "Quick Access Hints appear here as you work."),
        Seed("shortcut", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action),
        Seed("bookmark-open", "You", "have", "bookmarks:", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action),
        Sentence("atlas-filter-fallback", "Type in the filter box to narrow the map"),
        Sentence("atlas-activate", "Double-click a file to open it, or a folder to expand it"),
        Sentence("atlas-zoom", "Scroll to zoom the map, drag to pan"),
        Seed("symbols-large-file", "Type", "@", "in", "the", "palette", "to", "jump", "to", "a", "symbol", "in", "this", InsightKaleHintSlot.Count, "-line", "file"),
        Sentence("sticky-scroll", "Sticky scroll pins the enclosing scope while you scroll"),
        Seed("problems", InsightKaleHintSlot.Detail, ":", InsightKaleHintSlot.Shortcut, "goes", "to", "the", "next", "problem"),
        Sentence("quick-fix", "Quick fixes are available here. Run Quick Fix from the Command Palette."),
        Seed("save-all", InsightKaleHintSlot.Count, "files", "are", "unsaved:", InsightKaleHintSlot.Shortcut, "then", InsightKaleHintSlot.Action),
        Seed("next-time-query-shortcut", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Seed("next-time-query-no-shortcut", "Next", "time:", InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Seed("next-time-action-extension", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "in", InsightKaleHintSlot.Extension, "files"),
        Seed("next-time-action-here", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "here"),
        Seed("next-time-action-palette", "Next", "time:", InsightKaleHintSlot.Action, "from", "the", "Command", "Palette"),
        Seed("favourite-activity-bar-shortcut", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "instead", "of", "the", "Activity", "Bar."),
        Seed("favourite-activity-bar-no-shortcut", "Insight", "noticed", "you", "often", "use", "the", "Activity", "Bar", "to", InsightKaleHintSlot.Action, ".", "Try", "it", "from", "the", "Command", "Palette."),
        Seed("favourite-palette-shortcut", "Insight", "noticed", "you", "often", "use", "the", "Command", "Palette", "to", InsightKaleHintSlot.Action, ".", InsightKaleHintSlot.Shortcut, "runs", "it", "directly."),
        Seed("favourite-palette-no-shortcut", "Insight", "noticed", "you", "often", "use", "the", "Command", "Palette", "to", InsightKaleHintSlot.Action, ".", "Try", "it", "from", "the", "Command", "Palette."),
        Seed("favourite-shortcut", "Insight", "noticed", "you", "often", InsightKaleHintSlot.Action, ".", InsightKaleHintSlot.Shortcut, "runs", "it", "directly."),
        Seed("favourite-no-shortcut", "Insight", "noticed", "you", "often", InsightKaleHintSlot.Action, ".", "Try", "it", "from", "the", "Command", "Palette."),
        Seed("extension-update-one", "Extension", "update", "available", "for", InsightKaleHintSlot.Name, ".", "Update", "it", "from", "the", "Marketplace."),
        Seed("extension-updates-all", InsightKaleHintSlot.Count, "extension", "updates", "are", "available.", "Update", "them", "from", "the", "Marketplace."),
        Seed("extension-update-one-marketplace", "Extension", "update", "available", "for", InsightKaleHintSlot.Name, ".", "Open", "the", "Marketplace", "to", "update", "it."),
        Seed("extension-updates-marketplace", InsightKaleHintSlot.Count, "extension", "updates", "are", "available.", "Open", "the", "Marketplace", "to", "update", "them."),
        Seed("compiler-update-one", "Compiler", "update", "available", "for", InsightKaleHintSlot.Name, ".", "Open", "the", "Compilers", "tab", "to", "update", "it."),
        Seed("compiler-updates-all", InsightKaleHintSlot.Count, "compiler", "updates", "are", "available.", "Open", "the", "Compilers", "tab", "to", "update", "them."),
        Seed("app-update-install-version", "Kodo", InsightKaleHintSlot.Detail, "is", "available.", "Install", "the", "update", "when", "ready."),
        Seed("app-update-install", "A", "new", "Kodo", "update", "is", "available.", "Install", "it", "when", "ready."),
        Seed("app-update-check", "A", "new", "Kodo", "update", "is", "available.", "Check", "for", "updates", "to", "install", "it."),
        Seed("git-push", "Your", "branch", "has", "unpushed", "commits.", "Push", "them", "to", "the", "remote."),
        Seed("git-pull", "Your", "branch", "is", "behind", "the", "remote.", "Pull", "the", "latest", "changes."),
        Seed("git-stage-all", InsightKaleHintSlot.Count, "changes", "are", "unstaged.", "Stage", "them", "before", "you", "commit."),
        Seed("git-commit-staged", InsightKaleHintSlot.Count, "changes", "are", "staged.", "Commit", "them", "with", "a", "message."),
        Seed("build-current", "Build", "this", "file", "with", "the", "active", "compiler."),
        Seed("run-current", "Run", "this", "file", "with", "the", "active", "compiler."),
        Seed("search-selection-project", "Search", "the", "folder", "for", "the", "selected", "text."),
        Seed("search-selection-file", "Search", "this", "file", "for", "the", "selected", "text."),
    ];

    private static HintSeed Seed(string intent, params KaleSeedPart[] parts) => new(intent, parts);

    private static HintSeed Sentence(string intent, string sentence) =>
        new(intent, sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => new KaleSeedPart(word, null))
            .ToArray());

    private readonly record struct KaleSeedPart(string Literal, InsightKaleHintSlot? Slot)
    {
        public static implicit operator KaleSeedPart(string literal) => new(literal, null);
        public static implicit operator KaleSeedPart(InsightKaleHintSlot slot) => new(string.Empty, slot);
    }

    private sealed record HintSeed(string Intent, KaleSeedPart[] Parts);

    private sealed record ModelData(
        IReadOnlyDictionary<string, string> LiteralByKey,
        IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedByIntent,
        IReadOnlyDictionary<string, IReadOnlyList<string>> SeedSequences);
}
