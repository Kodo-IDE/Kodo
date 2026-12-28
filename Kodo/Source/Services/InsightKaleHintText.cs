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
    private const string CalmTone = "calm";
    private const string UrgentTone = "urgent";
    private const int MaximumTokens = 32;
    private const int MaximumTrainingEpochs = 3;
    private static readonly Lazy<ModelData> Data = new(BuildData);
    private static readonly Lazy<InsightKaleModel> FallbackModel = new(() => new InsightKaleModel());

    internal static string ToneFor(QuickAccessHintCandidate candidate) =>
        candidate.Urgent || candidate.Immediate || candidate.Kind == QuickAccessHintKind.Diagnostic
            ? UrgentTone
            : CalmTone;

    internal static string GenerateFallback(QuickAccessHintInputs inputs, string tone = CalmTone) =>
        FallbackModel.Value.GenerateHintText(inputs, DateTime.UtcNow, tone);

    internal static string Generate(InsightKaleModel model, QuickAccessHintInputs inputs, DateTime utcNow, string tone = CalmTone)
    {
        if (string.IsNullOrWhiteSpace(inputs.Intent)) return string.Empty;
        var data = Data.Value;
        var normalizedTone = NormalizeTone(tone);
        var generated = GenerateForTone(model, inputs, data, normalizedTone, utcNow);
        if (generated.Length == 0 && !string.Equals(normalizedTone, CalmTone, StringComparison.Ordinal))
            generated = GenerateForTone(model, inputs, data, CalmTone, utcNow);
        return generated;
    }

    internal static void TrainSeed(InsightKaleModel model, DateTime utcNow)
    {
        var data = Data.Value;
        for (var epoch = 0; epoch < MaximumTrainingEpochs; epoch++)
        {
            foreach (var sequence in data.Sequences)
            {
                for (var position = 0; position < sequence.Keys.Count; position++)
                {
                    var chosen = sequence.Keys[position];
                    var chosenFeatures = Features(sequence.Intent, sequence.Tone, chosen);
                    var alternatives = new List<IEnumerable<string>> { new string[] { "alt" } };
                    if (!string.Equals(chosen, EndKey, StringComparison.Ordinal))
                        alternatives.Add(Features(sequence.Intent, sequence.Tone, EndKey));
                    model.TrainChoice(InsightKaleTasks.HintText, chosenFeatures, alternatives, utcNow);
                }
            }
        }
    }

    internal static IReadOnlyList<string> RequiredFeatureKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sequence in Data.Value.Sequences)
        {
            if (sequence.Keys.Count == 0) continue;
            keys.Add(Features(sequence.Intent, sequence.Tone, sequence.Keys[0])[0].ToLowerInvariant());
        }
        return keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
    }

    private static string GenerateForTone(
        InsightKaleModel model,
        QuickAccessHintInputs inputs,
        ModelData data,
        string tone,
        DateTime utcNow)
    {
        if (!data.Transitions.TryGetValue(KeyOf(inputs.Intent, tone), out var transitions) &&
            !data.Transitions.TryGetValue(KeyOf(inputs.Intent, CalmTone), out transitions))
            return string.Empty;
        var emitted = new List<string>(16);
        var prefix = StartKey;
        for (var position = 0; position < MaximumTokens; position++)
        {
            if (!transitions.TryGetValue(prefix, out var next)) break;
            var bestKey = string.Empty;
            var bestScore = double.NegativeInfinity;
            foreach (var tokenKey in next)
            {
                if (!string.Equals(tokenKey, EndKey, StringComparison.Ordinal) &&
                    Resolve(tokenKey, inputs, data).Length == 0) continue;
                var score = model.TextLogit(
                    InsightKaleTasks.HintText,
                    Features(inputs.Intent, tone, tokenKey),
                    utcNow);
                if (!double.IsFinite(score) || score <= bestScore) continue;
                bestScore = score;
                bestKey = tokenKey;
            }
            if (bestKey.Length == 0 || string.Equals(bestKey, EndKey, StringComparison.Ordinal)) break;
            var value = Resolve(bestKey, inputs, data);
            if (value.Length == 0) break;
            emitted.Add(value);
            prefix = NextPrefix(prefix, bestKey);
        }
        return JoinTokens(emitted);
    }

    private static string NextPrefix(string prefix, string tokenKey) => $"{prefix}|{tokenKey}";

    private static string NormalizeTone(string? tone) =>
        string.Equals(tone, UrgentTone, StringComparison.Ordinal) ? UrgentTone : CalmTone;

    private static string KeyOf(string intent, string tone) => $"{intent}|{tone}";

    private static string[] Features(string intent, string tone, string tokenKey) =>
        [$"tx:{intent}|{tone}|{tokenKey}"];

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
        var primary = BuildSeeds();
        var seeds = new List<HintSeed>();
        foreach (var group in primary.GroupBy(seed => seed.Intent, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var calm = group.Where(seed => string.Equals(seed.Tone, CalmTone, StringComparison.Ordinal)).ToList();
            var urgent = group.Where(seed => string.Equals(seed.Tone, UrgentTone, StringComparison.Ordinal)).ToList();
            seeds.AddRange(calm);
            if (urgent.Count > 0) seeds.AddRange(urgent);
            else seeds.AddRange(calm.Select(seed => seed with { Tone = UrgentTone }));
        }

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

        var sequences = new List<SeedSequence>(seeds.Count);
        var transitionBuilders = new Dictionary<string, Dictionary<string, HashSet<string>>>(StringComparer.Ordinal);
        foreach (var seed in seeds)
        {
            var keys = seed.Parts
                .Select(part => part.Slot is { } slot ? SlotKey(slot) : keyByLiteral[part.Literal])
                .Append(EndKey)
                .ToList();
            sequences.Add(new SeedSequence(seed.Intent, seed.Tone, keys));
            var key = KeyOf(seed.Intent, seed.Tone);
            if (!transitionBuilders.TryGetValue(key, out var transitions))
                transitionBuilders[key] = transitions = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var prefix = StartKey;
            foreach (var tokenKey in keys)
            {
                if (!transitions.TryGetValue(prefix, out var next))
                    transitions[prefix] = next = new HashSet<string>(StringComparer.Ordinal);
                next.Add(tokenKey);
                prefix = NextPrefix(prefix, tokenKey);
            }
        }

        var allowedTransitions = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.Ordinal);
        foreach (var pair in transitionBuilders)
        {
            var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var transition in pair.Value)
                map[transition.Key] = transition.Value.OrderBy(token => token, StringComparer.Ordinal).ToList();
            allowedTransitions[pair.Key] = map;
        }
        return new ModelData(literalByKey, sequences, allowedTransitions);
    }

    private static string SlotKey(InsightKaleHintSlot slot) => $"r{(int)slot}";

    private static IReadOnlyList<HintSeed> BuildSeeds() =>
    [
        Sentence("intro", "Quick Access Hints appear here as you work."),
        Seed("shortcut", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action),
        Seed("shortcut", "Press", InsightKaleHintSlot.Shortcut, ":", "it", InsightKaleHintSlot.Action, "."),
        Urgent("shortcut", "Press", InsightKaleHintSlot.Shortcut, ":", "it", InsightKaleHintSlot.Action, "."),
        Urgent("shortcut", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action),
        Seed("bookmark-open", "You", "have", "bookmarks:", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action),
        Seed("bookmark-open", "Bookmarks", "are", "ready:", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action, "."),
        Urgent("bookmark-open", "Press", InsightKaleHintSlot.Shortcut, ":", "it", InsightKaleHintSlot.Action, "."),
        Urgent("bookmark-open", "Bookmarks", "are", "waiting:", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action, "."),
        Sentence("atlas-filter-fallback", "Type in the filter box to narrow the map"),
        Sentence("atlas-activate", "Double-click a file to open it, or a folder to expand it"),
        Sentence("atlas-zoom", "Scroll to zoom the map, drag to pan"),
        Seed("symbols-large-file", "Type", "@", "in", "the", "palette", "to", "jump", "to", "a", "symbol", "in", "this", InsightKaleHintSlot.Count, "-line", "file"),
        Seed("symbols-large-file", "Press", "@", "and", "search", "symbols", "in", "this", InsightKaleHintSlot.Count, "-line", "file"),
        Sentence("sticky-scroll", "Sticky scroll pins the enclosing scope while you scroll"),
        Seed("problems", InsightKaleHintSlot.Detail, ":", InsightKaleHintSlot.Shortcut, "goes", "to", "the", "next", "problem"),
        Seed("problems", InsightKaleHintSlot.Detail, ".", "Press", InsightKaleHintSlot.Shortcut, "to", "go", "to", "the", "next", "problem", "."),
        Urgent("problems", InsightKaleHintSlot.Detail, ":", "press", InsightKaleHintSlot.Shortcut, "for", "the", "next", "problem", "."),
        Urgent("problems", InsightKaleHintSlot.Detail, ".", "Press", InsightKaleHintSlot.Shortcut, "to", "go", "to", "the", "next", "problem", "."),
        Sentence("quick-fix", "Quick fixes are available here. Run Quick Fix from the Command Palette."),
        Seed("quick-fix", "Quick", "fixes", "are", "available", "here:", "run", "Quick", "Fix", "from", "the", "Command", "Palette.", "."),
        UrgentSentence("quick-fix", "Problems can be fixed here: run Quick Fix from the Command Palette."),
        UrgentSentence("quick-fix", "Quick fixes are available here. Run Quick Fix from the Command Palette."),
        Seed("save-all", InsightKaleHintSlot.Count, "files", "are", "unsaved:", InsightKaleHintSlot.Shortcut, "then", InsightKaleHintSlot.Action),
        Seed("save-all", InsightKaleHintSlot.Count, "files", "are", "unsaved.", "Press", InsightKaleHintSlot.Shortcut, ",", "then", "run", InsightKaleHintSlot.Action, "."),
        Seed("save-all", InsightKaleHintSlot.Count, "files", "are", "unsaved.", "Use", InsightKaleHintSlot.Shortcut, "to", "run", InsightKaleHintSlot.Action, "."),
        Urgent("save-all", InsightKaleHintSlot.Count, "files", "are", "unsaved.", "Press", InsightKaleHintSlot.Shortcut, ",", "then", "run", InsightKaleHintSlot.Action, "."),
        Urgent("save-all", InsightKaleHintSlot.Count, "files", "are", "unsaved:", InsightKaleHintSlot.Shortcut, "then", InsightKaleHintSlot.Action),
        Seed("save-one", "1", "file", "has", "unsaved", "changes.", InsightKaleHintSlot.Shortcut, "saves", "it", "."),
        Seed("save-one", "1", "file", "has", "unsaved", "changes:", InsightKaleHintSlot.Shortcut, "saves", "it", "."),
        Urgent("save-one", "1", "file", "has", "unsaved", "changes:", "press", InsightKaleHintSlot.Shortcut, "to", "save", "it", "."),
        Urgent("save-one", "1", "file", "has", "unsaved", "changes.", "Press", InsightKaleHintSlot.Shortcut, "to", "save", "it", "."),
        Seed("next-time-query-shortcut", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Seed("next-time-query-shortcut", "Next", "time:", "use", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Urgent("next-time-query-shortcut", "Next", "time:", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Urgent("next-time-query-shortcut", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Seed("next-time-query-no-shortcut", "Next", "time:", InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Seed("next-time-query-no-shortcut", "Next", "time:", "you", "can", InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Urgent("next-time-query-no-shortcut", "Next", "time:", InsightKaleHintSlot.Action, ",", "no", "search", "for", "“", InsightKaleHintSlot.Query, "”"),
        Urgent("next-time-query-no-shortcut", "Next", "time:", InsightKaleHintSlot.Action, "without", "searching", "for", "“", InsightKaleHintSlot.Query, "”"),
        Seed("next-time-action-extension", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "in", InsightKaleHintSlot.Extension, "files"),
        Seed("next-time-action-extension", "Next", "time:", "use", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "in", InsightKaleHintSlot.Extension, "files"),
        Urgent("next-time-action-extension", "Next", "time:", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action, "in", InsightKaleHintSlot.Extension, "files", "."),
        Urgent("next-time-action-extension", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "in", InsightKaleHintSlot.Extension, "files", "."),
        Seed("next-time-action-here", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "here"),
        Seed("next-time-action-here", "Next", "time:", "use", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "here"),
        Urgent("next-time-action-here", "Next", "time:", InsightKaleHintSlot.Shortcut, InsightKaleHintSlot.Action, "here", "."),
        Urgent("next-time-action-here", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "here", "."),
        Seed("next-time-action-palette", "Next", "time:", InsightKaleHintSlot.Action, "from", "the", "Command", "Palette"),
        Seed("next-time-action-palette", "Next", "time:", "use", "the", "Command", "Palette", "to", InsightKaleHintSlot.Action),
        Urgent("next-time-action-palette", "Next", "time:", InsightKaleHintSlot.Action, ",", "right", "from", "the", "Command", "Palette", "."),
        Urgent("next-time-action-palette", "Next", "time:", InsightKaleHintSlot.Action, "from", "the", "Command", "Palette", "."),
        Seed("favourite-activity-bar-shortcut", "Next", "time:", "press", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "instead", "of", "the", "Activity", "Bar."),
        Seed("favourite-activity-bar-shortcut", "Next", "time:", "use", InsightKaleHintSlot.Shortcut, "to", InsightKaleHintSlot.Action, "instead", "of", "the", "Activity", "Bar."),
        Seed("favourite-activity-bar-no-shortcut", "Insight", "noticed", "you", "often", "use", "the", "Activity", "Bar", "to", InsightKaleHintSlot.Action, ".", "Try", "it", "from", "the", "Command", "Palette."),
        Seed("favourite-palette-shortcut", "Insight", "noticed", "you", "often", "use", "the", "Command", "Palette", "to", InsightKaleHintSlot.Action, ".", InsightKaleHintSlot.Shortcut, "runs", "it", "directly."),
        Seed("favourite-palette-shortcut", "Insight", "noticed", "you", "often", "use", "the", "Command", "Palette", "to", InsightKaleHintSlot.Action, ".", "Press", InsightKaleHintSlot.Shortcut, "to", "run", "it", "directly."),
        Seed("favourite-palette-no-shortcut", "Insight", "noticed", "you", "often", "use", "the", "Command", "Palette", "to", InsightKaleHintSlot.Action, ".", "Try", "it", "from", "the", "Command", "Palette."),
        Seed("favourite-shortcut", "Insight", "noticed", "you", "often", InsightKaleHintSlot.Action, ".", InsightKaleHintSlot.Shortcut, "runs", "it", "directly."),
        Seed("favourite-shortcut", "Insight", "noticed", "you", "often", InsightKaleHintSlot.Action, ".", "Press", InsightKaleHintSlot.Shortcut, "to", "run", "it", "directly."),
        Urgent("favourite-shortcut", "Insight", "noticed", "you", "often", InsightKaleHintSlot.Action, ":", InsightKaleHintSlot.Shortcut, "runs", "it", "directly."),
        Seed("favourite-no-shortcut", "Insight", "noticed", "you", "often", InsightKaleHintSlot.Action, ".", "Try", "it", "from", "the", "Command", "Palette."),
        Seed("extension-update-one", "Extension", "update", "available", "for", InsightKaleHintSlot.Name, ".", "Update", "it", "from", "the", "Marketplace."),
        Seed("extension-update-one", "Update", "available", "for", "the", "extension", InsightKaleHintSlot.Name, ".", "Update", "it", "from", "the", "Marketplace."),
        Seed("extension-updates-all", InsightKaleHintSlot.Count, "extension", "updates", "are", "available.", "Update", "them", "from", "the", "Marketplace."),
        Seed("extension-updates-all", "There", "are", InsightKaleHintSlot.Count, "extension", "updates", "to", "install.", "Update", "them", "from", "the", "Marketplace."),
        Seed("extension-update-one-marketplace", "Extension", "update", "available", "for", InsightKaleHintSlot.Name, ".", "Open", "the", "Marketplace", "to", "update", "it."),
        Seed("extension-update-one-generic", "1", "extension", "update", "is", "available.", "Update", "it", "from", "the", "Marketplace."),
        Seed("extension-update-one-generic", "There", "is", "1", "extension", "update.", "Update", "it", "from", "the", "Marketplace."),
        Seed("extension-update-one-generic-marketplace", "1", "extension", "update", "is", "available.", "Open", "the", "Marketplace", "to", "update", "it."),
        Seed("extension-update-one-generic-marketplace", "There", "is", "1", "extension", "update.", "Open", "the", "Marketplace", "to", "update", "it."),
        Seed("extension-updates-marketplace", InsightKaleHintSlot.Count, "extension", "updates", "are", "available.", "Open", "the", "Marketplace", "to", "update", "them."),
        Seed("compiler-update-one", "Compiler", "update", "available", "for", InsightKaleHintSlot.Name, ".", "Open", "the", "Compilers", "tab", "to", "update", "it."),
        Seed("compiler-update-one-generic", "1", "compiler", "update", "is", "available.", "Open", "the", "Compilers", "tab", "to", "update", "it."),
        Seed("compiler-update-one-generic", "There", "is", "1", "compiler", "update.", "Open", "the", "Compilers", "tab", "to", "update", "it."),
        Seed("compiler-updates-all", InsightKaleHintSlot.Count, "compiler", "updates", "are", "available.", "Open", "the", "Compilers", "tab", "to", "update", "them."),
        Seed("app-update-install-version", "Kodo", InsightKaleHintSlot.Detail, "is", "available.", "Install", "the", "update", "when", "ready."),
        Seed("app-update-install-version", "Kodo", InsightKaleHintSlot.Detail, "is", "ready", "to", "install.", "Restart", "Kodo", "to", "finish", "the", "update."),
        Seed("app-update-install", "A", "new", "Kodo", "update", "is", "available.", "Install", "it", "when", "ready."),
        Seed("app-update-check", "A", "new", "Kodo", "update", "is", "available.", "Check", "for", "updates", "to", "install", "it."),
        Seed("git-push", "Your", "branch", "has", "unpushed", "commits.", "Push", "them", "to", "the", "remote."),
        Seed("git-push-one", "Your", "branch", "has", "1", "unpushed", "commit.", "Push", "it", "to", "the", "remote."),
        Seed("git-push-one", "1", "unpushed", "commit", "is", "waiting", "on", "your", "branch.", "Push", "it", "to", "the", "remote."),
        Urgent("git-push-one", "1", "unpushed", "commit", "on", "your", "branch.", "Push", "it", "to", "the", "remote."),
        Urgent("git-push-one", "Your", "branch", "has", "1", "unpushed", "commit:", "push", "it", "to", "the", "remote."),
        Seed("git-push-many", "Your", "branch", "has", InsightKaleHintSlot.Count, "unpushed", "commits.", "Push", "them", "to", "the", "remote."),
        Seed("git-push-many", InsightKaleHintSlot.Count, "unpushed", "commits", "are", "waiting", "on", "your", "branch.", "Push", "them", "to", "the", "remote."),
        Urgent("git-push-many", InsightKaleHintSlot.Count, "unpushed", "commits", "on", "your", "branch:", "push", "them", "to", "the", "remote."),
        Urgent("git-push-many", "Your", "branch", "has", InsightKaleHintSlot.Count, "unpushed", "commits.", "Push", "them", "to", "the", "remote."),
        Seed("git-pull", "Your", "branch", "is", "behind", "the", "remote.", "Pull", "the", "latest", "changes."),
        Seed("git-pull-one", "Your", "branch", "is", "behind", "the", "remote", "by", "1", "commit.", "Pull", "the", "latest", "change."),
        Seed("git-pull-one", "1", "commit", "on", "the", "remote", "is", "not", "in", "your", "branch.", "Pull", "it", "to", "sync."),
        Urgent("git-pull-one", "Your", "branch", "is", "behind", "by", "1", "commit:", "pull", "the", "latest", "change."),
        Urgent("git-pull-one", "1", "new", "commit", "is", "on", "the", "remote.", "Pull", "it", "to", "sync."),
        Seed("git-pull-many", "Your", "branch", "is", "behind", "the", "remote", "by", InsightKaleHintSlot.Count, "commits.", "Pull", "the", "latest", "changes."),
        Seed("git-pull-many", InsightKaleHintSlot.Count, "commits", "on", "the", "remote", "are", "not", "in", "your", "branch.", "Pull", "them", "to", "sync."),
        Urgent("git-pull-many", "Your", "branch", "is", "behind", "by", InsightKaleHintSlot.Count, "commits:", "pull", "the", "latest", "changes."),
        Urgent("git-pull-many", InsightKaleHintSlot.Count, "new", "commits", "are", "on", "the", "remote.", "Pull", "them", "to", "sync."),
        Seed("git-stage-all", InsightKaleHintSlot.Count, "changes", "are", "unstaged.", "Stage", "them", "before", "you", "commit."),
        Seed("git-stage-all", InsightKaleHintSlot.Count, "changes", "are", "not", "staged", "yet.", "Stage", "them", "before", "you", "commit."),
        Urgent("git-stage-all", "Stage", "the", InsightKaleHintSlot.Count, "unstaged", "changes", "before", "you", "commit."),
        Urgent("git-stage-all", InsightKaleHintSlot.Count, "unstaged", "changes", "are", "waiting:", "stage", "them", "before", "you", "commit."),
        Seed("git-stage-one", "1", "change", "is", "unstaged.", "Stage", "it", "before", "you", "commit."),
        Seed("git-stage-one", "1", "unstaged", "change", "is", "waiting.", "Stage", "it", "before", "you", "commit."),
        Urgent("git-stage-one", "1", "change", "is", "unstaged:", "stage", "it", "before", "you", "commit."),
        Urgent("git-stage-one", "Stage", "the", "unstaged", "change", "before", "you", "commit."),
        Seed("git-stage-many", InsightKaleHintSlot.Count, "changes", "are", "unstaged.", "Stage", "them", "before", "you", "commit."),
        Seed("git-stage-many", InsightKaleHintSlot.Count, "changes", "are", "not", "staged", "yet.", "Stage", "them", "before", "you", "commit."),
        Urgent("git-stage-many", "Stage", "the", InsightKaleHintSlot.Count, "unstaged", "changes", "before", "you", "commit."),
        Urgent("git-stage-many", InsightKaleHintSlot.Count, "unstaged", "changes", "are", "waiting:", "stage", "them", "before", "you", "commit."),
        Seed("git-commit-staged", InsightKaleHintSlot.Count, "changes", "are", "staged.", "Commit", "them", "with", "a", "message."),
        Seed("git-commit-staged", "You", "have", InsightKaleHintSlot.Count, "staged", "changes.", "Commit", "them", "with", "a", "message."),
        Urgent("git-commit-staged", "Commit", "the", InsightKaleHintSlot.Count, "staged", "changes", "with", "a", "message."),
        Urgent("git-commit-staged", InsightKaleHintSlot.Count, "changes", "are", "staged:", "commit", "them", "with", "a", "message."),
        Seed("git-commit-one", "1", "change", "is", "staged.", "Commit", "it", "with", "a", "message."),
        Seed("git-commit-one", "You", "have", "1", "staged", "change.", "Commit", "it", "with", "a", "message."),
        Urgent("git-commit-one", "Commit", "the", "staged", "change", "with", "a", "message."),
        Urgent("git-commit-one", "1", "change", "is", "staged:", "commit", "it", "with", "a", "message."),
        Seed("git-commit-many", InsightKaleHintSlot.Count, "changes", "are", "staged.", "Commit", "them", "with", "a", "message."),
        Seed("git-commit-many", "You", "have", InsightKaleHintSlot.Count, "staged", "changes.", "Commit", "them", "with", "a", "message."),
        Urgent("git-commit-many", "Commit", "the", InsightKaleHintSlot.Count, "staged", "changes", "with", "a", "message."),
        Urgent("git-commit-many", InsightKaleHintSlot.Count, "changes", "are", "staged:", "commit", "them", "with", "a", "message."),
        Seed("build-current", "Build", "this", "file", "with", "the", "active", "compiler."),
        Seed("build-current", "The", "active", "compiler", "can", "build", "this", "file."),
        Seed("run-current", "Run", "this", "file", "with", "the", "active", "compiler."),
        Seed("run-current", "The", "active", "compiler", "can", "run", "this", "file."),
        Seed("search-selection-project", "Search", "the", "folder", "for", "the", "selected", "text."),
        Seed("search-selection-project", "Find", "the", "selected", "text", "across", "the", "folder."),
        Seed("search-selection-file", "Search", "this", "file", "for", "the", "selected", "text."),
        Seed("search-selection-file", "Find", "the", "selected", "text", "in", "this", "file."),
    ];

    private static HintSeed Seed(string intent, params KaleSeedPart[] parts) => new(intent, CalmTone, parts);

    private static HintSeed Urgent(string intent, params KaleSeedPart[] parts) => new(intent, UrgentTone, parts);

    private static HintSeed Sentence(string intent, string sentence) => BuildSentence(intent, CalmTone, sentence);

    private static HintSeed UrgentSentence(string intent, string sentence) => BuildSentence(intent, UrgentTone, sentence);

    private static HintSeed BuildSentence(string intent, string tone, string sentence) =>
        new(intent, tone, sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => new KaleSeedPart(word, null))
            .ToArray());

    private readonly record struct KaleSeedPart(string Literal, InsightKaleHintSlot? Slot)
    {
        public static implicit operator KaleSeedPart(string literal) => new(literal, null);
        public static implicit operator KaleSeedPart(InsightKaleHintSlot slot) => new(string.Empty, slot);
    }

    private sealed record HintSeed(string Intent, string Tone, KaleSeedPart[] Parts);

    private sealed record SeedSequence(string Intent, string Tone, IReadOnlyList<string> Keys);

    private sealed record ModelData(
        IReadOnlyDictionary<string, string> LiteralByKey,
        IReadOnlyList<SeedSequence> Sequences,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> Transitions);
}
