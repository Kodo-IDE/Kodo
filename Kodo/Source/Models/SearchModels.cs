// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Kodo.Models;

internal enum SearchMode
{
    FindInFile,
    FileByName,
    ProjectSearch
}

internal enum SearchScope
{
    Project,
    CurrentFolder,
    Selection
}

internal enum SearchSortMode
{
    File,
    Relevance
}

internal static class SearchFilterRules
{
    public static List<string> ParseTokens(string? filter, List<string>? invalid = null)
    {
        var valid = new List<string>();
        if (string.IsNullOrWhiteSpace(filter)) return valid;
        foreach (var raw in filter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = raw.Trim().Replace('\\', '/');
            if (IsValidToken(token)) valid.Add(token);
            else invalid?.Add(raw.Trim());
        }
        return valid;
    }

    public static bool IsValidToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128) return false;
        if (token.Contains("..", StringComparison.Ordinal)) return false;
        foreach (var character in token)
        {
            if (character < 32 || character is '<' or '>' or '"' or '|' or ':')
                return false;
        }
        return true;
    }

    public static string Sanitize(string? filter) =>
        string.Join(", ", ParseTokens(filter).Distinct(StringComparer.OrdinalIgnoreCase));

    public static string RemoveToken(string filter, string pattern)
    {
        if (string.IsNullOrWhiteSpace(filter)) return string.Empty;
        var remaining = filter
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => !string.Equals(token.Trim().Replace('\\', '/'), pattern, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return string.Join(", ", remaining);
    }
}

public sealed class SearchFilterChip
{
    public string Pattern { get; init; } = string.Empty;
    public bool IsExclude { get; init; }
}

public sealed class SavedSearch
{
    public string Query { get; set; } = string.Empty;
    public string IncludeFilter { get; set; } = string.Empty;
    public string ExcludeFilter { get; set; } = string.Empty;
    public bool MatchCase { get; set; }
    public bool WholeWord { get; set; }
    public bool UseRegex { get; set; }
    public string Mode { get; set; } = "ProjectSearch";

    public string ChipText => string.IsNullOrWhiteSpace(Query)
        ? "Untitled search"
        : Query.Length > 32 ? Query[..32] + "..." : Query;

    public string Summary
    {
        get
        {
            var parts = new List<string>
            {
                Mode switch
                {
                    "FindInFile" => "Find in File",
                    "FileByName" => "File by Name",
                    _ => "Project Search",
                },
            };
            if (MatchCase) parts.Add("Match case");
            if (WholeWord) parts.Add("Whole word");
            if (UseRegex) parts.Add("Regular expression");
            if (!string.IsNullOrWhiteSpace(IncludeFilter)) parts.Add($"Include: {IncludeFilter}");
            if (!string.IsNullOrWhiteSpace(ExcludeFilter)) parts.Add($"Exclude: {ExcludeFilter}");
            return string.Join(" | ", parts);
        }
    }
}

internal sealed class SearchIgnoreRules
{
    private static readonly HashSet<string> DefaultIgnoreDirectories = new(FileSystemPaths.Comparer)
    {
        ".git", "node_modules", "bin", "obj", "dist", ".vs",
    };

    private readonly List<(string Pattern, string Root, bool Negated, bool Anchored)> _rules = new();
    private readonly List<string> _includePatterns = new();
    private readonly List<string> _excludePatterns = new();
    public string IncludeFilterSnapshot { get; set; } = "";
    public string ExcludeFilterSnapshot { get; set; } = "";
    public string RootSnapshot { get; set; } = "";

    public static SearchIgnoreRules Load(string projectRoot, string? includeFilter = null, string? excludeFilter = null)
    {
        var rules = new SearchIgnoreRules();
        var dir = projectRoot;
        var gitignoreFiles = new List<(string Path, string Root)>();
        while (!string.IsNullOrEmpty(dir))
        {
            var gitignore = Path.Combine(dir, ".gitignore");
            if (File.Exists(gitignore))
                gitignoreFiles.Add((gitignore, dir));

            var parent = Path.GetDirectoryName(dir);
            if (parent is null || parent == dir) break;
            dir = parent;
        }
        for (var i = gitignoreFiles.Count - 1; i >= 0; i--)
            rules.LoadFile(gitignoreFiles[i].Path, gitignoreFiles[i].Root);

        if (!string.IsNullOrWhiteSpace(includeFilter))
        {
            foreach (var pat in includeFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                rules._includePatterns.Add(pat);
        }
        if (!string.IsNullOrWhiteSpace(excludeFilter))
        {
            foreach (var pat in excludeFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                rules._excludePatterns.Add(pat);
        }

        return rules;
    }

    private void LoadFile(string gitignorePath, string rootDir)
    {
        try
        {
            foreach (var raw in File.ReadLines(gitignorePath))
            {
                var line = raw.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line) || line[0] == '#') continue;

                var negated = line[0] == '!';
                if (negated) line = line[1..];
                if (string.IsNullOrWhiteSpace(line)) continue;

                var anchored = line[0] is '/' or '\\';
                if (anchored)
                    line = line[1..];
                if (string.IsNullOrWhiteSpace(line)) continue;

                _rules.Add((line, rootDir, negated, anchored));
            }
        }
        catch { }
    }

    public bool ShouldSkipDirectory(string dirPath)
    {
        var name = Path.GetFileName(dirPath);
        if (string.IsNullOrEmpty(name)) return false;

        if (DefaultIgnoreDirectories.Contains(name)) return true;
        if (IsHiddenOnDisk(dirPath)) return true;

        var ignored = false;
        foreach (var (pattern, root, negated, anchored) in _rules)
        {
            if (pattern.Length > 0 && pattern[^1] == '/')
            {
                var p = pattern[..^1];
                if (MatchesDirectoryPath(p, root, dirPath, name, anchored))
                    ignored = !negated;
                continue;
            }

            if (MatchesDirectoryPath(pattern, root, dirPath, name, anchored))
                ignored = !negated;
        }

        return ignored;
    }

    public bool ShouldSkipFile(string filePath)
    {
        if (IsHiddenOnDisk(filePath)) return true;

        var name = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(name)) return false;

        var ignored = false;
        foreach (var (pattern, root, negated, anchored) in _rules)
        {
            if (MatchesFilePath(pattern, root, filePath, anchored))
                ignored = !negated;
        }
        if (ignored) return true;

        if (_excludePatterns.Count > 0)
        {
            var relPath = RelativeFilterPath(filePath);
            foreach (var pat in _excludePatterns)
            {
                if (MatchesGlob(NormalizeFilterPattern(pat), name) || MatchesGlob(NormalizeFilterPattern(pat), relPath))
                    return true;
            }
        }

        if (_includePatterns.Count > 0)
        {
            var relPath2 = RelativeFilterPath(filePath);
            var included = false;
            foreach (var pat in _includePatterns)
            {
                if (MatchesGlob(NormalizeFilterPattern(pat), name) || MatchesGlob(NormalizeFilterPattern(pat), relPath2))
                {
                    included = true;
                    break;
                }
            }
            if (!included) return true;
        }

        return false;
    }

    private string RelativeFilterPath(string filePath)
    {
        if (!string.IsNullOrEmpty(RootSnapshot))
        {
            try
            {
                var full = Path.GetFullPath(filePath);
                if (FileSystemPaths.IsPrefixOf(full, RootSnapshot))
                    return Path.GetRelativePath(RootSnapshot, full).Replace('\\', '/');
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug($"Search filter could not resolve a relative path for '{filePath}'.", ex);
            }
        }

        return Path.GetFileName(filePath);
    }

    private static string NormalizeFilterPattern(string pattern) => pattern.Trim().Replace('\\', '/');

    private static bool MatchesDirectoryPath(string pattern, string ruleRoot, string directoryPath, string name, bool anchored)
    {
        try
        {
            if (!FileSystemPaths.IsPrefixOf(directoryPath, ruleRoot))
                return false;
            if (!anchored && !pattern.Contains('/') && !pattern.Contains('\\'))
                return MatchesFileName(pattern, name);

            var relative = Path.GetRelativePath(ruleRoot, directoryPath).Replace('\\', '/');
            return relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal) && MatchesGlob(pattern, relative);
        }
        catch { return false; }
    }

    private static bool MatchesFilePath(string pattern, string ruleRoot, string fullPath, bool anchored)
    {
        try
        {
            if (!FileSystemPaths.IsPrefixOf(fullPath, ruleRoot))
                return false;
            if (!anchored && !pattern.Contains('/') && !pattern.Contains('\\'))
                return MatchesFileName(pattern, Path.GetFileName(fullPath));

            var relative = Path.GetRelativePath(ruleRoot, fullPath)
                .Replace('\\', '/');
            return MatchesGlob(pattern, relative);
        }
        catch { return false; }
    }

    private static bool MatchesFileName(string pattern, string name) =>
        MatchesGlob(pattern, name);

    internal static bool MatchesGlob(string pattern, string value)
    {
        if (pattern == "*") return true;
        if (!pattern.Contains('*') && !pattern.Contains('?'))
            return string.Equals(pattern, value, StringComparison.OrdinalIgnoreCase);

        return GlobMatch(pattern.AsSpan(), value.AsSpan());
    }

    private static bool GlobMatch(ReadOnlySpan<char> pattern, ReadOnlySpan<char> value)
    {
        var pi = 0;
        var vi = 0;
        var starPi = -1;
        var starVi = -1;

        while (vi < value.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToUpperInvariant(pattern[pi]) == char.ToUpperInvariant(value[vi])))
            {
                pi++;
                vi++;
            }
            else if (pi < pattern.Length && pattern[pi] == '*')
            {
                starPi = pi++;
                starVi = vi;
            }
            else if (starPi >= 0)
            {
                pi = starPi + 1;
                vi = ++starVi;
            }
            else
            {
                return false;
            }
        }

        while (pi < pattern.Length && pattern[pi] == '*') pi++;
        return pi == pattern.Length;
    }

    private static bool IsHiddenOnDisk(string path)
    {
        var name = Path.GetFileName(path);
        if (!string.IsNullOrEmpty(name) && name[0] == '.') return true;
        try
        {
            var attributes = File.GetAttributes(path);
            return attributes.HasFlag(FileAttributes.Hidden) || attributes.HasFlag(FileAttributes.System);
        }
        catch
        {
            return false;
        }
    }
}

internal static class FuzzyMatch
{
    public static (int Score, IReadOnlyList<int> Indices) Match(string query, string value, bool matchCase = false)
    {
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(value))
            return (-1, Array.Empty<int>());

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        var exactIndex = value.IndexOf(query, comparison);
        if (exactIndex >= 0)
        {
            var exactIndices = new List<int>(query.Length);
            for (var i = 0; i < query.Length; i++)
                exactIndices.Add(exactIndex + i);

            var exactScore = 1000 + (exactIndex == 0 ? 200 : 0);
            if (string.Compare(query, 0, value, exactIndex, query.Length, comparison) == 0
                && value.Length == query.Length)
                exactScore += 100;

            return (exactScore, exactIndices);
        }

        var qi = 0;
        var vi = 0;
        var fuzzyIndices = new List<int>(query.Length);
        var fuzzyScore = 0;
        var lastMatchVi = -1;
        var consecutiveStreak = 0;

        while (qi < query.Length && vi < value.Length)
        {
            if (matchCase
                    ? query[qi] == value[vi]
                    : char.ToUpperInvariant(query[qi]) == char.ToUpperInvariant(value[vi]))
            {
                fuzzyIndices.Add(vi);

                if (lastMatchVi == vi - 1)
                {
                    consecutiveStreak++;
                    fuzzyScore += consecutiveStreak * 15;
                }
                else
                {
                    consecutiveStreak = 0;
                }

                if (vi == 0)
                {
                    fuzzyScore += 150;
                }
                else
                {
                    var prev = value[vi - 1];
                    if (prev is '_' or '-' or '.' or '/' or '\\')
                        fuzzyScore += 100;
                    else if (char.IsUpper(value[vi]) && char.IsLower(prev))
                        fuzzyScore += 80;
                }

                if (query[qi] == value[vi])
                    fuzzyScore += 5;

                lastMatchVi = vi;
                qi++;
            }
            vi++;
        }

        if (qi < query.Length)
            return (-1, Array.Empty<int>());

        var span = fuzzyIndices[^1] - fuzzyIndices[0];
        fuzzyScore -= span * 2;
        fuzzyScore -= (value.Length - query.Length) * 3;

        return (fuzzyScore, fuzzyIndices);
    }
}

public sealed class SearchDisplayItem
{
    public bool IsGroupHeader { get; init; }

    public SearchFileGroup? Group { get; init; }

    public SearchResultItem? Result { get; init; }
}

public sealed class SearchFileGroup : INotifyPropertyChanged
{
    private bool _isExpanded;

    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public string Icon { get; init; } = string.Empty;
    public int MatchCount { get; init; }
    public string MatchCountText => MatchCount == 1 ? "1 match" : $"{MatchCount} matches";

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChevronGlyph));
        }
    }

    public string ChevronGlyph => IsExpanded ? "\u25BC" : "\u25B6";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class SearchResultItem
{
    public string Path { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public int LineNumber { get; init; }
    public string PreviewText { get; init; } = string.Empty;
    public string Icon { get; init; } = string.Empty;
    public bool HasPreview => !string.IsNullOrEmpty(PreviewText);
    public bool HasLineNumber => LineNumber > 0;
    public string LineLabel => LineNumber > 0 ? $"L{LineNumber}" : string.Empty;

    public IReadOnlyList<int> MatchedIndices { get; init; } = System.Array.Empty<int>();

    public IReadOnlyList<int> MatchedPreviewIndices { get; init; } = System.Array.Empty<int>();

    public int Score { get; init; }
}
