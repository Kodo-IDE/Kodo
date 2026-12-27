// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Kodo;

internal sealed class LspFileResolver
{
    private static readonly string[] CommonWorkspaceRootMarkers =
    [
        "*.sln", "*.slnx", "*.csproj", "*.fsproj", "*.vbproj",
        "package.json", "pnpm-workspace.yaml", "yarn.lock", "bun.lock", "bun.lockb",
        "tsconfig.json", "jsconfig.json", "deno.json", "deno.jsonc",
        "pyproject.toml", "setup.py", "setup.cfg", "Pipfile", "poetry.lock",
        "Cargo.toml", "go.mod", "go.work", "pom.xml", "build.gradle", "build.gradle.kts",
        "settings.gradle", "settings.gradle.kts", "composer.json", "Gemfile", "mix.exs",
        "CMakeLists.txt", "Makefile", "project.godot", ".git"
    ];

    private sealed class Caches
    {
        public readonly Dictionary<string, LoadedExtension?> ExtensionsByFileExtension = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, LspConfiguration?> ConfigurationsByFileExtension = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> WorkspaceRootByKey = new(FileSystemPaths.Comparer);
    }

    private Caches? _caches;

    public void Invalidate() => _caches = null;

    private Caches EnsureCaches() => _caches ??= new Caches();

    public LoadedExtension? ResolveExtensionByFileExtension(string ext, IReadOnlyList<LoadedExtension> loadedExtensions)
    {
        var cache = EnsureCaches();
        if (cache.ExtensionsByFileExtension.TryGetValue(ext, out var cached)) return cached;

        List<LoadedExtension>? candidates = null;
        foreach (var extension in loadedExtensions)
        {
            if (!extension.HasLsp) continue;
            candidates ??= new List<LoadedExtension>();
            candidates.Add(extension);
        }

        LoadedExtension? match = null;
        if (candidates is not null)
        {
            foreach (var candidate in candidates)
            {
                if (ExtensionDeclaresFileExtension(candidate, ext)) { match = candidate; break; }
            }
            match ??= candidates.FirstOrDefault(candidate =>
                !candidate.AllLspConfigurations.Any(configuration => configuration.FileExtensions.Length > 0) &&
                candidate.Extensions.Any(fe => fe.Equals(ext, StringComparison.OrdinalIgnoreCase)));
        }

        cache.ExtensionsByFileExtension[ext] = match;
        return match;
    }

    public static bool ExtensionDeclaresFileExtension(LoadedExtension extension, string ext)
    {
        if (extension.Lsps.Count > 0)
        {
            foreach (var configuration in extension.Lsps)
                foreach (var fileExtension in configuration.FileExtensions)
                    if (fileExtension.Equals(ext, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        if (extension.Lsp is { } single)
            foreach (var fileExtension in single.FileExtensions)
                if (fileExtension.Equals(ext, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public LspConfiguration? ResolveConfigurationForFile(
        string? filePath,
        Func<string?, LoadedExtension?> resolveExtension)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        var ext = resolveExtension(filePath);
        if (ext is null) return null;
        var cache = EnsureCaches();
        var fileExt = Path.GetExtension(filePath).ToLowerInvariant();
        if (cache.ConfigurationsByFileExtension.TryGetValue(fileExt, out var cached)) return cached;

        var configuration = ext.Lsp ?? ext.Lsps.FirstOrDefault();
        foreach (var candidate in ext.Lsps)
        {
            var matches = false;
            foreach (var fileExtension in candidate.FileExtensions)
            {
                if (!fileExtension.Equals(fileExt, StringComparison.OrdinalIgnoreCase)) continue;
                matches = true;
                break;
            }
            if (!matches) continue;
            configuration = candidate;
            break;
        }
        cache.ConfigurationsByFileExtension[fileExt] = configuration;
        return configuration;
    }

    public string GetWorkspaceRootForFile(
        string? filePath,
        string? currentFolderPath,
        Func<string?, LspConfiguration?> resolveConfiguration,
        Func<string?, LoadedExtension?> resolveExtension,
        Func<string, string, bool> isPathInsideDirectory)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            var cache = EnsureCaches();
            var directory = Path.GetDirectoryName(filePath);
            if (string.IsNullOrWhiteSpace(directory)) return ResolveWorkspaceRootByWalking(filePath, currentFolderPath, resolveConfiguration, resolveExtension, isPathInsideDirectory);
            var cacheKey = string.Concat(directory, "\u001F", Path.GetExtension(filePath).ToLowerInvariant(), "\u001F", currentFolderPath ?? string.Empty);
            if (cache.WorkspaceRootByKey.TryGetValue(cacheKey, out var cachedRoot))
                return cachedRoot;
            var resolved = ResolveWorkspaceRootByWalking(filePath, currentFolderPath, resolveConfiguration, resolveExtension, isPathInsideDirectory);
            cache.WorkspaceRootByKey[cacheKey] = resolved;
            return resolved;
        }
        if (!string.IsNullOrWhiteSpace(currentFolderPath) && Directory.Exists(currentFolderPath))
            return currentFolderPath;
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private static string ResolveWorkspaceRootByWalking(
        string filePath,
        string? currentFolderPath,
        Func<string?, LspConfiguration?> resolveConfiguration,
        Func<string?, LoadedExtension?> resolveExtension,
        Func<string, string, bool> isPathInsideDirectory)
    {
        var markers = GetWorkspaceRootMarkers(filePath, resolveConfiguration, resolveExtension);
        if (markers.Length > 0)
        {
            var dir = Path.GetDirectoryName(filePath);
            while (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                foreach (var m in markers)
                    if (HasWorkspaceRootMarker(dir, m))
                        return dir;
                var parent = Path.GetDirectoryName(dir);
                if (parent == dir) break;
                dir = parent;
            }
        }
        if (!string.IsNullOrWhiteSpace(currentFolderPath) && isPathInsideDirectory(filePath, currentFolderPath))
            return currentFolderPath;
        var fileDirectory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(fileDirectory) && Directory.Exists(fileDirectory))
            return fileDirectory;
        if (!string.IsNullOrWhiteSpace(currentFolderPath) && Directory.Exists(currentFolderPath))
            return currentFolderPath;
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private static string[] GetWorkspaceRootMarkers(
        string filePath,
        Func<string?, LspConfiguration?> resolveConfiguration,
        Func<string?, LoadedExtension?> resolveExtension)
    {
        var configuredMarkers = resolveConfiguration(filePath)?.RootMarkers
                                ?? resolveExtension(filePath)?.Lsp?.RootMarkers
                                ?? [];
        return configuredMarkers
            .Concat(CommonWorkspaceRootMarkers)
            .Where(marker => !string.IsNullOrWhiteSpace(marker))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool HasWorkspaceRootMarker(string directory, string marker)
    {
        var path = Path.Combine(directory, marker);
        if (File.Exists(path) || Directory.Exists(path)) return true;
        if (!marker.Contains('*') && !marker.Contains('?')) return false;

        try { return Directory.EnumerateFileSystemEntries(directory, marker, SearchOption.TopDirectoryOnly).Any(); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
