// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo.Atlas;

internal sealed record AtlasIndexOptions
{
    public int MaxDepth { get; init; } = 32;

    public int MaxFiles { get; init; } = 20000;
}

internal readonly record struct AtlasDirectoryEntry(string FullPath, string Name, bool IsDirectory);

internal sealed record AtlasDirectoryListing(
    string DirectoryPath,
    IReadOnlyList<AtlasDirectoryEntry> Entries,
    int SkippedDirectories,
    int SkippedFiles,
    bool Truncated);

internal sealed record AtlasIndexSummary(
    int Folders,
    int Files,
    int SkippedDirectories,
    int SkippedFiles,
    bool Truncated,
    TimeSpan Elapsed);

internal sealed record AtlasIndexOutcome(AtlasGraph Graph, AtlasIndexSummary Summary);

internal readonly record struct AtlasIndexProgress(int Folders, int Files, int DirectoriesProcessed, int DirectoriesQueued);

internal readonly record struct AtlasListingUpdate(int Added, int Removed);

internal static class AtlasProjectIndexer
{
    private const int MaximumDirectoryEntries = 20000;
    private const int ProgressReportIntervalMilliseconds = 40;

    public static Task<AtlasIndexOutcome> IndexAsync(
        string rootPath,
        SearchIgnoreRules rules,
        AtlasIndexOptions options,
        CancellationToken cancellationToken,
        IProgress<AtlasIndexProgress>? progress = null) =>
        Task.Run(() => BuildGraph(rootPath, rules, options, cancellationToken, progress), cancellationToken);

    public static AtlasIndexOutcome BuildGraph(
        string rootPath,
        SearchIgnoreRules rules,
        AtlasIndexOptions options,
        CancellationToken cancellationToken,
        IProgress<AtlasIndexProgress>? progress = null)
    {
        var clock = Stopwatch.StartNew();
        var graph = new AtlasGraph();
        var rootId = AtlasIds.Directory(rootPath);
        graph.UpsertNode(new AtlasNode(rootId, AtlasNodeKind.Folder, AtlasLabelFor(rootPath), rootPath, null));

        var pending = new Queue<(string Path, string Id, int Depth)>();
        pending.Enqueue((rootPath, rootId, 0));

        var skippedDirectories = 0;
        var skippedFiles = 0;
        var truncated = false;
        var directoriesProcessed = 0;
        var reportClock = Stopwatch.StartNew();

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directoryPath, parentId, depth) = pending.Dequeue();
            var listing = ReadDirectory(directoryPath, rules);
            skippedDirectories += listing.SkippedDirectories;
            skippedFiles += listing.SkippedFiles;
            truncated |= listing.Truncated;

            foreach (var entry in listing.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                {
                    if (depth + 1 > options.MaxDepth)
                    {
                        truncated = true;
                        continue;
                    }

                    var id = AtlasIds.Directory(entry.FullPath);
                    graph.UpsertNode(new AtlasNode(id, AtlasNodeKind.Folder, entry.Name, entry.FullPath, parentId, depth + 1));
                    pending.Enqueue((entry.FullPath, id, depth + 1));
                }
                else
                {
                    if (graph.FileCount >= options.MaxFiles)
                    {
                        truncated = true;
                        continue;
                    }

                    var id = AtlasIds.File(entry.FullPath);
                    graph.UpsertNode(new AtlasNode(id, AtlasNodeKind.File, entry.Name, entry.FullPath, parentId, depth + 1));
                }
            }

            directoriesProcessed++;
            if (progress is not null &&
                (pending.Count == 0 || reportClock.ElapsedMilliseconds >= ProgressReportIntervalMilliseconds))
            {
                reportClock.Restart();
                progress.Report(new AtlasIndexProgress(
                    graph.FolderCount,
                    graph.FileCount,
                    directoriesProcessed,
                    pending.Count));
            }
        }

        var summary = new AtlasIndexSummary(
            graph.FolderCount,
            graph.FileCount,
            skippedDirectories,
            skippedFiles,
            truncated,
            clock.Elapsed);
        return new AtlasIndexOutcome(graph, summary);
    }

    public static AtlasDirectoryListing ReadDirectory(string directoryPath, SearchIgnoreRules rules)
    {
        var entries = new List<AtlasDirectoryEntry>();
        var skippedDirectories = 0;
        var skippedFiles = 0;
        var truncated = false;

        try
        {
            foreach (var directory in Directory.GetDirectories(directoryPath))
            {
                if (IsLink(directory) || rules.ShouldSkipDirectory(directory))
                {
                    skippedDirectories++;
                    continue;
                }

                entries.Add(new AtlasDirectoryEntry(directory, Path.GetFileName(directory), true));
            }

            foreach (var file in Directory.GetFiles(directoryPath))
            {
                if (rules.ShouldSkipFile(file))
                {
                    skippedFiles++;
                    continue;
                }

                entries.Add(new AtlasDirectoryEntry(file, Path.GetFileName(file), false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        if (entries.Count > MaximumDirectoryEntries)
        {
            entries.RemoveRange(MaximumDirectoryEntries, entries.Count - MaximumDirectoryEntries);
            truncated = true;
        }

        entries.Sort(CompareEntries);
        return new AtlasDirectoryListing(directoryPath, entries, skippedDirectories, skippedFiles, truncated);
    }

    public static Task<IReadOnlyList<AtlasDirectoryListing>> ReadDirectoriesAsync(
        IEnumerable<string> directoryPaths,
        SearchIgnoreRules rules,
        CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<AtlasDirectoryListing>>(() =>
        {
            var listings = new List<AtlasDirectoryListing>();
            foreach (var directoryPath in directoryPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                listings.Add(Directory.Exists(directoryPath)
                    ? ReadDirectory(directoryPath, rules)
                    : new AtlasDirectoryListing(directoryPath, [], 0, 0, false));
            }

            return listings;
        }, cancellationToken);

    public static Task<IReadOnlyList<AtlasDirectoryListing>?> ReadSubtreesAsync(
        IEnumerable<string> seedDirectories,
        IReadOnlySet<string> knownDirectories,
        SearchIgnoreRules rules,
        AtlasIndexOptions options,
        int maximumDirectories,
        CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<AtlasDirectoryListing>?>(() =>
        {
            var listings = new List<AtlasDirectoryListing>();
            var pending = new Queue<string>();
            foreach (var seed in seedDirectories)
                pending.Enqueue(seed);

            var visited = new HashSet<string>(FileSystemPaths.Comparer);
            var files = 0;
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directoryPath = pending.Dequeue();
                if (!visited.Add(directoryPath)) continue;
                if (listings.Count >= maximumDirectories) return null;

                if (!Directory.Exists(directoryPath))
                {
                    listings.Add(new AtlasDirectoryListing(directoryPath, [], 0, 0, false));
                    continue;
                }

                var listing = ReadDirectory(directoryPath, rules);
                listings.Add(listing);
                foreach (var entry in listing.Entries)
                {
                    if (entry.IsDirectory)
                    {
                        if (!knownDirectories.Contains(entry.FullPath))
                            pending.Enqueue(entry.FullPath);
                        continue;
                    }

                    files++;
                    if (files >= options.MaxFiles) return null;
                }
            }

            return listings;
        }, cancellationToken);

    public static AtlasListingUpdate ApplyListing(
        AtlasGraph graph,
        AtlasDirectoryListing listing,
        string parentId,
        int childDepth)
    {
        var known = new Dictionary<string, AtlasNode>(FileSystemPaths.Comparer);
        foreach (var child in graph.GetChildren(parentId))
        {
            if (child.Kind is not (AtlasNodeKind.Folder or AtlasNodeKind.File)) continue;
            if (string.IsNullOrEmpty(child.FullPath)) continue;
            known[child.FullPath] = child;
        }

        var added = 0;
        var seen = new HashSet<string>(FileSystemPaths.Comparer);
        foreach (var entry in listing.Entries)
        {
            seen.Add(entry.FullPath);
            if (known.ContainsKey(entry.FullPath)) continue;

            var id = entry.IsDirectory ? AtlasIds.Directory(entry.FullPath) : AtlasIds.File(entry.FullPath);
            var kind = entry.IsDirectory ? AtlasNodeKind.Folder : AtlasNodeKind.File;
            graph.UpsertNode(new AtlasNode(id, kind, entry.Name, entry.FullPath, parentId, childDepth));
            added++;
        }

        var removed = 0;
        foreach (var pair in known)
        {
            if (seen.Contains(pair.Key)) continue;
            removed += graph.RemoveSubtree(pair.Value.Id);
        }

        return new AtlasListingUpdate(added, removed);
    }

    public static string AtlasLabelFor(string rootPath)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(rootPath));
        return string.IsNullOrEmpty(name) ? rootPath : name;
    }

    private static bool IsLink(string directoryPath)
    {
        try
        {
            return (File.GetAttributes(directoryPath) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static int CompareEntries(AtlasDirectoryEntry x, AtlasDirectoryEntry y)
    {
        if (x.IsDirectory != y.IsDirectory) return x.IsDirectory ? -1 : 1;
        var comparison = NaturalSortComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name);
        return comparison != 0 ? comparison : string.CompareOrdinal(x.FullPath, y.FullPath);
    }
}
