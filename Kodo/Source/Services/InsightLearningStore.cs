// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using Kodo.QuickActions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;

namespace Kodo.Insight;

public sealed class InsightLearningStore : IQuickAccessHintStateStore
{
    internal const int DocumentVersion = 10;
    public const int AnalysisPeriodDays = 3;
    internal const int EstablishedQuickActionDays = 2;
    internal const int EstablishedQuickActionObservations = 3;
    internal const int MaximumQuickActionEntries = 128;
    internal const int MaximumPaletteEntries = 256;
    internal const int MaximumQueryEntries = 128;
    internal const int MaximumHintEntries = 128;
    internal const int MaximumLearningHistoryDays = 400;
    internal const int MaximumDailyLearningEvents = 10_000;
    internal const int MaximumCommandsPerQuery = 6;
    internal const int MinimumQueryLength = 2;
    internal const int MaximumQueryLength = 64;
    internal const double MaximumQueryWeight = 8;
    public const double MaximumQuickActionAdjustment = 30;
    public const double PassiveSignalWeight = 0.5;
    public const double MaximumPaletteAdjustment = 10;

    public const double MaximumQueryAssociationAdjustment = 30;
    private const double MaximumWeight = 64;
    private const double PreferenceHalfLifeDays = 45;
    private const string KeySeparator = "\u001f";
    private const string BackupSuffix = ".bak";
    private const string RecoverySuffix = ".recovery";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, MaxDepth = 8 };
    private readonly Dictionary<string, Preference> _quickActionPreferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Preference> _palettePreferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Preference>> _queryAssociations = new(StringComparer.Ordinal);
    private readonly InsightKaleModel _kale = new();
    private readonly Dictionary<string, HintEntry> _hintStates = new(StringComparer.Ordinal);
    private readonly Dictionary<int, LearningDayActivity> _learningDays = new();
    private readonly Dictionary<string, InsightSignalHistoryEntry> _signals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _lastHintTexts = new(StringComparer.Ordinal);
    private readonly SortedSet<int> _analysisActiveDays = new();
    private readonly object _gate = new();

    public InsightLearningStore(string filePath) => FilePath = filePath;

    public string FilePath { get; }
    public bool LoadFailed { get; private set; }

    public bool HasQuickActionData
    {
        get
        {
            lock (_gate)
                return _quickActionPreferences.Count > 0 || _kale.HasSignal(InsightKaleTasks.QuickActions) || _kale.Updates(InsightKaleTasks.QuickActions) > 0;
        }
    }

    public bool HasPaletteData
    {
        get
        {
            lock (_gate)
                return _palettePreferences.Keys.Any(key => !QuickActionIdentity.IsSettingsChangeCommand(key) && !QuickActionIdentity.IsPathScopedCommand(key)) ||
                       _queryAssociations.Values.Any(commands => commands.Keys.Any(key => !QuickActionIdentity.IsSettingsChangeCommand(key) && !QuickActionIdentity.IsPathScopedCommand(key))) ||
                       _kale.HasSignal(InsightKaleTasks.PaletteCommands) ||
                       _kale.HasSignal(InsightKaleTasks.PaletteFiles) ||
                       _kale.HasSignal(InsightKaleTasks.PaletteSymbols) ||
                       _kale.HasSignal(InsightKaleTasks.PaletteQuery);
        }
    }

    public bool HasKaleData(string task)
    {
        lock (_gate) return _kale.HasSignal(task) || _kale.Updates(task) > 0;
    }

    public bool IsAnalysisComplete
    {
        get
        {
            lock (_gate) return _analysisActiveDays.Count >= AnalysisPeriodDays;
        }
    }

    public int AnalysisCompletedDays
    {
        get
        {
            lock (_gate) return Math.Min(_analysisActiveDays.Count, AnalysisPeriodDays);
        }
    }

    public bool HasEstablishedQuickActionPersonalization
    {
        get
        {
            lock (_gate)
            {
                if (_analysisActiveDays.Count < EstablishedQuickActionDays) return false;
                return _kale.Updates(InsightKaleTasks.QuickActions) >= EstablishedQuickActionObservations;
            }
        }
    }

    public void MarkAnalysisActivity(DateTime utcNow)
    {
        lock (_gate)
        {
            if (_analysisActiveDays.Count >= AnalysisPeriodDays) return;
            _analysisActiveDays.Add(DateOnly.FromDateTime(utcNow.ToLocalTime()).DayNumber);
        }
    }

    public void RestartAnalysisPeriod()
    {
        lock (_gate) _analysisActiveDays.Clear();
    }

    public static InsightLearningStore Load(string filePath)
    {
        var store = new InsightLearningStore(filePath);
        var main = TryReadDocument(filePath, out var mainState);
        if (mainState == DocumentState.NewerVersion) return store;

        LearningDocument? document = null;
        var usedRecovery = false;
        var recovery = TryReadDocument(RecoveryFilePath(filePath), out var recoveryState);
        if (mainState == DocumentState.Valid)
        {
            document = main;
            if (recoveryState == DocumentState.Valid && recovery is not null && recovery.Version > main!.Version)
            {
                document = recovery;
                usedRecovery = true;
            }
        }
        else if (recoveryState == DocumentState.Valid)
        {
            document = recovery;
            usedRecovery = true;
        }
        else if (mainState == DocumentState.Invalid)
        {
            store.LoadFailed = true;
            return store;
        }
        else
        {
            return store;
        }

        if (document is null) return store;

        try { ApplyDocument(store, document); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            store.LoadFailed = true;
            store.ClearAll();
            return store;
        }

        if (usedRecovery)
        {
            try { WriteAtomically(filePath, JsonSerializer.Serialize(document, JsonOptions)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return store;
    }

    internal static string RecoveryFilePath(string filePath) => filePath + RecoverySuffix;

    internal static bool IsNewerDocumentOnDisk(string path, int supportedVersion)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("Version", out var versionElement) &&
                   versionElement.TryGetInt32(out var version) && version > supportedVersion;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static LearningDocument? TryReadDocument(string path, out DocumentState state)
    {
        state = DocumentState.Missing;
        if (!File.Exists(path)) return null;

        try
        {
            var document = JsonSerializer.Deserialize<LearningDocument>(File.ReadAllText(path), JsonOptions);
            if (document is null || document.Version < 1)
            {
                state = DocumentState.Invalid;
                return null;
            }
            if (document.Version > DocumentVersion)
            {
                state = DocumentState.NewerVersion;
                return null;
            }
            state = DocumentState.Valid;
            return document;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            state = DocumentState.Invalid;
            return null;
        }
    }

    private static void ApplyDocument(InsightLearningStore store, LearningDocument document)
    {
        LoadPreferences(document.Preferences, store._quickActionPreferences, MaximumQuickActionEntries);
        if (document.Version >= 3)
            LoadPreferences(document.PalettePreferences, store._palettePreferences, MaximumPaletteEntries);
        if (document.Version >= 4)
            LoadQueryAssociations(document.QueryAssociations, store._queryAssociations);
        if (document.Version >= 5)
            LoadAnalysisDays(document.AnalysisActiveDays, store._analysisActiveDays);
        else
            SeedAnalysisDaysFromHistory(store);
        if (document.Version >= 6)
            LoadHintStates(document.Hints, store._hintStates);
        if (document.Version >= 7)
            LoadLearningDays(document.LearningDays, store._learningDays);
        if (document.Version >= 9)
            store._kale.Load(document.Kale);
        if (document.Version >= 10)
            LoadSignals(document.Signals, store._signals);
    }

    private void ClearAll()
    {
        _quickActionPreferences.Clear();
        _palettePreferences.Clear();
        _queryAssociations.Clear();
        _kale.Clear();
        _hintStates.Clear();
        _learningDays.Clear();
        _analysisActiveDays.Clear();
        _signals.Clear();
        _lastHintTexts.Clear();
    }

    public double GetQuickActionAdjustment(string actionId, string contextKey, DateTime utcNow)
    {
        if (!TryGetPreferenceKey(actionId, contextKey, out var key)) return 0;
        lock (_gate) return GetPreferenceAdjustment(_quickActionPreferences, key, utcNow, MaximumQuickActionAdjustment);
    }

    public void RecordQuickActionSelection(string actionId, string contextKey, DateTime utcNow, bool learningEnabled, IEnumerable<string>? learningFeatures = null)
    {
        var trimmedId = actionId.Trim();
        if (!learningEnabled || !TryGetPreferenceKey(trimmedId, contextKey, out var key)) return;
        MarkAnalysisActivity(utcNow);

        lock (_gate)
        {
            var signal = RecordSignalLocked(trimmedId, utcNow);
            if (signal <= 0) return;
            RecordPreference(_quickActionPreferences, MaximumQuickActionEntries, key, utcNow, LearningCategory.QuickActions, amount: signal);
            var preferenceStrength = GetPreferenceAdjustment(_quickActionPreferences, key, utcNow, MaximumQuickActionAdjustment);
            var features = InsightKaleFeatures.QuickAction(trimmedId, preferenceStrength, learningFeatures);
            _kale.TrainChoice(InsightKaleTasks.QuickActions, features, null, utcNow, scale: signal);
        }
    }

    public void RecordQuickActionSelection(QuickActionItem selected, IEnumerable<QuickActionItem>? alternatives, DateTime utcNow, bool learningEnabled)
    {
        if (!learningEnabled) return;
        var trimmedId = selected.Id.Trim();
        if (!TryGetPreferenceKey(trimmedId, selected.ContextKey, out var key)) return;
        MarkAnalysisActivity(utcNow);

        lock (_gate)
        {
            var signal = RecordSignalLocked(trimmedId, utcNow);
            if (signal <= 0) return;
            RecordPreference(_quickActionPreferences, MaximumQuickActionEntries, key, utcNow, LearningCategory.QuickActions, amount: signal);
            var chosenFeatures = QuickActionFeaturesLocked(selected, utcNow);
            var alternativeFeatures = new List<string[]>();
            if (alternatives is not null)
            {
                foreach (var alternative in alternatives)
                {
                    if (alternative is null || alternativeFeatures.Count >= 6) continue;
                    if (string.Equals(alternative.Id, selected.Id, StringComparison.Ordinal) &&
                        string.Equals(alternative.ContextKey, selected.ContextKey, StringComparison.Ordinal))
                        continue;
                    alternativeFeatures.Add(QuickActionFeaturesLocked(alternative, utcNow));
                }
            }
            _kale.TrainChoice(InsightKaleTasks.QuickActions, chosenFeatures, alternativeFeatures, utcNow, scale: signal);
        }
    }

    public bool RecordQuickActionPassive(string actionId, string contextKey, DateTime utcNow, bool learningEnabled, IEnumerable<string>? learningFeatures = null)
    {
        var trimmedId = actionId.Trim();
        if (!learningEnabled || !TryGetPreferenceKey(trimmedId, contextKey, out var key)) return false;
        MarkAnalysisActivity(utcNow);

        lock (_gate)
        {
            var signal = RecordSignalLocked(trimmedId, utcNow, passive: true);
            if (signal <= 0) return false;
            RecordPreference(_quickActionPreferences, MaximumQuickActionEntries, key, utcNow, LearningCategory.QuickActions, amount: signal);
            var preferenceStrength = GetPreferenceAdjustment(_quickActionPreferences, key, utcNow, MaximumQuickActionAdjustment);
            var features = InsightKaleFeatures.QuickAction(trimmedId, preferenceStrength, learningFeatures);
            _kale.TrainChoice(InsightKaleTasks.QuickActions, features, null, utcNow, scale: signal);
        }
        return true;
    }

    public bool RecordQuickActionPassive(QuickActionItem action, IEnumerable<QuickActionItem>? alternatives, DateTime utcNow, bool learningEnabled)
    {
        if (!learningEnabled) return false;
        if (!TryGetPreferenceKey(action.Id, action.ContextKey, out var key)) return false;
        MarkAnalysisActivity(utcNow);

        lock (_gate)
        {
            var signal = RecordSignalLocked(action.Id, utcNow, passive: true);
            if (signal <= 0) return false;
            RecordPreference(_quickActionPreferences, MaximumQuickActionEntries, key, utcNow, LearningCategory.QuickActions, amount: signal);
            var chosenFeatures = QuickActionFeaturesLocked(action, utcNow);
            var alternativeFeatures = new List<string[]>();
            if (alternatives is not null)
            {
                foreach (var alternative in alternatives)
                {
                    if (alternative is null || alternativeFeatures.Count >= 6) continue;
                    if (string.Equals(alternative.Id, action.Id, StringComparison.Ordinal) &&
                        string.Equals(alternative.ContextKey, action.ContextKey, StringComparison.Ordinal))
                        continue;
                    alternativeFeatures.Add(QuickActionFeaturesLocked(alternative, utcNow));
                }
            }
            _kale.TrainChoice(InsightKaleTasks.QuickActions, chosenFeatures, alternativeFeatures, utcNow, scale: signal);
        }
        return true;
    }

    private string[] QuickActionFeaturesLocked(QuickActionItem action, DateTime utcNow)
    {
        var trimmedId = action.Id.Trim();
        var preferenceStrength = TryGetPreferenceKey(trimmedId, action.ContextKey, out var key)
            ? GetPreferenceAdjustment(_quickActionPreferences, key, utcNow, MaximumQuickActionAdjustment)
            : 0;
        return InsightKaleFeatures.QuickAction(trimmedId, preferenceStrength, action.LearningFeatures);
    }

    public IReadOnlyList<QuickActionItem> RankQuickActions(IEnumerable<QuickActionItem> availableActions, bool learningEnabled, DateTime utcNow, int maximum = 3)
    {
        if (maximum <= 0) return Array.Empty<QuickActionItem>();

        lock (_gate)
        {
            return availableActions
                .Select((action, index) => new
                {
                    Action = action,
                    Index = index,
                    Score = action.BaseRelevance + (learningEnabled ? GetPersonalizedAdjustment(action, utcNow) : 0),
                })
                .OrderByDescending(entry => entry.Score)
                .ThenBy(entry => entry.Index)
                .Take(maximum)
                .Select(entry => entry.Action)
                .ToArray();
        }
    }

    public double GetPaletteAdjustment(string commandId, DateTime utcNow)
    {
        if (QuickActionIdentity.IsSettingsChangeCommand(commandId) || QuickActionIdentity.IsPathScopedCommand(commandId) || !TryNormalizeIdentifier(commandId, out var key)) return 0;
        lock (_gate)
        {
            var preference = GetPreferenceAdjustment(_palettePreferences, key, utcNow, MaximumPaletteAdjustment);
            var features = InsightKaleFeatures.PaletteCommandCompact(key, preference);
            var modelled = _kale.Adjustment(InsightKaleTasks.PaletteCommands, features, utcNow, MaximumPaletteAdjustment);
            if (modelled <= 0 || !_kale.HasSignal(InsightKaleTasks.PaletteCommands)) return preference;
            if (preference <= 0) return Math.Clamp(modelled, 0, MaximumPaletteAdjustment);
            return Math.Clamp(Math.Max(preference, modelled) + Math.Min(preference, modelled) * 0.35, 0, MaximumPaletteAdjustment);
        }
    }

    public void RecordPaletteSelection(string commandId, DateTime utcNow, bool learningEnabled)
    {
        if (!learningEnabled || QuickActionIdentity.IsSettingsChangeCommand(commandId) || QuickActionIdentity.IsPathScopedCommand(commandId) || !TryNormalizeIdentifier(commandId, out var key)) return;
        MarkAnalysisActivity(utcNow);
        lock (_gate)
        {
            var signal = RecordSignalLocked(key, utcNow);
            if (signal <= 0) return;
            RecordPreference(_palettePreferences, MaximumPaletteEntries, key, utcNow, LearningCategory.CommandPalette, amount: signal, source: InsightPaletteCommandSources.CommandPalette);
            var preference = GetPreferenceAdjustment(_palettePreferences, key, utcNow, MaximumPaletteAdjustment);
            _kale.TrainChoice(InsightKaleTasks.PaletteCommands, InsightKaleFeatures.PaletteCommandCompact(key, preference), null, utcNow, scale: signal);
        }
    }

    public bool RecordPalettePassive(string commandId, DateTime utcNow, bool learningEnabled, string source = "")
    {
        if (!learningEnabled || QuickActionIdentity.IsSettingsChangeCommand(commandId) || QuickActionIdentity.IsPathScopedCommand(commandId) || !TryNormalizeIdentifier(commandId, out var key)) return false;
        MarkAnalysisActivity(utcNow);
        lock (_gate)
        {
            var signal = RecordSignalLocked(key, utcNow, passive: true);
            if (signal <= 0) return false;
            RecordPreference(_palettePreferences, MaximumPaletteEntries, key, utcNow, LearningCategory.CommandPalette, amount: signal, source: NormalizePaletteSource(source));
            var preference = GetPreferenceAdjustment(_palettePreferences, key, utcNow, MaximumPaletteAdjustment);
            _kale.TrainChoice(InsightKaleTasks.PaletteCommands, InsightKaleFeatures.PaletteCommandCompact(key, preference), null, utcNow, scale: signal);
        }
        return true;
    }

    public static string? NormalizeQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;

        var builder = new StringBuilder(query.Length);
        var pendingSeparator = false;
        foreach (var character in query)
        {
            if (char.IsLetterOrDigit(character) || character is '-' or '_' or '+' or '#')
            {
                if (pendingSeparator)
                {
                    builder.Append(' ');
                    pendingSeparator = false;
                }

                builder.Append(char.ToLowerInvariant(character));
            }
            else if (builder.Length > 0)
            {
                pendingSeparator = true;
            }
        }

        if (builder.Length < MinimumQueryLength || builder.Length > MaximumQueryLength) return null;
        return builder.ToString();
    }

    public bool RecordQueryAssociation(string? query, string commandId, DateTime utcNow, bool learningEnabled)
    {
        if (!learningEnabled || QuickActionIdentity.IsSettingsChangeCommand(commandId) || QuickActionIdentity.IsPathScopedCommand(commandId)) return false;
        var normalized = NormalizeQuery(query);
        if (normalized is null || !TryNormalizeIdentifier(commandId, out var key)) return false;
        MarkAnalysisActivity(utcNow);

        lock (_gate)
        {
            var signal = RecordSignalLocked(commandId, utcNow);
            if (signal <= 0) return false;
            RecordQueryAssociationLocked(normalized, key, utcNow, signal);
            var features = QueryChoiceFeaturesLocked(normalized, commandId, utcNow);
            _kale.TrainChoice(InsightKaleTasks.PaletteQuery, features, null, utcNow, scale: signal);
        }

        return true;
    }

    public bool RecordQueryChoice(string? query, string commandId, IEnumerable<string>? alternativeCommandIds, DateTime utcNow, bool learningEnabled)
    {
        if (!learningEnabled || QuickActionIdentity.IsSettingsChangeCommand(commandId) || QuickActionIdentity.IsPathScopedCommand(commandId)) return false;
        var normalized = NormalizeQuery(query);
        if (normalized is null || !TryNormalizeIdentifier(commandId, out var key)) return false;
        MarkAnalysisActivity(utcNow);

        lock (_gate)
        {
            var signal = RecordSignalLocked(commandId, utcNow);
            if (signal <= 0) return false;
            RecordQueryAssociationLocked(normalized, key, utcNow, signal);
            var chosenFeatures = QueryChoiceFeaturesLocked(normalized, commandId, utcNow);
            var alternatives = new List<string[]>();
            if (alternativeCommandIds is not null)
            {
                foreach (var alternative in alternativeCommandIds)
                {
                    if (alternatives.Count >= 6) break;
                    if (string.IsNullOrWhiteSpace(alternative) ||
                        string.Equals(alternative, commandId, StringComparison.Ordinal) ||
                        QuickActionIdentity.IsSettingsChangeCommand(alternative) ||
                        QuickActionIdentity.IsPathScopedCommand(alternative) ||
                        !TryNormalizeIdentifier(alternative, out _))
                        continue;
                    alternatives.Add(QueryChoiceFeaturesLocked(normalized, alternative, utcNow));
                }
            }
            _kale.TrainChoice(InsightKaleTasks.PaletteQuery, chosenFeatures, alternatives, utcNow, scale: signal);
        }

        return true;
    }

    private void RecordQueryAssociationLocked(string normalized, string key, DateTime utcNow, double amount)
    {
        if (!_queryAssociations.TryGetValue(normalized, out var commands))
        {
            if (_queryAssociations.Count >= MaximumQueryEntries) EvictWeakestQuery(utcNow);
            commands = new Dictionary<string, Preference>(StringComparer.Ordinal);
            _queryAssociations[normalized] = commands;
        }

        RecordPreference(commands, MaximumCommandsPerQuery, key, utcNow, LearningCategory.PersonalizedSearch, MaximumQueryWeight, amount);
    }

    private string[] QueryChoiceFeaturesLocked(string normalizedQuery, string commandId, DateTime utcNow)
    {
        var bestSimilarity = 0d;
        var bestStrength = 0d;
        if (TryNormalizeIdentifier(commandId, out var key))
        {
            foreach (var pair in _queryAssociations)
            {
                if (!pair.Value.TryGetValue(key, out var preference)) continue;
                var similarity = QuerySimilarity(normalizedQuery, pair.Key);
                if (similarity <= 0) continue;
                var weight = Decay(preference.Weight, preference.LastUsedUtcTicks, utcNow);
                var strength = 1 - Math.Exp(-weight / 3);
                if (similarity > bestSimilarity || (similarity == bestSimilarity && strength > bestStrength))
                {
                    bestSimilarity = similarity;
                    bestStrength = strength;
                }
            }
        }
        return InsightKaleFeatures.PaletteQuery(normalizedQuery, commandId, bestSimilarity, bestStrength);
    }

    public double GetQueryAssociationAdjustment(string? normalizedQuery, string commandId, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(normalizedQuery) || QuickActionIdentity.IsSettingsChangeCommand(commandId) || QuickActionIdentity.IsPathScopedCommand(commandId) || !TryNormalizeIdentifier(commandId, out var key)) return 0;

        lock (_gate)
        {
            var best = 0d;
            var hasAssociation = false;
            foreach (var pair in _queryAssociations)
            {
                var similarity = QuerySimilarity(normalizedQuery, pair.Key);
                if (similarity <= 0 || !pair.Value.TryGetValue(key, out var preference)) continue;
                hasAssociation = true;
                var weight = Decay(preference.Weight, preference.LastUsedUtcTicks, utcNow);
                var adjustment = MaximumQueryAssociationAdjustment * (1 - Math.Exp(-weight / 3)) * similarity;
                if (adjustment > best) best = adjustment;
            }
            if (!hasAssociation) return 0;
            var features = QueryChoiceFeaturesLocked(normalizedQuery, commandId, utcNow);
            var modelled = _kale.Adjustment(InsightKaleTasks.PaletteQuery, features, utcNow, 2.5);
            if (modelled > 0)
                best = best > 0 ? Math.Clamp(Math.Max(best, modelled) + Math.Min(best, modelled) * 0.35, 0, 3) : modelled;
            return best;
        }
    }

    private static double QuerySimilarity(string query, string storedQuery)
    {
        if (string.Equals(query, storedQuery, StringComparison.Ordinal)) return 1;
        if (query.Length >= 2 && storedQuery.StartsWith(query, StringComparison.Ordinal)) return 0.72;
        if (storedQuery.Length >= 2 && query.StartsWith(storedQuery, StringComparison.Ordinal)) return 0.78;
        var queryTokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var storedTokens = storedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shared = 0;
        foreach (var token in queryTokens)
            if (storedTokens.Contains(token, StringComparer.Ordinal)) shared++;
        if (shared == 0) return 0;
        var total = Math.Max(queryTokens.Length, storedTokens.Length);
        return Math.Min(0.65, 0.25 + 0.4 * shared / Math.Max(1, total));
    }

    private void EvictWeakestQuery(DateTime utcNow)
    {
        string? weakestQuery = null;
        var weakestStrength = double.MaxValue;
        foreach (var pair in _queryAssociations)
        {
            double strength = 0;
            foreach (var preference in pair.Value.Values)
                strength += Decay(preference.Weight, preference.LastUsedUtcTicks, utcNow);
            if (strength >= weakestStrength) continue;
            weakestStrength = strength;
            weakestQuery = pair.Key;
        }

        if (weakestQuery is not null) _queryAssociations.Remove(weakestQuery);
    }

    public bool HasQueryAssociationData
    {
        get
        {
            lock (_gate)
                return _queryAssociations.Values.Any(commands => commands.Keys.Any(key => !QuickActionIdentity.IsSettingsChangeCommand(key) && !QuickActionIdentity.IsPathScopedCommand(key)));
        }
    }

    public IReadOnlyList<InsightQuickActionPreference> GetQuickActionPreferences(DateTime utcNow)
    {
        lock (_gate)
        {
            var entries = new List<InsightQuickActionPreference>(_quickActionPreferences.Count);
            foreach (var pair in _quickActionPreferences)
            {
                var separator = pair.Key.IndexOf(KeySeparator, StringComparison.Ordinal);
                if (separator <= 0) continue;
                var strength = Strength(pair.Value, utcNow);
                if (strength <= 0) continue;
                entries.Add(new InsightQuickActionPreference(
                    pair.Key[(separator + KeySeparator.Length)..],
                    pair.Key[..separator],
                    strength,
                    new DateTime(pair.Value.LastUsedUtcTicks, DateTimeKind.Utc),
                    FirstUsedDate(pair.Value.FirstUsedUtcTicks)));
            }

            return entries
                .OrderByDescending(entry => entry.Strength)
                .ThenBy(entry => entry.ContextKey, StringComparer.Ordinal)
                .ThenBy(entry => entry.ActionId, StringComparer.Ordinal)
                .ToList();
        }
    }

    public IReadOnlyList<InsightPaletteCommandPreference> GetPaletteCommandPreferences(DateTime utcNow)
    {
        lock (_gate)
        {
            return _palettePreferences
                .Where(pair => !QuickActionIdentity.IsSettingsChangeCommand(pair.Key) && !QuickActionIdentity.IsPathScopedCommand(pair.Key))
                .Select(pair => new InsightPaletteCommandPreference(
                    pair.Key, Strength(pair.Value, utcNow), new DateTime(pair.Value.LastUsedUtcTicks, DateTimeKind.Utc),
                    FirstUsedDate(pair.Value.FirstUsedUtcTicks), pair.Value.Source ?? string.Empty))
                .Where(entry => entry.Strength > 0)
                .OrderByDescending(entry => entry.Strength)
                .ThenBy(entry => entry.CommandId, StringComparer.Ordinal)
                .ToList();
        }
    }

    public IReadOnlyList<InsightQueryAssociation> GetQueryAssociations(DateTime utcNow)
    {
        lock (_gate)
        {
            var entries = new List<InsightQueryAssociation>();
            foreach (var pair in _queryAssociations)
                foreach (var command in pair.Value)
                {
                    if (QuickActionIdentity.IsSettingsChangeCommand(command.Key) || QuickActionIdentity.IsPathScopedCommand(command.Key)) continue;
                    var strength = Strength(command.Value, utcNow);
                    if (strength <= 0) continue;
                    entries.Add(new InsightQueryAssociation(
                        pair.Key, command.Key, strength, new DateTime(command.Value.LastUsedUtcTicks, DateTimeKind.Utc),
                        FirstUsedDate(command.Value.FirstUsedUtcTicks)));
                }

            return entries
                .OrderByDescending(entry => entry.Strength)
                .ThenBy(entry => entry.Query, StringComparer.Ordinal)
                .ThenBy(entry => entry.CommandId, StringComparer.Ordinal)
                .ToList();
        }
    }

    public QuickAccessHintState? GetQuickAccessHintState(string id) => GetHintState(id);

    public QuickAccessHintState? GetHintState(string id)
    {
        if (!TryNormalizeHintId(id, out var key)) return null;
        lock (_gate) return _hintStates.TryGetValue(key, out var entry) ? ToHintState(key, entry) : null;
    }

    public IReadOnlyList<QuickAccessHintState> GetHintStates()
    {
        lock (_gate)
            return _hintStates
                .Select(pair => ToHintState(pair.Key, pair.Value))
                .OrderBy(state => state.Id, StringComparer.Ordinal)
                .ToList();
    }

    public void RecordQuickAccessHintShown(string id, DateTime utcNow)
    {
        if (!TryNormalizeHintId(id, out var key)) return;
        var ticks = utcNow.ToUniversalTime().Ticks;
        lock (_gate)
        {
            var entry = GetOrCreateHintEntry(key);
            entry.ShownCount = Math.Min(10_000, entry.ShownCount + 1);
            entry.LastShownUtcTicks = ticks;
            if (entry.IntroducedUtcTicks == 0) entry.IntroducedUtcTicks = ticks;
        }
    }

    public void RecordQuickAccessHintIgnored(string id, DateTime utcNow)
    {
        if (!TryNormalizeHintId(id, out var key)) return;
        var ticks = utcNow.ToUniversalTime().Ticks;
        lock (_gate)
        {
            var entry = GetOrCreateHintEntry(key);
            entry.DismissCount = Math.Min(10_000, entry.DismissCount + 1);
            entry.DismissedUtcTicks = ticks;
        }
    }

    public void RecordQuickAccessHintDiscovered(string id, DateTime utcNow)
    {
        if (!TryNormalizeHintId(id, out var key)) return;
        var ticks = utcNow.ToUniversalTime().Ticks;
        lock (_gate)
        {
            var entry = GetOrCreateHintEntry(key);
            if (entry.DiscoveredUtcTicks == 0) entry.DiscoveredUtcTicks = ticks;
        }
    }

    public void RecordQuickAccessHintLearned(string id, DateTime utcNow)
    {
        if (!TryNormalizeHintId(id, out var key)) return;
        var ticks = utcNow.ToUniversalTime().Ticks;
        lock (_gate)
        {
            var entry = GetOrCreateHintEntry(key);
            if (entry.LearnedUtcTicks == 0) entry.LearnedUtcTicks = ticks;
        }
    }

    public bool RemoveHintState(string id)
    {
        if (!TryNormalizeHintId(id, out var key)) return false;
        lock (_gate) return _hintStates.Remove(key);
    }

    public void ResetHintStates()
    {
        lock (_gate)
        {
            _hintStates.Clear();
            _kale.ClearDomain(InsightKaleTasks.Hints);
            _kale.ClearDomain(InsightKaleTasks.HintText);
        }
    }

    private HintEntry GetOrCreateHintEntry(string key)
    {
        if (_hintStates.TryGetValue(key, out var entry)) return entry;
        if (_hintStates.Count >= MaximumHintEntries)
        {
            var oldest = _hintStates.MinBy(pair => Math.Max(pair.Value.LastShownUtcTicks, pair.Value.IntroducedUtcTicks));
            if (!string.IsNullOrEmpty(oldest.Key)) _hintStates.Remove(oldest.Key);
        }
        _hintStates[key] = entry = new HintEntry();
        return entry;
    }

    private static QuickAccessHintState ToHintState(string id, HintEntry entry) => new()
    {
        Id = id,
        ShownCount = Math.Clamp(entry.ShownCount, 0, 10_000),
        LastShownAtUtc = HintDate(entry.LastShownUtcTicks),
        DismissCount = Math.Clamp(entry.DismissCount, 0, 10_000),
        DismissedAtUtc = HintDate(entry.DismissedUtcTicks),
        DiscoveredAtUtc = HintDate(entry.DiscoveredUtcTicks),
        LearnedAtUtc = HintDate(entry.LearnedUtcTicks),
    };

    private static DateTime? HintDate(long ticks) =>
        ticks > 0 && ticks <= DateTime.UtcNow.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : null;

    private static void LoadHintStates(Dictionary<string, HintEntry>? source, Dictionary<string, HintEntry> target)
    {
        if (source is null) return;
        foreach (var pair in source
                     .Where(pair => TryNormalizeHintId(pair.Key, out _) && pair.Value is not null)
                     .OrderByDescending(pair => Math.Max(
                         NormalizeTicks(pair.Value!.LastShownUtcTicks),
                         NormalizeTicks(pair.Value.IntroducedUtcTicks)))
                     .Take(MaximumHintEntries))
        {
            if (!TryNormalizeHintId(pair.Key, out var key)) continue;
            var entry = pair.Value!;
            target[key] = new HintEntry
            {
                ShownCount = Math.Clamp(entry.ShownCount, 0, 10_000),
                DismissCount = Math.Clamp(entry.DismissCount, 0, 10_000),
                IntroducedUtcTicks = NormalizeTicks(entry.IntroducedUtcTicks),
                LastShownUtcTicks = NormalizeTicks(entry.LastShownUtcTicks),
                DismissedUtcTicks = NormalizeTicks(entry.DismissedUtcTicks),
                DiscoveredUtcTicks = NormalizeTicks(entry.DiscoveredUtcTicks),
                LearnedUtcTicks = NormalizeTicks(entry.LearnedUtcTicks),
            };
        }
    }

    private static long NormalizeTicks(long ticks) =>
        ticks > 0 && ticks <= DateTime.UtcNow.Ticks ? ticks : 0;

    private static bool TryNormalizeHintId(string? id, out string key)
    {
        var trimmed = id?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > 160 || trimmed.Contains(KeySeparator) ||
            trimmed.Contains(Path.DirectorySeparatorChar) || trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            key = string.Empty;
            return false;
        }
        key = trimmed;
        return true;
    }

    public bool RemoveQuickActionPreference(string actionId, string contextKey)
    {
        if (!TryGetPreferenceKey(actionId, contextKey, out var key)) return false;
        lock (_gate) return _quickActionPreferences.Remove(key);
    }

    public bool RemovePaletteCommandPreference(string commandId)
    {
        if (!TryNormalizeIdentifier(commandId, out var key)) return false;
        lock (_gate) return _palettePreferences.Remove(key);
    }

    public bool RemoveQueryAssociation(string? query, string commandId)
    {
        var normalized = NormalizeQuery(query);
        if (normalized is null || !TryNormalizeIdentifier(commandId, out var key)) return false;

        lock (_gate)
        {
            if (!_queryAssociations.TryGetValue(normalized, out var commands) || !commands.Remove(key)) return false;
            if (commands.Count == 0) _queryAssociations.Remove(normalized);
            return true;
        }
    }

    public IReadOnlyList<InsightLearningDayActivity> GetRecentLearningActivity(DateTime utcNow, int days = 7)
    {
        days = Math.Clamp(days, 1, 31);
        var today = DateOnly.FromDateTime(utcNow.ToLocalTime());
        lock (_gate)
        {
            var entries = new List<InsightLearningDayActivity>(days);
            for (var offset = days - 1; offset >= 0; offset--)
            {
                var date = today.AddDays(-offset);
                _learningDays.TryGetValue(date.DayNumber, out var activity);
                entries.Add(new InsightLearningDayActivity(
                    date,
                    activity?.QuickActionsNew ?? 0,
                    activity?.QuickActionsUpdated ?? 0,
                    activity?.PaletteNew ?? 0,
                    activity?.PaletteUpdated ?? 0,
                    activity?.SearchNew ?? 0,
                    activity?.SearchUpdated ?? 0));
            }

            return entries;
        }
    }

    public void ResetQueryAssociations()
    {
        lock (_gate)
        {
            _queryAssociations.Clear();
            _kale.ClearDomain(InsightKaleTasks.PaletteQuery);
            ClearLearningActivity(LearningCategory.PersonalizedSearch);
        }
    }

    public void ResetQuickActions()
    {
        lock (_gate)
        {
            _quickActionPreferences.Clear();
            _kale.ClearDomain(InsightKaleTasks.QuickActions);
            ClearLearningActivity(LearningCategory.QuickActions);
        }
    }

    public void ResetPalette()
    {
        lock (_gate)
        {
            _palettePreferences.Clear();
            _queryAssociations.Clear();
            _kale.ClearDomain(InsightKaleTasks.PaletteCommands);
            _kale.ClearDomain(InsightKaleTasks.PaletteFiles);
            _kale.ClearDomain(InsightKaleTasks.PaletteSymbols);
            _kale.ClearDomain(InsightKaleTasks.PaletteQuery);
            ClearLearningActivity(LearningCategory.CommandPalette);
            ClearLearningActivity(LearningCategory.PersonalizedSearch);
        }
    }

    public void ResetCompletionLearning()
    {
        lock (_gate) _kale.ClearDomain(InsightKaleTasks.Completion);
    }

    public void ResetHintKale()
    {
        lock (_gate)
        {
            _kale.ClearDomain(InsightKaleTasks.Hints);
            _kale.ClearDomain(InsightKaleTasks.HintText);
        }
    }

    public string GenerateHintText(QuickAccessHintCandidate candidate, QuickAccessHintState? state, QuickAccessHintContext context, string tone = "calm")
    {
        lock (_gate)
        {
            var text = _kale.GenerateHintText(candidate, state, context, tone);
            if (text.Length > 0 && _lastHintTexts.Count < MaximumHintEntries)
                _lastHintTexts[candidate.Id] = text;
            return text;
        }
    }

    public void TrainHintTextChoice(string candidateId, bool accepted, QuickAccessHintCandidate candidate, QuickAccessHintContext context)
    {
        lock (_gate)
        {
            if (!_lastHintTexts.TryGetValue(candidateId, out var text) || text.Length == 0) return;
            var features = InsightKaleFeatures.HintText(text, candidate, null, context);
            if (accepted)
                _kale.TrainChoice(InsightKaleTasks.HintText, features, null, context.UtcNow, scale: 1);
            else
                _kale.TrainRejection(InsightKaleTasks.HintText, new[] { (IEnumerable<string>)features }, context.UtcNow, scale: 0.6);
            _lastHintTexts.Remove(candidateId);
        }
    }

    public string BackupFilePath => FilePath + BackupSuffix;

    public bool HasBackup => File.Exists(BackupFilePath);

    public void CreateBackup()
    {
        Save();

        var payload = File.ReadAllText(FilePath);
        try { JsonNode.Parse(payload); }
        catch (Exception ex) when (ex is JsonException)
        {
            throw new InvalidDataException("Current Insight data is not readable JSON; refusing to back up a corrupt file.", ex);
        }

        WriteAtomically(BackupFilePath, payload);
    }

    public void RestoreBackup()
    {
        var backupPath = BackupFilePath;
        if (!File.Exists(backupPath))
            throw new FileNotFoundException("No Insight backup file exists.", backupPath);

        var payload = File.ReadAllText(backupPath);
        if (string.IsNullOrWhiteSpace(payload))
            throw new InvalidDataException("Insight backup file is empty.");

        try { JsonNode.Parse(payload); }
        catch (Exception ex) when (ex is JsonException)
        {
            throw new InvalidDataException("Insight backup is not readable JSON.", ex);
        }

        WriteAtomically(FilePath, payload);
        WriteAtomically(RecoveryFilePath(FilePath), payload);
    }

    public void DeleteBackup()
    {
        var backupPath = BackupFilePath;
        if (File.Exists(backupPath))
            File.Delete(backupPath);
    }

    public void Save()
    {
        lock (_gate)
        {
            if (IsNewerDocumentOnDisk(FilePath, DocumentVersion)) return;
            var document = new LearningDocument
            {
                Version = DocumentVersion,
                Preferences = _quickActionPreferences,
                Kale = _kale.Export(),
                PalettePreferences = _palettePreferences,
                QueryAssociations = _queryAssociations,
                AnalysisActiveDays = _analysisActiveDays.ToList(),
                Hints = _hintStates,
                Signals = _signals,
                LearningDays = _learningDays.ToDictionary(
                    pair => pair.Key.ToString(CultureInfo.InvariantCulture),
                    pair => pair.Value,
                    StringComparer.Ordinal),
            };
            var payload = JsonSerializer.Serialize(document, JsonOptions);
            WriteAtomically(FilePath, payload);
            WriteAtomically(RecoveryFilePath(FilePath), payload);
        }
    }

    internal static void WriteAtomically(string path, string payload)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory)) throw new IOException("Learning data path has no parent folder.");

        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
            catch (PlatformNotSupportedException) { }
        }

        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(tempPath, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(payload);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < 4)
                {
                    Thread.Sleep(40);
                }
            }
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private static void LoadQueryAssociations(
        Dictionary<string, Dictionary<string, Preference>>? source,
        Dictionary<string, Dictionary<string, Preference>> target)
    {
        if (source is null) return;
        foreach (var pair in source
                     .Where(pair => pair.Value is not null &&
                                    pair.Key.Length <= MaximumQueryLength &&
                                    string.Equals(NormalizeQuery(pair.Key), pair.Key, StringComparison.Ordinal))
                     .OrderByDescending(pair => MostRecentUseTicks(pair.Value!))
                     .Take(MaximumQueryEntries))
        {
            var commands = new Dictionary<string, Preference>(StringComparer.Ordinal);
            LoadPreferences(pair.Value, commands, MaximumCommandsPerQuery, MaximumQueryWeight);
            if (commands.Count > 0) target[pair.Key] = commands;
        }
    }

    private static void LoadAnalysisDays(List<int>? source, SortedSet<int> target)
    {
        if (source is null) return;
        foreach (var day in source
                     .Where(day => day >= 0 && day < DateOnly.MaxValue.DayNumber)
                     .OrderBy(day => day))
        {
            target.Add(day);
            if (target.Count >= AnalysisPeriodDays) return;
        }
    }

    private static void SeedAnalysisDaysFromHistory(InsightLearningStore store)
    {
        var days = new SortedSet<int>();
        foreach (var preference in store._quickActionPreferences.Values)
            AddAnalysisDay(days, preference.LastUsedUtcTicks);
        foreach (var ticks in store._kale.LastUpdatedTicks())
            AddAnalysisDay(days, ticks);
        foreach (var preference in store._palettePreferences.Values)
            AddAnalysisDay(days, preference.LastUsedUtcTicks);
        foreach (var commands in store._queryAssociations.Values)
            foreach (var preference in commands.Values)
                AddAnalysisDay(days, preference.LastUsedUtcTicks);

        foreach (var day in days.Take(AnalysisPeriodDays))
            store._analysisActiveDays.Add(day);
    }

    private static void AddAnalysisDay(SortedSet<int> days, long utcTicks)
    {
        if (utcTicks <= 0 || utcTicks > DateTime.MaxValue.Ticks) return;
        days.Add(DateOnly.FromDateTime(new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime()).DayNumber);
    }

    private static long MostRecentUseTicks(Dictionary<string, Preference> preferences)
    {
        long mostRecent = 0;
        foreach (var preference in preferences.Values)
            if (preference is not null && preference.LastUsedUtcTicks > mostRecent)
                mostRecent = preference.LastUsedUtcTicks;
        return mostRecent;
    }

    private static void LoadPreferences(Dictionary<string, Preference>? source, Dictionary<string, Preference> target, int maximum, double maximumWeight = MaximumWeight)
    {
        if (source is null) return;
        foreach (var pair in source
                     .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Key.Length <= 160 &&
                                    !QuickActionIdentity.IsPathScopedCommand(pair.Key) &&
                                    pair.Value is { Weight: > 0 } && double.IsFinite(pair.Value.Weight) &&
                                    pair.Value.LastUsedUtcTicks > 0 &&
                                    pair.Value.LastUsedUtcTicks <= DateTime.MaxValue.Ticks)
                     .OrderByDescending(pair => pair.Value.LastUsedUtcTicks)
                     .Take(maximum))
        {
            target[pair.Key] = new Preference
            {
                Weight = Math.Min(maximumWeight, pair.Value.Weight),
                LastUsedUtcTicks = pair.Value.LastUsedUtcTicks,
                FirstUsedUtcTicks = NormalizeFirstUsedTicks(pair.Value.FirstUsedUtcTicks, pair.Value.LastUsedUtcTicks),
                Source = NormalizePaletteSource(pair.Value.Source),
            };
        }
    }

    private void RecordPreference(
        Dictionary<string, Preference> preferences,
        int maximum,
        string key,
        DateTime utcNow,
        LearningCategory category,
        double maximumWeight = MaximumWeight,
        double amount = 1,
        string? source = null)
    {
        var ticks = utcNow.ToUniversalTime().Ticks;
        var day = LocalDayNumber(utcNow);
        if (preferences.TryGetValue(key, out var existing))
        {
            var current = Decay(existing.Weight, existing.LastUsedUtcTicks, utcNow);
            var isNewUseDay = LocalDayNumberFromTicks(existing.LastUsedUtcTicks) != day;
            existing.Weight = Math.Min(maximumWeight, current + amount);
            existing.LastUsedUtcTicks = ticks;
            if (existing.FirstUsedUtcTicks > ticks) existing.FirstUsedUtcTicks = 0;
            if (source is not null) existing.Source = source;
            if (isNewUseDay) AddLearningActivity(day, category, isNew: false);
            return;
        }

        if (preferences.Count >= maximum)
        {
            var weakest = preferences.MinBy(pair => Decay(pair.Value.Weight, pair.Value.LastUsedUtcTicks, utcNow));
            if (!string.IsNullOrEmpty(weakest.Key)) preferences.Remove(weakest.Key);
        }

        preferences[key] = new Preference
        {
            Weight = Math.Min(maximumWeight, amount),
            LastUsedUtcTicks = ticks,
            FirstUsedUtcTicks = ticks,
            Source = source,
        };
        AddLearningActivity(day, category, isNew: true);
    }

    private static string? NormalizePaletteSource(string? source) =>
        source is InsightPaletteCommandSources.CommandPalette or InsightPaletteCommandSources.ActivityBar ? source : null;

    private void AddLearningActivity(int dayNumber, LearningCategory category, bool isNew)
    {
        if (dayNumber < 0) return;
        if (!_learningDays.TryGetValue(dayNumber, out var activity))
            _learningDays[dayNumber] = activity = new LearningDayActivity();
        switch (category)
        {
            case LearningCategory.QuickActions:
                if (isNew) activity.QuickActionsNew = IncrementLearningCount(activity.QuickActionsNew);
                else activity.QuickActionsUpdated = IncrementLearningCount(activity.QuickActionsUpdated);
                break;
            case LearningCategory.CommandPalette:
                if (isNew) activity.PaletteNew = IncrementLearningCount(activity.PaletteNew);
                else activity.PaletteUpdated = IncrementLearningCount(activity.PaletteUpdated);
                break;
            case LearningCategory.PersonalizedSearch:
                if (isNew) activity.SearchNew = IncrementLearningCount(activity.SearchNew);
                else activity.SearchUpdated = IncrementLearningCount(activity.SearchUpdated);
                break;
        }

        while (_learningDays.Count > MaximumLearningHistoryDays)
        {
            var oldest = _learningDays.Keys.Min();
            _learningDays.Remove(oldest);
        }
    }

    private static int IncrementLearningCount(int count) =>
        Math.Min(MaximumDailyLearningEvents, count + 1);

    private void ClearLearningActivity(LearningCategory category)
    {
        var emptyDays = new List<int>();
        foreach (var pair in _learningDays)
        {
            var activity = pair.Value;
            switch (category)
            {
                case LearningCategory.QuickActions:
                    activity.QuickActionsNew = 0;
                    activity.QuickActionsUpdated = 0;
                    break;
                case LearningCategory.CommandPalette:
                    activity.PaletteNew = 0;
                    activity.PaletteUpdated = 0;
                    break;
                case LearningCategory.PersonalizedSearch:
                    activity.SearchNew = 0;
                    activity.SearchUpdated = 0;
                    break;
            }
            if (!HasLearningActivity(activity)) emptyDays.Add(pair.Key);
        }
        foreach (var day in emptyDays) _learningDays.Remove(day);
    }

    private static bool HasLearningActivity(LearningDayActivity activity) =>
        activity.QuickActionsNew > 0 || activity.QuickActionsUpdated > 0 ||
        activity.PaletteNew > 0 || activity.PaletteUpdated > 0 ||
        activity.SearchNew > 0 || activity.SearchUpdated > 0;

    private static int LocalDayNumber(DateTime utcNow) =>
        DateOnly.FromDateTime(utcNow.ToLocalTime()).DayNumber;

    private static int LocalDayNumberFromTicks(long ticks)
    {
        if (ticks <= 0 || ticks > DateTime.MaxValue.Ticks) return -1;
        return DateOnly.FromDateTime(new DateTime(ticks, DateTimeKind.Utc).ToLocalTime()).DayNumber;
    }

    private static DateTime? FirstUsedDate(long ticks) =>
        ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : null;

    private static long NormalizeFirstUsedTicks(long firstUsedUtcTicks, long lastUsedUtcTicks) =>
        firstUsedUtcTicks > 0 && firstUsedUtcTicks <= lastUsedUtcTicks && lastUsedUtcTicks <= DateTime.MaxValue.Ticks
            ? firstUsedUtcTicks
            : 0;

    private static double GetPreferenceAdjustment(Dictionary<string, Preference> preferences, string key, DateTime utcNow, double cap)
    {
        if (!preferences.TryGetValue(key, out var preference)) return 0;
        var weight = Decay(preference.Weight, preference.LastUsedUtcTicks, utcNow);
        return cap * (1 - Math.Exp(-weight / 3));
    }

    public double GetKaleAdjustment(string task, IEnumerable<string> features, DateTime utcNow, double maximumAdjustment, bool enabled, int minimumPositiveDecisions = 0)
    {
        if (!enabled) return 0;
        lock (_gate) return _kale.Adjustment(task, features, utcNow, maximumAdjustment, minimumPositiveDecisions);
    }

    public void TrainKaleChoice(string task, IEnumerable<string> chosenFeatures, IEnumerable<IEnumerable<string>>? alternativeFeatures, DateTime utcNow, bool enabled, double scale = 1, bool markActivity = true)
    {
        if (!enabled) return;
        if (markActivity) MarkAnalysisActivity(utcNow);
        lock (_gate) _kale.TrainChoice(task, chosenFeatures, alternativeFeatures, utcNow, scale);
    }

    public void TrainKaleRejection(string task, IEnumerable<IEnumerable<string>>? rejectedFeatures, DateTime utcNow, bool enabled, double scale = 1)
    {
        if (!enabled) return;
        lock (_gate) _kale.TrainRejection(task, rejectedFeatures, utcNow, scale);
    }

    public InsightKaleModelStats GetKaleStats(DateTime utcNow)
    {
        lock (_gate) return _kale.GetStats(utcNow);
    }

    public int GetKaleUpdates(string task)
    {
        lock (_gate) return _kale.Updates(task);
    }

    private double GetPersonalizedAdjustment(QuickActionItem action, DateTime utcNow)
    {
        var contextual = GetPreferenceAdjustment(_quickActionPreferences, action.ContextKey.Trim() + KeySeparator + action.Id.Trim(), utcNow, MaximumQuickActionAdjustment);
        if (!_kale.HasSignal(InsightKaleTasks.QuickActions)) return contextual;
        var features = QuickActionFeaturesLocked(action, utcNow);
        var modelled = _kale.Adjustment(InsightKaleTasks.QuickActions, features, utcNow, MaximumQuickActionAdjustment);
        if (modelled <= 0) return contextual;
        if (contextual <= 0) return Math.Clamp(modelled, 0, MaximumQuickActionAdjustment);
        return Math.Clamp(Math.Max(contextual, modelled) + Math.Min(contextual, modelled) * 0.35, 0, MaximumQuickActionAdjustment);
    }

    private static double Strength(Preference preference, DateTime utcNow) =>
        1 - Math.Exp(-Decay(preference.Weight, preference.LastUsedUtcTicks, utcNow) / 3);

    private static double Decay(double weight, long lastUsedUtcTicks, DateTime utcNow)
    {
        var usedAt = new DateTime(lastUsedUtcTicks, DateTimeKind.Utc);
        var elapsedDays = Math.Max(0, (utcNow.ToUniversalTime() - usedAt).TotalDays);
        return Math.Clamp(weight, 0, MaximumWeight) * Math.Pow(0.5, elapsedDays / PreferenceHalfLifeDays);
    }

    private static bool TryGetPreferenceKey(string actionId, string contextKey, out string key)
    {
        if (string.IsNullOrWhiteSpace(actionId) || string.IsNullOrWhiteSpace(contextKey))
        {
            key = string.Empty;
            return false;
        }

        key = contextKey.Trim() + KeySeparator + actionId.Trim();
        return key.Length <= 160;
    }

    private static bool TryNormalizeIdentifier(string? value, out string key)
    {
        if (string.IsNullOrWhiteSpace(value)) { key = string.Empty; return false; }
        var trimmed = value.Trim();
        if (trimmed.Length is 0 or > 120 || trimmed.Contains(KeySeparator) || trimmed.Contains(Path.DirectorySeparatorChar) || trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            key = string.Empty;
            return false;
        }
        key = trimmed;
        return true;
    }

    private enum LearningCategory
    {
        QuickActions,
        CommandPalette,
        PersonalizedSearch,
    }

    private static void LoadSignals(Dictionary<string, InsightSignalHistoryEntry>? source, Dictionary<string, InsightSignalHistoryEntry> target)
    {
        if (source is null) return;
        foreach (var pair in source)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length > 160 || pair.Value is null) continue;
            if (pair.Key.Contains(KeySeparator) || pair.Key.Contains('/') || pair.Key.Contains('\\')) continue;
            if (target.Count >= 512) return;
            target[pair.Key] = new InsightSignalHistoryEntry
            {
                LastUtcTicks = NormalizeTicks(pair.Value.LastUtcTicks),
                Streak = Math.Clamp(pair.Value.Streak, 0, 32),
                DayNumber = Math.Max(0, pair.Value.DayNumber),
                DailyCount = Math.Clamp(pair.Value.DailyCount, 0, 500),
            };
        }
    }

    private double RecordSignalLocked(string actionId, DateTime utcNow, bool passive = false) =>
        InsightSignalPolicy.Evaluate(_signals, actionId, utcNow, out _, passive);

    private static void LoadLearningDays(Dictionary<string, LearningDayActivity>? source, Dictionary<int, LearningDayActivity> target)
    {
        if (source is null) return;
        var parsedDays = new List<(int Day, LearningDayActivity Activity)>();
        foreach (var pair in source)
        {
            if (!int.TryParse(pair.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var day)) continue;
            if (day < 0 || day >= DateOnly.MaxValue.DayNumber || pair.Value is null) continue;
            var value = pair.Value;
            var activity = new LearningDayActivity
            {
                QuickActionsNew = ClampLearningCount(value.QuickActionsNew),
                QuickActionsUpdated = ClampLearningCount(value.QuickActionsUpdated),
                PaletteNew = ClampLearningCount(value.PaletteNew),
                PaletteUpdated = ClampLearningCount(value.PaletteUpdated),
                SearchNew = ClampLearningCount(value.SearchNew),
                SearchUpdated = ClampLearningCount(value.SearchUpdated),
            };
            if (HasLearningActivity(activity)) parsedDays.Add((day, activity));
        }

        foreach (var entry in parsedDays.OrderByDescending(entry => entry.Day).Take(MaximumLearningHistoryDays))
            target[entry.Day] = entry.Activity;
    }

    private static int ClampLearningCount(int count) => Math.Clamp(count, 0, MaximumDailyLearningEvents);

    private enum DocumentState
    {
        Missing,
        Valid,
        NewerVersion,
        Invalid,
    }

    private sealed class LearningDocument
    {
        public LearningDocument() { }
        public int Version { get; set; }
        public Dictionary<string, Preference>? Preferences { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, KaleDomainState>? Kale { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, Preference>? PalettePreferences { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, Preference>>? QueryAssociations { get; set; } = new(StringComparer.Ordinal);
        public List<int>? AnalysisActiveDays { get; set; } = new();
        public Dictionary<string, HintEntry>? Hints { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, InsightSignalHistoryEntry>? Signals { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, LearningDayActivity>? LearningDays { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class LearningDayActivity
    {
        public LearningDayActivity() { }
        public int QuickActionsNew { get; set; }
        public int QuickActionsUpdated { get; set; }
        public int PaletteNew { get; set; }
        public int PaletteUpdated { get; set; }
        public int SearchNew { get; set; }
        public int SearchUpdated { get; set; }
    }

    private sealed class HintEntry
    {
        public HintEntry() { }
        public int ShownCount { get; set; }
        public long IntroducedUtcTicks { get; set; }
        public long LastShownUtcTicks { get; set; }
        public int DismissCount { get; set; }
        public long DismissedUtcTicks { get; set; }
        public long DiscoveredUtcTicks { get; set; }
        public long LearnedUtcTicks { get; set; }
    }

    private sealed class Preference
    {
        public Preference() { }
        public double Weight { get; set; }
        public long LastUsedUtcTicks { get; set; }
        public long FirstUsedUtcTicks { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Source { get; set; }
    }

}

public sealed record InsightQuickActionPreference(string ActionId, string ContextKey, double Strength, DateTime LastUsedUtc, DateTime? FirstUsedUtc = null);

public sealed record InsightPaletteCommandPreference(string CommandId, double Strength, DateTime LastUsedUtc, DateTime? FirstUsedUtc = null, string Source = "");

public static class InsightPaletteCommandSources
{
    public const string CommandPalette = "command-palette";
    public const string ActivityBar = "activity-bar";
}

public sealed record InsightQueryAssociation(string Query, string CommandId, double Strength, DateTime LastUsedUtc, DateTime? FirstUsedUtc = null);

public sealed record InsightLearningDayActivity(
    DateOnly Date,
    int QuickActionsNew,
    int QuickActionsUpdated,
    int PaletteNew,
    int PaletteUpdated,
    int SearchNew,
    int SearchUpdated)
{
    public int NewCount => QuickActionsNew + PaletteNew + SearchNew;

    public int UpdatedCount => QuickActionsUpdated + PaletteUpdated + SearchUpdated;

    public int TotalCount => NewCount + UpdatedCount;
}

public sealed record InsightLearningSnapshot(
    bool LearningEnabled,
    bool QuickActionsLearningEnabled,
    bool CommandPaletteLearningEnabled,
    IReadOnlyList<InsightQuickActionPreference> QuickActions,
    IReadOnlyList<InsightPaletteCommandPreference> CommandPalette,
    IReadOnlyList<InsightQueryAssociation> QueryAssociations)
{
    public int TotalCount => QuickActions.Count + CommandPalette.Count + QueryAssociations.Count;
}
