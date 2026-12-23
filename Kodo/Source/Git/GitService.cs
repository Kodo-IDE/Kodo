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

internal sealed class GitCommandException : Exception
{
    public GitCommandException(GitErrorInfo error) : base(error.Message) => Error = error;
    public GitErrorInfo Error { get; }
    public GitResult Result => Error.Result;
}

internal sealed partial class GitRepository
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromMinutes(10);

    public string Root { get; }
    public string GitDirectory { get; }
    public string GitVersion { get; private set; } = string.Empty;

    private GitRepository(string root, string gitDirectory)
    {
        Root = root;
        GitDirectory = gitDirectory;
    }

    internal static GitRepository FromRoot(string root, string? gitDirectory = null)
        => new(root, gitDirectory ?? Path.Combine(root, ".git"));

    public static async Task<GitRepository?> DiscoverAsync(string? path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string candidate;
        try
        {
            candidate = Path.GetFullPath(path);
            if (File.Exists(candidate)) candidate = Path.GetDirectoryName(candidate) ?? candidate;
            if (!Directory.Exists(candidate)) return null;
        }
        catch
        {
            return null;
        }

        var top = await GitProcess.RunAsync(candidate, ["rev-parse", "--show-toplevel"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        if (!top.Success)
        {
            var bare = await GitProcess.RunAsync(candidate, ["rev-parse", "--is-bare-repository"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            if (!bare.Success || !string.Equals(bare.Output.Trim(), "true", StringComparison.OrdinalIgnoreCase)) return null;
            var gitDirBare = await GitProcess.RunAsync(candidate, ["rev-parse", "--absolute-git-dir"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            if (!gitDirBare.Success) return null;
            var bareRoot = gitDirBare.Output.Trim();
            return new GitRepository(bareRoot, bareRoot);
        }
        var root = top.Output.Trim();
        if (root.Length == 0 || !Directory.Exists(root)) return null;
        var gitDirResult = await GitProcess.RunAsync(root, ["rev-parse", "--absolute-git-dir"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        var gitDirectory = gitDirResult.Success ? gitDirResult.Output.Trim() : Path.Combine(root, ".git");
        return new GitRepository(root, gitDirectory);
    }

    public Task<GitResult> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken = default, TimeSpan? timeout = null, string? standardInput = null, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var args = arguments as IReadOnlyList<string> ?? arguments.ToList();
        var effectiveTimeout = timeout ?? (IsNetworkCommand(args) ? NetworkTimeout : WriteTimeout);
        return GitProcess.RunAsync(Root, args, effectiveTimeout, cancellationToken, standardInput, environment);
    }

    public Task<GitResult> RunQueryAsync(IEnumerable<string> arguments, CancellationToken cancellationToken = default, TimeSpan? timeout = null, string? standardInput = null, IReadOnlyDictionary<string, string?>? environment = null)
        => RunAsync(arguments, cancellationToken, timeout ?? QueryTimeout, standardInput, environment);

    private static bool IsNetworkCommand(IReadOnlyList<string> arguments)
        => arguments.Count > 0 && arguments[0] is "fetch" or "pull" or "push" or "clone" or "ls-remote";

    private static async Task<GitResult> QueryOrThrow(GitRepository repository, IEnumerable<string> arguments, CancellationToken cancellationToken, TimeSpan? timeout = null, string? input = null, IReadOnlyDictionary<string, string?>? env = null)
    {
        var result = await repository.RunQueryAsync(arguments, cancellationToken, timeout, input, env).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return result;
    }

    public async Task<GitStatusSnapshot> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(GitCommands.StatusArgs, cancellationToken, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return GitStatusParser.Parse(result.Output);
    }

    public async Task<string> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["--version"], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        GitVersion = result.Output.Trim();
        return GitVersion;
    }

    public async Task<string> GetEnvironmentInfoAsync(CancellationToken cancellationToken = default)
    {
        var version = await GetVersionAsync(cancellationToken).ConfigureAwait(false);
        var lines = new List<string> { version, $"Repository: {Root}", $"Git directory: {GitDirectory}" };
        var prefix = await RunQueryAsync(["rev-parse", "--show-prefix"], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (prefix.Success) lines.Add($"Prefix: {prefix.Output.Trim()}");
        var bare = await RunQueryAsync(["rev-parse", "--is-bare-repository"], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (bare.Success) lines.Add($"Bare repository: {bare.Output.Trim()}");
        var branch = await RunQueryAsync(["symbolic-ref", "--quiet", "--short", "HEAD"], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        lines.Add($"Branch: {(branch.Success && branch.Output.Trim().Length > 0 ? branch.Output.Trim() : "detached or unborn")}");
        var execPath = await RunQueryAsync(["--exec-path"], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (execPath.Success) lines.Add($"Exec path: {execPath.Output.Trim()}");
        return string.Join(Environment.NewLine, lines);
    }

    public GitOperationState GetOperationState() => GitOperationState.Detect(GitDirectory);

    public async Task<List<GitBranch>> GetBranchesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(GitCommands.BranchList, cancellationToken).ConfigureAwait(false);
        if (!result.Success) return [];
        var branches = GitCommands.ParseBranches(result.Output);
        var status = await RunQueryAsync(GitCommands.StatusArgs, cancellationToken).ConfigureAwait(false);
        if (status.Success)
        {
            var snapshot = GitStatusParser.Parse(status.Output);
            if (!snapshot.IsDetached && !string.IsNullOrEmpty(snapshot.Branch))
            {
                for (var i = 0; i < branches.Count; i++)
                {
                    if (!branches[i].IsRemote && branches[i].Name == snapshot.Branch)
                        branches[i] = branches[i] with { IsCurrent = true };
                }
            }
        }
        return branches;
    }

    public async Task<string> GetCommitTemplateAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["config", "--get", "commit.template"], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (!result.Success) return string.Empty;
        var path = result.Output.Trim();
        if (path.Length == 0) return string.Empty;
        try
        {
            if (path.StartsWith("~/", StringComparison.Ordinal))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
            if (!Path.IsPathRooted(path)) path = Path.Combine(Root, path);
            return File.Exists(path) ? await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public async Task<GitResult> StageAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var list = paths.ToList();
        if (list.Count == 0) return Ok();
        return await RunAsync(["add", "--", .. list], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> UnstageAsync(IEnumerable<string> paths, bool hasHead, CancellationToken cancellationToken = default)
    {
        var list = paths.ToList();
        if (list.Count == 0) return Ok();
        var args = hasHead
            ? new List<string> { "restore", "--staged", "--" }.Concat(list)
            : new List<string> { "rm", "--cached", "--force", "--ignore-unmatch", "--" }.Concat(list);
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public Task<GitResult> StageAllAsync(CancellationToken cancellationToken = default)
        => RunAsync(["add", "--all"], cancellationToken);

    public async Task<GitResult> ResolveConflictAsync(string path, bool theirs, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return Error("Choose a conflicted file first.");
        var checkout = await RunAsync(["checkout", theirs ? "--theirs" : "--ours", "--", path], cancellationToken).ConfigureAwait(false);
        if (!checkout.Success) return checkout;
        return await RunAsync(["add", "--", path], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> UnstageAllAsync(bool hasHead, CancellationToken cancellationToken = default)
    {
        var args = hasHead
            ? new[] { "restore", "--staged", "--", "." }
            : new[] { "rm", "--cached", "--force", "--ignore-unmatch", "-r", "--", "." };
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> DiscardAsync(IEnumerable<string> paths, bool untracked, CancellationToken cancellationToken = default)
    {
        var list = paths.Distinct().ToList();
        if (list.Count == 0) return Ok();
        if (untracked)
            return await RunAsync(["clean", "-f", "--", .. list], cancellationToken).ConfigureAwait(false);
        return await RunAsync(["restore", "--worktree", "--", .. list], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> RestoreFromRevisionAsync(string revision, IEnumerable<string> paths, bool staged, CancellationToken cancellationToken = default)
    {
        var list = paths.ToList();
        if (list.Count == 0) return Ok();
        var args = new List<string> { "restore", "--source", revision };
        args.Add(staged ? "--staged" : "--worktree");
        args.Add("--");
        args.AddRange(list);
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public Task<GitResult> UntrackAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var list = paths.ToList();
        if (list.Count == 0) return Task.FromResult(Ok());
        return RunAsync(["rm", "--cached", "--force", "--ignore-unmatch", "-r", "--", .. list], cancellationToken);
    }

    public Task<GitResult> RemoveFilesAsync(IEnumerable<string> paths, bool force, CancellationToken cancellationToken = default)
    {
        var list = paths.ToList();
        if (list.Count == 0) return Task.FromResult(Ok());
        var args = new List<string> { "rm", "-r" };
        if (force) args.Add("-f");
        args.Add("--");
        args.AddRange(list);
        return RunAsync(args, cancellationToken);
    }

    public async Task<GitResult> CleanAsync(IEnumerable<string>? paths, bool includeIgnored, bool includeDirectories, bool dryRun, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "clean" };
        args.Add(dryRun ? "-n" : "-f");
        if (includeDirectories) args.Add("-d");
        if (includeIgnored) args.Add("-x");
        if (paths is not null)
        {
            var list = paths.ToList();
            if (list.Count > 0)
            {
                args.Add("--");
                args.AddRange(list);
            }
        }
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> GetDiffAsync(GitChange change, bool staged, CancellationToken cancellationToken = default, int context = 3, bool ignoreWhitespace = false)
    {
        var args = new List<string>();
        if (change.IsUntracked && !staged)
        {
            args.AddRange(["diff", "--no-index", "--no-ext-diff", "--no-color"]);
            if (context != 3) args.Add("--unified=" + context.ToString(CultureInfo.InvariantCulture));
            args.Add("--");
            args.Add(OperatingSystem.IsWindows() ? "NUL" : "/dev/null");
            args.Add(change.Path);
        }
        else
        {
            args.AddRange(["diff"]);
            if (staged) args.Add("--cached");
            args.AddRange(["--no-ext-diff", "--no-color"]);
            if (context != 3) args.Add("--unified=" + context.ToString(CultureInfo.InvariantCulture));
            if (ignoreWhitespace) args.Add("--ignore-all-space");
            args.Add("--");
            args.AddRange(change.Pathspecs);
        }
        var result = await RunQueryAsync(args, cancellationToken, QueryTimeout).ConfigureAwait(false);
        if (result.ExitCode is 0 or 1)
            return result.Output;
        throw new GitCommandException(GitErrorClassifier.Classify(result));
    }

    public async Task<GitFilePatch?> GetFilePatchAsync(GitChange change, bool staged, CancellationToken cancellationToken = default)
    {
        if (change.IsUntracked && !staged) return null;
        var args = new List<string> { "diff" };
        if (staged) args.Add("--cached");
        args.AddRange(["--no-ext-diff", "--no-color", "--unified=0", "--"]);
        args.AddRange(change.Pathspecs);
        var result = await RunQueryAsync(args, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode is not 0 and not 1) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return GitCommands.ParseFilePatch(result.Output);
    }

    public async Task<GitFilePatch?> GetWorktreePatchAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["diff", "--no-ext-diff", "--no-color", "--unified=0", "--", path], cancellationToken).ConfigureAwait(false);
        if (result.ExitCode is not 0 and not 1) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return GitCommands.ParseFilePatch(result.Output);
    }

    public async Task<GitResult> ApplyPatchTextAsync(string patch, bool cached, bool reverse, bool threeWay, bool checkOnly, bool unidiffZero = false, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(patch)) return Error("No patch content was selected.");
        var args = new List<string> { "apply" };
        if (cached) args.Add("--cached");
        if (reverse) args.Add("--reverse");
        if (threeWay) args.Add("--3way");
        if (checkOnly) args.Add("--check");
        if (unidiffZero)
        {
            args.Add("--unidiff-zero");
            args.Add("--recount");
        }
        args.Add("--whitespace=nowarn");
        args.Add("-");
        return await RunAsync(args, cancellationToken, standardInput: patch).ConfigureAwait(false);
    }

    public async Task<GitResult> StageHunksAsync(GitChange change, GitFilePatch patch, IReadOnlyList<GitHunk> hunks, CancellationToken cancellationToken = default)
    {
        if (hunks.Count == 0) return Error("Select at least one hunk.");
        return await ApplyPatchTextAsync(patch.BuildPatch(hunks), cached: true, reverse: false, threeWay: false, checkOnly: false, unidiffZero: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> UnstageHunksAsync(GitChange change, GitFilePatch patch, IReadOnlyList<GitHunk> hunks, CancellationToken cancellationToken = default)
    {
        if (hunks.Count == 0) return Error("Select at least one hunk.");
        return await ApplyPatchTextAsync(patch.BuildPatch(hunks), cached: true, reverse: true, threeWay: false, checkOnly: false, unidiffZero: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> DiscardHunksAsync(GitFilePatch patch, IReadOnlyList<GitHunk> hunks, CancellationToken cancellationToken = default)
    {
        if (hunks.Count == 0) return Error("Select at least one hunk.");
        return await ApplyPatchTextAsync(patch.BuildPatch(hunks), cached: false, reverse: true, threeWay: false, checkOnly: false, unidiffZero: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> CommitAsync(string message, GitCommitOptions options, CancellationToken cancellationToken = default)
    {
        var normalized = (message ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        var args = new List<string> { "commit" };
        if (options.Fixup is { Length: > 0 })
        {
            args.Add("--fixup=" + options.Fixup);
            if (options.Sign) args.Add("-S");
            var fixupResult = await RunAsync(args, cancellationToken).ConfigureAwait(false);
            return fixupResult;
        }
        if (options.Squash is { Length: > 0 })
        {
            args.Add("--squash=" + options.Squash);
            if (options.Sign) args.Add("-S");
            return await RunAsync(args, cancellationToken).ConfigureAwait(false);
        }
        if (options.AmendMessageOnly)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "kodo-git-index-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var tempIndex = Path.Combine(tempDir, "index");
            var env = new Dictionary<string, string?> { ["GIT_INDEX_FILE"] = tempIndex };
            try
            {
                var readTree = await RunQueryAsync(["read-tree", "HEAD"], cancellationToken, QueryTimeout, null, env).ConfigureAwait(false);
                if (!readTree.Success) return readTree;
                args.Add("--amend");
                if (string.IsNullOrWhiteSpace(normalized)) args.Add("--no-edit");
                else
                {
                    args.Add("-F");
                    args.Add("-");
                }
                if (options.Sign) args.Add("-S");
                if (options.AllowEmpty) args.Add("--allow-empty");
                return await RunAsync(args, cancellationToken, timeout: WriteTimeout, standardInput: string.IsNullOrWhiteSpace(normalized) ? null : normalized, environment: env).ConfigureAwait(false);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
        if (options.Amend)
        {
            args.Add("--amend");
            if (string.IsNullOrWhiteSpace(normalized)) args.Add("--no-edit");
            else
            {
                args.Add("-F");
                args.Add("-");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(normalized)) return Error("Enter a commit message first.");
            args.Add("-F");
            args.Add("-");
        }
        if (options.AllowEmpty) args.Add("--allow-empty");
        if (options.Sign) args.Add("-S");
        return await RunAsync(args, cancellationToken, timeout: WriteTimeout, standardInput: string.IsNullOrWhiteSpace(normalized) ? null : normalized).ConfigureAwait(false);
    }

    public async Task<string> GetLastCommitMessageAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(GitCommands.LastCommitMessage, cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        return result.Success ? result.Output.TrimEnd('\r', '\n') : string.Empty;
    }

    public async Task<List<string>> GetCommitParentsAsync(string revision, CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["rev-list", "--parents", "-n", "1", revision], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        var tokens = result.Output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Skip(1).ToList();
    }

    public Task<GitResult> RevertAsync(string commit, int? mainline, bool noCommit, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "revert" };
        if (mainline is { } parent) args.AddRange(["-m", parent.ToString(CultureInfo.InvariantCulture)]);
        if (noCommit) args.Add("--no-commit");
        args.Add(commit);
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> CherryPickAsync(IReadOnlyList<string> commits, bool noCommit, CancellationToken cancellationToken = default)
    {
        if (commits.Count == 0) return Task.FromResult(Error("Select at least one commit."));
        var args = new List<string> { "cherry-pick" };
        if (noCommit) args.Add("--no-commit");
        args.AddRange(commits);
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> ResetAsync(string commit, GitResetMode mode, CancellationToken cancellationToken = default)
    {
        var flag = mode switch { GitResetMode.Soft => "--soft", GitResetMode.Mixed => "--mixed", _ => "--hard" };
        return RunAsync(["reset", flag, commit], cancellationToken);
    }

    public Task<GitResult> MergeAsync(string branch, string mode, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "merge" };
        if (mode == "ff-only") args.Add("--ff-only");
        else if (mode == "no-ff") args.Add("--no-ff");
        else if (mode == "squash") args.Add("--squash");
        args.Add(branch);
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> RebaseAsync(string onto, CancellationToken cancellationToken = default)
        => RunAsync(["rebase", onto], cancellationToken);

    public async Task<GitResult> InteractiveRebaseAsync(string baseRevision, IReadOnlyList<GitRebasePlanItem> items, CancellationToken cancellationToken = default)
    {
        if (items.Count == 0) return Error("The rebase plan is empty.");
        var tempDir = Path.Combine(Path.GetTempPath(), "kodo-git-rebase-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var todo = new StringBuilder();
            var index = 0;
            foreach (var item in items)
            {
                var action = char.ToLowerInvariant(item.Action);
                var hash = item.Hash;
                if (action == 'd')
                {
                    todo.Append("drop ").Append(hash).Append('\n');
                    continue;
                }
                if (action == 'r')
                {
                    todo.Append("pick ").Append(hash).Append('\n');
                    if (!string.IsNullOrEmpty(item.NewMessage))
                    {
                        var messagePath = Path.Combine(tempDir, $"message-{index.ToString(CultureInfo.InvariantCulture)}.txt");
                        await File.WriteAllTextAsync(messagePath, item.NewMessage, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
                        todo.Append("exec git commit --amend -F ").Append(ShellQuote(ToGitPath(messagePath))).Append('\n');
                    }
                }
                else if (action == 'e')
                {
                    todo.Append("edit ").Append(hash).Append('\n');
                }
                else if (action == 's')
                {
                    todo.Append("squash ").Append(hash).Append('\n');
                }
                else if (action == 'f')
                {
                    todo.Append("fixup ").Append(hash).Append('\n');
                }
                else
                {
                    todo.Append("pick ").Append(hash).Append('\n');
                }
                index++;
            }
            var todoPath = Path.Combine(tempDir, "todo");
            await File.WriteAllTextAsync(todoPath, todo.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            var env = new Dictionary<string, string?>
            {
                ["GIT_SEQUENCE_EDITOR"] = "cp " + ShellQuote(ToGitPath(todoPath)),
                ["GIT_EDITOR"] = "true"
            };
            return await RunAsync(["rebase", "-i", baseRevision], cancellationToken, timeout: WriteTimeout, environment: env).ConfigureAwait(false);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public Task<GitResult> AutosquashRebaseAsync(string baseRevision, CancellationToken cancellationToken = default)
    {
        var env = new Dictionary<string, string?>
        {
            ["GIT_SEQUENCE_EDITOR"] = "true",
            ["GIT_EDITOR"] = "true"
        };
        return RunAsync(["rebase", "-i", "--autosquash", baseRevision], cancellationToken, timeout: WriteTimeout, environment: env);
    }

    public Task<GitResult> ContinueOperationAsync(GitOperationKind kind, CancellationToken cancellationToken = default)
    {
        var args = kind switch
        {
            GitOperationKind.Merge => new[] { "merge", "--continue" },
            GitOperationKind.Rebase => new[] { "rebase", "--continue" },
            GitOperationKind.CherryPick => new[] { "cherry-pick", "--continue" },
            GitOperationKind.Revert => new[] { "revert", "--continue" },
            _ => new[] { "status" }
        };
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> SkipOperationAsync(GitOperationKind kind, CancellationToken cancellationToken = default)
    {
        var args = kind switch
        {
            GitOperationKind.Rebase => new[] { "rebase", "--skip" },
            GitOperationKind.CherryPick => new[] { "cherry-pick", "--skip" },
            GitOperationKind.Revert => new[] { "revert", "--skip" },
            _ => null
        };
        return args is null ? Task.FromResult(Error("This operation cannot be skipped.")) : RunAsync(args, cancellationToken);
    }

    public Task<GitResult> AbortOperationAsync(GitOperationKind kind, CancellationToken cancellationToken = default)
    {
        var args = kind switch
        {
            GitOperationKind.Merge => new[] { "merge", "--abort" },
            GitOperationKind.Rebase => new[] { "rebase", "--abort" },
            GitOperationKind.CherryPick => new[] { "cherry-pick", "--abort" },
            GitOperationKind.Revert => new[] { "revert", "--abort" },
            GitOperationKind.Bisect => new[] { "bisect", "reset" },
            _ => null
        };
        return args is null ? Task.FromResult(Error("There is no operation to abort.")) : RunAsync(args, cancellationToken);
    }

    public async Task<GitResult> BranchCreateAsync(string name, string? startPoint, bool checkout, CancellationToken cancellationToken = default)
    {
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length == 0) return Error("Enter a branch name.");
        var start = string.IsNullOrWhiteSpace(startPoint) ? null : startPoint.Trim();
        if (checkout)
        {
            var args = new List<string> { "switch", "-c", clean };
            if (start is not null) args.Add(start);
            return await RunAsync(args, cancellationToken).ConfigureAwait(false);
        }
        var branchArgs = new List<string> { "branch", clean };
        if (start is not null) branchArgs.Add(start);
        return await RunAsync(branchArgs, cancellationToken).ConfigureAwait(false);
    }

    public Task<GitResult> BranchRenameAsync(string oldName, string newName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName)) return Task.FromResult(Error("Enter a branch name."));
        return RunAsync(["branch", "-m", oldName, newName.Trim()], cancellationToken);
    }

    public Task<GitResult> BranchDeleteAsync(string name, bool force, CancellationToken cancellationToken = default)
        => RunAsync(GitCommands.DeleteBranch(name, force), cancellationToken);

    public Task<GitResult> BranchSetUpstreamAsync(string branch, string upstream, CancellationToken cancellationToken = default)
        => RunAsync(["branch", "--set-upstream-to=" + upstream, branch], cancellationToken);

    public Task<GitResult> BranchUnsetUpstreamAsync(string branch, CancellationToken cancellationToken = default)
        => RunAsync(["branch", "--unset-upstream", branch], cancellationToken);

    public Task<GitResult> SwitchAsync(string name, bool detach = false, CancellationToken cancellationToken = default)
    {
        var args = detach ? new List<string> { "switch", "--detach", name } : new List<string> { "switch", name };
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> SwitchTrackAsync(string remoteBranch, CancellationToken cancellationToken = default)
        => RunAsync(["switch", "--track", remoteBranch], cancellationToken);

    public Task<GitResult> CheckoutDetachedAsync(string revision, CancellationToken cancellationToken = default)
        => RunAsync(["switch", "--detach", revision], cancellationToken);

    public async Task<string> GetRevisionDiffAsync(string from, string? to, CancellationToken cancellationToken = default, bool statOnly = false)
    {
        var args = new List<string> { "diff", "--no-ext-diff", "--no-color" };
        args.Add(statOnly ? "--stat" : "--patch");
        args.Add(from);
        if (!string.IsNullOrWhiteSpace(to)) args.Add(to);
        var result = await RunQueryAsync(args, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode is not 0 and not 1) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return result.Output;
    }

    public async Task<string> GetRangeSummaryAsync(string from, string to, CancellationToken cancellationToken = default)
    {
        var log = await RunQueryAsync(["log", "--no-color", "--left-right", "--cherry-pick", "--format=%m %h %an %ar %s", $"{from}...{to}"], cancellationToken).ConfigureAwait(false);
        var diff = await RunQueryAsync(["diff", "--stat", from, to], cancellationToken).ConfigureAwait(false);
        return (log.Success ? log.Output.TrimEnd() : string.Empty) + Environment.NewLine + Environment.NewLine + (diff.Success ? diff.Output.TrimEnd() : string.Empty);
    }

    public async Task<string> ShowFileAtRevisionAsync(string revision, string path, CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["show", $"{revision}:{path}"], cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            var untracked = await RunQueryAsync(["show", $"{revision}^3:{path}"], cancellationToken).ConfigureAwait(false);
            if (untracked.Success) return untracked.Output;
            throw new GitCommandException(GitErrorClassifier.Classify(result));
        }
        return result.Output;
    }

    public async Task<List<GitChangedFile>> GetChangedFilesAsync(string revision, CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["diff-tree", "--root", "--no-commit-id", "--name-status", "-r", "-M", "-z", revision], cancellationToken).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return GitCommands.ParseChangedFiles(result.Output);
    }

    public async Task<List<GitCommit>> GetLogAsync(GitHistoryQuery query, CancellationToken cancellationToken = default)
    {
        var revision = string.IsNullOrWhiteSpace(query.Revision) ? "HEAD" : query.Revision.Trim();
        if (!revision.Contains("..", StringComparison.Ordinal))
        {
            var hasHead = await RunQueryAsync(["rev-parse", "--verify", "--quiet", revision], cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (!hasHead.Success) return [];
        }
        var args = new List<string> { "log", "--no-color", "--format=" + GitCommands.LogFormat, "-n", Math.Clamp(query.Limit, 1, 1000).ToString(CultureInfo.InvariantCulture) };
        if (query.Skip > 0) args.Add("--skip=" + query.Skip.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(query.SearchText)) args.Add("--grep=" + query.SearchText);
        if (!string.IsNullOrWhiteSpace(query.Author)) args.Add("--author=" + query.Author);
        if (!string.IsNullOrWhiteSpace(query.Since)) args.Add("--since=" + query.Since);
        if (!string.IsNullOrWhiteSpace(query.Until)) args.Add("--until=" + query.Until);
        if (query.AllReferences) args.Add("--all");
        if (!string.IsNullOrWhiteSpace(query.Path) && query.Follow) args.Add("--follow");
        args.Add(revision);
        if (!string.IsNullOrWhiteSpace(query.Path))
        {
            args.Add("--");
            args.Add(query.Path);
        }
        var result = await RunQueryAsync(args, cancellationToken).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return GitCommands.ParseLog(result.Output);
    }

    public async Task<string> GetCommitPatchAsync(string revision, CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(GitCommands.ShowCommit(revision), cancellationToken).ConfigureAwait(false);
        if (!result.Success) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return result.Output;
    }

    private static GitResult Ok() => new(0, string.Empty, string.Empty);
    private static GitResult Error(string message) => new(1, string.Empty, message);

    private static string ToGitPath(string path) => path.Replace('\\', '/');

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
