// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Kodo.Insight;

public sealed record InsightActivityCell(DateOnly Date, bool IsActive, bool IsFuture, bool IsGrace);

public sealed record InsightActivitySnapshot(
    DateOnly Today,
    DateOnly RangeStart,
    DateOnly RangeEnd,
    bool IsActiveToday,
    int CurrentStreak,
    int LongestStreak,
    int ActiveDaysInRange,
    IReadOnlyList<InsightActivityCell> Cells);

public sealed class InsightActivityStore
{
    internal const int DocumentVersion = 1;
    public const int DisplayWeeks = 53;
    public const int MaximumStoredDays = 400;
    public const int GraceIntervalDays = 14;
    public static IReadOnlyList<int> MilestoneDays { get; } = [3, 7, 14, 30, 60, 100, 200, 365];
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, MaxDepth = 4 };
    private readonly SortedSet<int> _activeDays = new();
    private readonly object _gate = new();

    public InsightActivityStore(string filePath) => FilePath = filePath;

    public string FilePath { get; }

    public bool LoadFailed { get; private set; }

    public bool HasActivity
    {
        get
        {
            lock (_gate) return _activeDays.Count > 0;
        }
    }

    public static InsightActivityStore Load(string filePath)
    {
        var store = new InsightActivityStore(filePath);
        var main = TryReadDocument(filePath, out var mainState);
        if (mainState == DocumentState.NewerVersion) return store;

        ActivityDocument? document = null;
        var usedRecovery = false;
        var recovery = TryReadDocument(InsightLearningStore.RecoveryFilePath(filePath), out var recoveryState);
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

        if (document?.ActiveDays is null) return store;
        foreach (var day in document.ActiveDays
                     .Where(day => day >= 0 && day < DateOnly.MaxValue.DayNumber)
                     .OrderByDescending(day => day)
                     .Take(MaximumStoredDays))
            store._activeDays.Add(day);

        if (usedRecovery)
        {
            try { InsightLearningStore.WriteAtomically(filePath, JsonSerializer.Serialize(document, JsonOptions)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return store;
    }

    private static ActivityDocument? TryReadDocument(string path, out DocumentState state)
    {
        state = DocumentState.Missing;
        if (!File.Exists(path)) return null;

        try
        {
            var document = JsonSerializer.Deserialize<ActivityDocument>(File.ReadAllText(path), JsonOptions);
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

    public bool RecordActivity(DateTime utcNow)
    {
        var day = DateOnly.FromDateTime(utcNow.ToLocalTime()).DayNumber;
        lock (_gate)
        {
            if (!_activeDays.Add(day)) return false;
            while (_activeDays.Count > MaximumStoredDays)
            {
                var oldest = _activeDays.Min;
                _activeDays.Remove(oldest);
            }
            return true;
        }
    }

    public void Reset()
    {
        lock (_gate) _activeDays.Clear();
    }

    public void Save()
    {
        lock (_gate)
        {
            if (InsightLearningStore.IsNewerDocumentOnDisk(FilePath, DocumentVersion)) return;
            var document = new ActivityDocument
            {
                Version = DocumentVersion,
                ActiveDays = _activeDays.ToList(),
            };
            var payload = JsonSerializer.Serialize(document, JsonOptions);
            InsightLearningStore.WriteAtomically(FilePath, payload);
            InsightLearningStore.WriteAtomically(InsightLearningStore.RecoveryFilePath(FilePath), payload);
        }
    }

    public InsightActivitySnapshot GetSnapshot(DateTime utcNow, int weeks = DisplayWeeks)
    {
        weeks = Math.Clamp(weeks, 1, DisplayWeeks);
        var todayDate = DateOnly.FromDateTime(utcNow.ToLocalTime());
        var today = todayDate.DayNumber;
        var endDate = todayDate.AddDays(6 - (int)todayDate.DayOfWeek);
        var startDate = endDate.AddDays(-(weeks * 7 - 1));

        lock (_gate)
        {
            var eligible = _activeDays.Where(day => day >= 0 && day <= today).ToList();
            var activeSet = new HashSet<int>(eligible);
            var (currentStreak, longestStreak, graceDays) = CalculateStreaksWithGrace(eligible, today);
            var activeDaysInRange = eligible.Count(day => day >= startDate.DayNumber && day <= endDate.DayNumber);
            var cells = new List<InsightActivityCell>(weeks * 7);
            for (var week = 0; week < weeks; week++)
                for (var dayOfWeek = 0; dayOfWeek < 7; dayOfWeek++)
                {
                    var date = startDate.AddDays(week * 7 + dayOfWeek);
                    var dayNumber = date.DayNumber;
                    var isFuture = dayNumber > today;
                    var isActive = !isFuture && activeSet.Contains(dayNumber);
                    var isGrace = !isFuture && !isActive && graceDays.Contains(dayNumber);
                    cells.Add(new InsightActivityCell(date, isActive, isFuture, isGrace));
                }

            return new InsightActivitySnapshot(
                todayDate,
                startDate,
                endDate,
                activeSet.Contains(today),
                currentStreak,
                longestStreak,
                activeDaysInRange,
                cells);
        }
    }

    internal static (int CurrentStreak, int LongestStreak, HashSet<int> GraceDays) CalculateStreaksWithGrace(
        IEnumerable<int> activeDays,
        int todayDayNumber)
    {
        var ordered = activeDays
            .Where(day => day >= 0 && day <= todayDayNumber)
            .Distinct()
            .OrderBy(day => day)
            .ToList();
        var graceDays = new HashSet<int>();
        if (ordered.Count == 0) return (0, 0, graceDays);

        var chain = 1;
        var longest = 1;
        var lastActive = ordered[0];
        var lastGrace = -1;
        for (var index = 1; index < ordered.Count; index++)
        {
            var day = ordered[index];
            var gap = day - lastActive - 1;
            if (gap == 0)
            {
                chain++;
                lastActive = day;
                if (chain > longest) longest = chain;
                continue;
            }

            if (gap == 1)
            {
                var graceDay = lastActive + 1;
                if (chain >= GraceIntervalDays && (lastGrace < 0 || graceDay - lastGrace >= GraceIntervalDays))
                {
                    graceDays.Add(graceDay);
                    chain += 2;
                    lastGrace = graceDay;
                    lastActive = day;
                    if (chain > longest) longest = chain;
                    continue;
                }
            }

            chain = 1;
            lastActive = day;
            lastGrace = -1;
        }

        var currentStreak = 0;
        if (lastActive == todayDayNumber)
        {
            currentStreak = chain;
        }
        else
        {
            var missingDaysAfterLastActive = todayDayNumber - 1 - lastActive;
            if (missingDaysAfterLastActive == 0)
            {
                currentStreak = chain;
            }
            else if (missingDaysAfterLastActive == 1)
            {
                var graceDay = lastActive + 1;
                if (chain >= GraceIntervalDays && (lastGrace < 0 || graceDay - lastGrace >= GraceIntervalDays))
                {
                    graceDays.Add(graceDay);
                    chain++;
                    if (chain > longest) longest = chain;
                    currentStreak = chain;
                }
            }
        }

        return (currentStreak, longest, graceDays);
    }

    internal static int CalculateCurrentStreak(IReadOnlySet<int> activeDays, int todayDayNumber)
    {
        var cursor = activeDays.Contains(todayDayNumber) ? todayDayNumber : todayDayNumber - 1;
        if (!activeDays.Contains(cursor)) return 0;
        var streak = 0;
        while (activeDays.Contains(cursor))
        {
            streak++;
            cursor--;
        }
        return streak;
    }

    internal static int CalculateLongestStreak(IEnumerable<int> activeDays)
    {
        var longest = 0;
        var current = 0;
        var previous = int.MinValue;
        foreach (var day in activeDays.Distinct().OrderBy(day => day))
        {
            current = previous != int.MinValue && day == previous + 1 ? current + 1 : 1;
            if (current > longest) longest = current;
            previous = day;
        }
        return longest;
    }

    private enum DocumentState
    {
        Missing,
        Valid,
        NewerVersion,
        Invalid,
    }

    private sealed class ActivityDocument
    {
        public ActivityDocument() { }
        public int Version { get; set; }
        public List<int>? ActiveDays { get; set; } = new();
    }
}
