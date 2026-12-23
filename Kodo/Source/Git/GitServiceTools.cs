// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitSourceControl;

internal sealed partial class GitRepository
{
    public async Task<List<GitWorktree>> GetWorktreesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["worktree", "list", "--porcelain"], cancellationToken).ConfigureAwait(false);
        if (!result.Success) return [];
        return GitCommands.ParseWorktrees(result.Output);
    }

    public async Task<GitResult> WorktreeAddAsync(string path, string? branch, bool createBranch, string? startPoint, bool detach, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return Error("Enter a path for the new worktree.");
        var target = path.Trim();
        var args = new List<string> { "worktree", "add" };
        if (detach) args.Add("--detach");
        if (createBranch)
        {
            if (string.IsNullOrWhiteSpace(branch)) return Error("Enter a new branch name.");
            args.Add("-b");
            args.Add(branch.Trim());
            args.Add(target);
            if (!string.IsNullOrWhiteSpace(startPoint)) args.Add(startPoint.Trim());
        }
        else
        {
            args.Add(target);
            if (detach)
            {
                if (!string.IsNullOrWhiteSpace(startPoint)) args.Add(startPoint.Trim());
            }
            else if (!string.IsNullOrWhiteSpace(branch)) args.Add(branch.Trim());
        }
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public Task<GitResult> WorktreeRemoveAsync(string path, bool force, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult(Error("Choose a worktree first."));
        var args = new List<string> { "worktree", "remove" };
        if (force) args.Add("--force");
        args.Add("--");
        args.Add(path);
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> WorktreePruneAsync(CancellationToken cancellationToken = default)
        => RunAsync(["worktree", "prune", "-v"], cancellationToken);

    public Task<GitResult> WorktreeLockAsync(string path, bool unlock, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult(Error("Choose a worktree first."));
        return RunAsync(["worktree", unlock ? "unlock" : "lock", path], cancellationToken);
    }

    public async Task<List<GitSubmodule>> GetSubmodulesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["submodule", "status", "--recursive"], cancellationToken).ConfigureAwait(false);
        if (!result.Success) return [];
        return GitCommands.ParseSubmodules(result.Output);
    }

    public async Task<GitResult> SubmoduleUpdateAsync(string? path, bool initialize, bool recursive, bool force, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "submodule", "update" };
        if (initialize) args.Add("--init");
        if (recursive) args.Add("--recursive");
        if (force) args.Add("--force");
        if (!string.IsNullOrWhiteSpace(path)) { args.Add("--"); args.Add(path.Trim()); }
        return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<GitResult> SubmoduleSyncAsync(string? path, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "submodule", "sync", "--recursive" };
        if (!string.IsNullOrWhiteSpace(path)) { args.Add("--"); args.Add(path.Trim()); }
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> SubmoduleDeinitAsync(string path, bool force, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return Error("Choose a submodule first.");
        var args = new List<string> { "submodule", "deinit" };
        if (force) args.Add("--force");
        args.Add("--");
        args.Add(path.Trim());
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> SubmoduleAddAsync(string url, string path, bool recursive, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return Error("Enter the submodule URL.");
        if (string.IsNullOrWhiteSpace(path)) return Error("Enter the submodule path.");
        var args = new List<string> { "submodule", "add" };
        if (recursive) args.Add("--recursive");
        args.Add(url.Trim());
        args.Add(path.Trim());
        return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<string> GeneratePatchAsync(string revisionSpec, bool formatPatch, CancellationToken cancellationToken = default)
    {
        var spec = string.IsNullOrWhiteSpace(revisionSpec) ? "HEAD" : revisionSpec.Trim();
        var args = formatPatch
            ? (spec.Contains("..", StringComparison.Ordinal)
                ? new List<string> { "format-patch", "--stdout", spec }
                : new List<string> { "format-patch", "--stdout", "-1", spec })
            : new List<string> { "diff", "--no-ext-diff", "--no-color", spec };
        var result = await RunQueryAsync(args, cancellationToken, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (result.ExitCode is not 0 and not 1) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return result.Output;
    }

    public async Task<GitResult> CheckPatchFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return Error("The patch file does not exist.");
        return await RunQueryAsync(["apply", "--check", "--verbose", "--", path], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> ApplyPatchFileAsync(string path, bool cached, bool reverse, bool threeWay, bool am, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return Error("The patch file does not exist.");
        if (am)
        {
            var args = new List<string> { "am", "--3way" };
            args.Add(path);
            return await RunAsync(args, cancellationToken).ConfigureAwait(false);
        }
        var applyArgs = new List<string> { "apply" };
        if (cached) applyArgs.Add("--cached");
        if (reverse) applyArgs.Add("--reverse");
        if (threeWay) applyArgs.Add("--3way");
        applyArgs.Add("--whitespace=nowarn");
        applyArgs.Add("--");
        applyArgs.Add(path);
        return await RunAsync(applyArgs, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> CreateBundleAsync(string path, string? revisionRange, bool all, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return Error("Enter a bundle file path.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var args = new List<string> { "bundle", "create", Path.GetFullPath(path) };
        if (all) args.Add("--all");
        else if (!string.IsNullOrWhiteSpace(revisionRange)) args.Add(revisionRange.Trim());
        else args.Add("HEAD");
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> VerifyBundleAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return Error("The bundle file does not exist.");
        return await RunQueryAsync(["bundle", "verify", path], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> ListBundleHeadsAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return Error("The bundle file does not exist.");
        return await RunQueryAsync(["bundle", "list-heads", path], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> FetchBundleAsync(string bundlePath, string? reference, string? targetBranch, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(bundlePath)) return Error("The bundle file does not exist.");
        var args = new List<string> { "fetch" };
        args.Add(bundlePath);
        if (!string.IsNullOrWhiteSpace(reference))
        {
            var refName = reference!.Trim();
            var destination = string.IsNullOrWhiteSpace(targetBranch) ? refName : "refs/heads/" + targetBranch.Trim();
            args.Add(refName + ":" + destination);
        }
        return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<List<GitConfigEntry>> GetConfigAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["config", "--list", "--show-origin", "--show-scope", "-z"], cancellationToken).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return GitCommands.ParseConfig(result.Output);
    }

    public async Task<GitResult> SetConfigAsync(string scope, string key, string value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return Error("Enter a configuration key.");
        var args = new List<string> { "config" };
        switch (scope.ToLowerInvariant())
        {
            case "local": args.Add("--local"); break;
            case "global": args.Add("--global"); break;
            case "worktree": args.Add("--worktree"); break;
            case "system": args.Add("--system"); break;
            default: return Error("Choose local, global, worktree, or system scope.");
        }
        args.Add("--");
        args.Add(key.Trim());
        args.Add(value ?? string.Empty);
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> UnsetConfigAsync(string scope, string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return Error("Enter a configuration key.");
        var args = new List<string> { "config" };
        switch (scope.ToLowerInvariant())
        {
            case "local": args.Add("--local"); break;
            case "global": args.Add("--global"); break;
            case "worktree": args.Add("--worktree"); break;
            case "system": args.Add("--system"); break;
            default: return Error("Choose local, global, worktree, or system scope.");
        }
        args.Add("--unset-all");
        args.Add("--");
        args.Add(key.Trim());
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<GitHookInfo>> GetHooksAsync(CancellationToken cancellationToken = default)
    {
        var hooks = new List<GitHookInfo>();
        var hooksPath = await RunQueryAsync(["config", "--get", "core.hooksPath"], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        var directory = hooksPath.Success && hooksPath.Output.Trim().Length > 0
            ? hooksPath.Output.Trim()
            : Path.Combine(GitDirectory, "hooks");
        if (!Path.IsPathRooted(directory)) directory = Path.Combine(Root, directory);
        var scope = hooksPath.Success && hooksPath.Output.Trim().Length > 0 ? "core.hooksPath" : "repository hooks";
        if (!Directory.Exists(directory)) return hooks;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(file);
                if (name.EndsWith(".sample", StringComparison.OrdinalIgnoreCase)) continue;
                var executable = !OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
                hooks.Add(new GitHookInfo(name, file, OperatingSystem.IsWindows() || executable, scope));
            }
        }
        catch
        {
        }
        return hooks;
    }

    public async Task<string> GetSigningSummaryAsync(CancellationToken cancellationToken = default)
    {
        async Task<string> Value(string key)
        {
            var r = await RunQueryAsync(["config", "--get", key], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return r.Success ? r.Output.Trim() : string.Empty;
        }
        var signingKey = await Value("user.signingkey").ConfigureAwait(false);
        var commitSign = await Value("commit.gpgsign").ConfigureAwait(false);
        var tagSign = await Value("tag.gpgsign").ConfigureAwait(false);
        var gpgProgram = await Value("gpg.program").ConfigureAwait(false);
        var format = await Value("gpg.format").ConfigureAwait(false);
        var credential = await Value("credential.helper").ConfigureAwait(false);
        var hooksPath = await Value("core.hooksPath").ConfigureAwait(false);
        var lines = new List<string>
        {
            $"Commit signing: {(string.IsNullOrEmpty(commitSign) ? "not set" : commitSign)}",
            $"Tag signing: {(string.IsNullOrEmpty(tagSign) ? "not set" : tagSign)}",
            $"Signing key: {(string.IsNullOrEmpty(signingKey) ? "not set" : signingKey)}",
            $"GPG program: {(string.IsNullOrEmpty(gpgProgram) ? "git default" : gpgProgram)}",
            $"GPG format: {(string.IsNullOrEmpty(format) ? "openpgp" : format)}",
            $"Credential helper: {(string.IsNullOrEmpty(credential) ? "not set" : credential)}",
            $"Hooks path: {(string.IsNullOrEmpty(hooksPath) ? "default (.git/hooks)" : hooksPath)}"
        };
        return string.Join(Environment.NewLine, lines);
    }

    public async Task<string> RunDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        var version = await GetVersionAsync(cancellationToken).ConfigureAwait(false);
        var fsck = await RunQueryAsync(["fsck", "--full", "--no-progress"], cancellationToken, TimeSpan.FromMinutes(10)).ConfigureAwait(false);
        var count = await RunQueryAsync(["count-objects", "-vH"], cancellationToken).ConfigureAwait(false);
        var builder = new StringBuilder();
        builder.AppendLine(version);
        builder.AppendLine("Repository: " + Root);
        builder.AppendLine("Git directory: " + GitDirectory);
        builder.AppendLine();
        builder.AppendLine("Object storage:");
        builder.AppendLine(count.Success ? count.Output.TrimEnd() : "Unavailable");
        builder.AppendLine();
        builder.AppendLine("Integrity check (git fsck --full):");
        builder.AppendLine(fsck.Success ? (fsck.Output.Trim().Length == 0 ? "No problems reported." : fsck.Output.TrimEnd()) : (fsck.Error.Trim().Length == 0 ? fsck.Output.TrimEnd() : fsck.Error.TrimEnd()));
        builder.AppendLine($"Exit status: {fsck.ExitCode}");
        return builder.ToString();
    }

    public async Task<GitResult> RunGcAsync(bool aggressive, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "gc" };
        if (aggressive) args.Add("--aggressive");
        return await RunAsync(args, cancellationToken, timeout: TimeSpan.FromMinutes(15)).ConfigureAwait(false);
    }

    public async Task<GitResult> ArchiveAsync(string revision, string format, string outputPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputPath)) return Error("Enter an output file path.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var target = string.IsNullOrWhiteSpace(revision) ? "HEAD" : revision.Trim();
        return await RunAsync(["archive", "--format=" + format, "-o", outputPath, target], cancellationToken, timeout: TimeSpan.FromMinutes(5)).ConfigureAwait(false);
    }

    public async Task<string> DescribeAsync(string? revision, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "describe", "--tags", "--always", "--dirty" };
        if (!string.IsNullOrWhiteSpace(revision)) args.Add(revision.Trim());
        var result = await RunQueryAsync(args, cancellationToken).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return result.Output.Trim();
    }

    public async Task<string> BlameAsync(string path, string? revision, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "blame", "--date=short" };
        if (!string.IsNullOrWhiteSpace(revision)) args.Add(revision.Trim());
        args.Add("--");
        args.Add(path);
        var result = await RunQueryAsync(args, cancellationToken, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return result.Output;
    }

    public async Task<string> GrepAsync(string pattern, string? path, string? revision, bool ignoreCase, bool lineNumbers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(pattern)) throw new ArgumentException("Enter a search pattern.", nameof(pattern));
        var args = new List<string> { "grep" };
        if (ignoreCase) args.Add("--ignore-case");
        args.Add(lineNumbers ? "-n" : "--no-line-number");
        if (!string.IsNullOrWhiteSpace(revision)) args.Add(revision.Trim());
        args.Add("-e");
        args.Add(pattern);
        if (!string.IsNullOrWhiteSpace(path))
        {
            args.Add("--");
            args.Add(path);
        }
        var result = await RunQueryAsync(args, cancellationToken, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        if (result.ExitCode is 0 or 1) return result.Output;
        throw new GitCommandException(GitErrorClassifier.Classify(result));
    }

    public async Task<List<string>> GetSparseCheckoutAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["sparse-checkout", "list"], cancellationToken).ConfigureAwait(false);
        if (!result.Success) return [];
        return result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
    }

    public Task<GitResult> SparseCheckoutSetAsync(IReadOnlyList<string> patterns, bool cone, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "sparse-checkout", "set" };
        if (cone) args.Add("--cone");
        if (patterns.Count > 0)
        {
            args.Add("--");
            args.AddRange(patterns);
        }
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> SparseCheckoutDisableAsync(CancellationToken cancellationToken = default)
        => RunAsync(["sparse-checkout", "disable"], cancellationToken);

    public Task<GitResult> SparseCheckoutInitAsync(bool cone, CancellationToken cancellationToken = default)
        => RunAsync(["sparse-checkout", "init", cone ? "--cone" : "--no-cone"], cancellationToken);

    public async Task<GitResult> ExecuteCommandAsync(string commandLine, CancellationToken cancellationToken = default)
    {
        GitCommandPlan plan;
        try
        {
            plan = GitCommandLine.BuildPlan(commandLine);
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
        return await RunAsync(plan.Arguments, cancellationToken, timeout: TimeSpan.FromMinutes(30)).ConfigureAwait(false);
    }

    public async Task<GitResult> ExecuteArgumentsAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
        => await RunAsync(arguments, cancellationToken, timeout: TimeSpan.FromMinutes(30)).ConfigureAwait(false);

    public async Task<string> GetIgnoreContentAsync(bool localExclude, CancellationToken cancellationToken = default)
    {
        var path = localExclude ? Path.Combine(GitDirectory, "info", "exclude") : Path.Combine(Root, ".gitignore");
        if (!File.Exists(path)) return string.Empty;
        return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> SaveIgnoreContentAsync(bool localExclude, string content, CancellationToken cancellationToken = default)
    {
        try
        {
            var path = localExclude ? Path.Combine(GitDirectory, "info", "exclude") : Path.Combine(Root, ".gitignore");
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            return Ok();
        }
        catch (Exception ex)
        {
            return Error($"Could not save the ignore file: {ex.Message}");
        }
    }

    public async Task<string> AddIgnorePatternAsync(string path, bool directory, bool localExclude, CancellationToken cancellationToken = default)
    {
        var normalized = path.Replace('\\', '/').TrimStart('/');
        var pattern = "/" + normalized.TrimEnd('/') + (directory ? "/" : string.Empty);
        var existing = await GetIgnoreContentAsync(localExclude, cancellationToken).ConfigureAwait(false);
        if (existing.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Any(line => string.Equals(line.Trim(), pattern, StringComparison.Ordinal)))
            return existing;
        var builder = new StringBuilder(existing);
        if (existing.Length > 0 && !existing.EndsWith('\n')) builder.Append('\n');
        builder.Append(pattern).Append('\n');
        var content = builder.ToString();
        await SaveIgnoreContentAsync(localExclude, content, cancellationToken).ConfigureAwait(false);
        return content;
    }

    public async Task<string> GetCommitSearchTextAsync(string revision, CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["show", "--no-color", "--no-patch", "--format=fuller", revision], cancellationToken).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return result.Output;
    }
}
