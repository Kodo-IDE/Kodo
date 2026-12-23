// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitSourceControl;

internal sealed partial class GitRepository
{
    public async Task<List<GitStash>> GetStashesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(GitCommands.StashList, cancellationToken, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        if (!result.Success) return [];
        return GitCommands.ParseStashes(result.Output);
    }

    public async Task<GitResult> StashPushAsync(GitStashOptions options, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "stash", "push" };
        if (options.IncludeIgnored) args.Add("--all");
        else if (options.IncludeUntracked) args.Add("--include-untracked");
        if (options.KeepIndex) args.Add("--keep-index");
        if (options.StagedOnly) args.Add("--staged");
        if (!string.IsNullOrWhiteSpace(options.Message))
        {
            args.Add("-m");
            args.Add(options.Message.Trim());
        }
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public Task<GitResult> StashApplyAsync(string reference, bool restoreIndex, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "stash", "apply" };
        if (restoreIndex) args.Add("--index");
        if (!string.IsNullOrWhiteSpace(reference)) args.Add(reference);
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> StashPopAsync(string reference, bool restoreIndex, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "stash", "pop" };
        if (restoreIndex) args.Add("--index");
        if (!string.IsNullOrWhiteSpace(reference)) args.Add(reference);
        return RunAsync(args, cancellationToken);
    }

    public Task<GitResult> StashDropAsync(string reference, CancellationToken cancellationToken = default)
        => RunAsync(["stash", "drop", reference], cancellationToken);

    public Task<GitResult> StashClearAsync(CancellationToken cancellationToken = default)
        => RunAsync(["stash", "clear"], cancellationToken);

    public async Task<GitResult> StashBranchAsync(string branch, string reference, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(branch)) return Error("Enter a branch name.");
        var args = new List<string> { "stash", "branch", branch.Trim() };
        if (!string.IsNullOrWhiteSpace(reference)) args.Add(reference);
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<GitChangedFile>> GetStashFilesAsync(string reference, CancellationToken cancellationToken = default)
    {
        var files = new List<GitChangedFile>();
        var baseResult = await RunQueryAsync(["diff", "--name-status", "-z", "-M", reference + "^1", reference], cancellationToken).ConfigureAwait(false);
        if (baseResult.Success)
            files.AddRange(GitCommands.ParseChangedFiles(baseResult.Output));
        var parents = await RunQueryAsync(["rev-list", "--parents", "-n", "1", reference], cancellationToken).ConfigureAwait(false);
        if (parents.Success)
        {
            var count = parents.Output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - 1;
            if (count >= 3)
            {
                var untracked = await RunQueryAsync(["diff-tree", "--root", "--no-commit-id", "--name-status", "-r", "-z", reference + "^3"], cancellationToken).ConfigureAwait(false);
                if (untracked.Success)
                {
                    foreach (var file in GitCommands.ParseChangedFiles(untracked.Output))
                    {
                        if (!files.Any(existing => string.Equals(existing.Path, file.Path, StringComparison.Ordinal)))
                            files.Add(file with { Status = "A" });
                    }
                }
            }
        }
        return files;
    }

    public async Task<string> GetStashPatchAsync(string reference, bool includeUntracked, CancellationToken cancellationToken = default)
    {
        var tracked = await RunQueryAsync(["diff", "--no-ext-diff", "--no-color", reference + "^1", reference], cancellationToken).ConfigureAwait(false);
        var builder = new System.Text.StringBuilder();
        if (tracked.Success) builder.Append(tracked.Output);
        if (includeUntracked)
        {
            var parents = await RunQueryAsync(["rev-list", "--parents", "-n", "1", reference], cancellationToken).ConfigureAwait(false);
            var count = parents.Success ? parents.Output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - 1 : 0;
            if (count >= 3)
            {
                var untracked = await RunQueryAsync(["diff-tree", "--root", "--no-commit-id", "-p", "--no-color", reference + "^3"], cancellationToken).ConfigureAwait(false);
                if (untracked.Success) builder.Append(untracked.Output);
            }
        }
        return builder.ToString();
    }

    public async Task<string> CompareStashToWorktreeAsync(string reference, CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["diff", "--no-ext-diff", "--no-color", reference, "--"], cancellationToken).ConfigureAwait(false);
        if (result.ExitCode is not 0 and not 1) throw new GitCommandException(GitErrorClassifier.Classify(result));
        return result.Output;
    }

    public async Task<List<GitRemote>> GetRemotesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunQueryAsync(["remote", "-v"], cancellationToken, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (!result.Success) return [];
        return GitCommands.ParseRemotesVerbose(result.Output);
    }

    public async Task<GitResult> AddRemoteAsync(string name, string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return Error("Enter a remote name.");
        if (string.IsNullOrWhiteSpace(url)) return Error("Enter a remote URL.");
        return await RunAsync(["remote", "add", name.Trim(), url.Trim()], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> SetRemoteUrlAsync(string name, string url, bool push, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return Error("Enter a remote name.");
        if (string.IsNullOrWhiteSpace(url)) return Error("Enter a remote URL.");
        var args = new List<string> { "remote", "set-url" };
        if (push) args.Add("--push");
        args.Add(name.Trim());
        args.Add(url.Trim());
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> RenameRemoteAsync(string oldName, string newName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName)) return Error("Enter the old and new remote names.");
        return await RunAsync(["remote", "rename", oldName.Trim(), newName.Trim()], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> RemoveRemoteAsync(string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return Error("Enter a remote name.");
        return await RunAsync(["remote", "remove", name.Trim()], cancellationToken).ConfigureAwait(false);
    }

    public async Task<GitResult> FetchAsync(string? remote, bool prune, string? branch, bool tags, bool all, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "fetch" };
        if (all) args.Add("--all");
        if (prune) args.Add("--prune");
        if (tags) args.Add("--tags");
        if (!string.IsNullOrWhiteSpace(remote)) args.Add(remote.Trim());
        if (!string.IsNullOrWhiteSpace(branch)) args.Add(branch.Trim());
        if (!all && string.IsNullOrWhiteSpace(remote) && !tags) args.Add("--all");
        return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<GitResult> PullAsync(GitPullOptions options, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "pull" };
        if (options.FastForwardOnly) args.Add("--ff-only");
        else if (options.Rebase) args.Add("--rebase");
        if (!string.IsNullOrWhiteSpace(options.Remote)) args.Add(options.Remote.Trim());
        if (!string.IsNullOrWhiteSpace(options.Branch)) args.Add(options.Branch.Trim());
        return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<GitResult> PushAsync(GitPushOptions options, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "push" };
        if (options.ForceWithLease && options.Force) return Error("Choose force-with-lease or force, not both.");
        if (options.ForceWithLease) args.Add("--force-with-lease");
        else if (options.Force) args.Add("--force");
        if (options.SetUpstream) args.Add("--set-upstream");
        if (options.Tags) args.Add("--tags");
        if (!string.IsNullOrWhiteSpace(options.Remote)) args.Add(options.Remote.Trim());
        if (options.Delete)
        {
            if (string.IsNullOrWhiteSpace(options.Remote) || string.IsNullOrWhiteSpace(options.Branch))
                return Error("Choose a remote and a remote branch to delete.");
            args.Add("--delete");
            args.Add(options.Branch.Trim());
            return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
        }
        if (!string.IsNullOrWhiteSpace(options.Branch)) args.Add(options.Branch.Trim());
        return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<GitResult> PruneRemoteAsync(string? remote, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(remote))
            return await RunAsync(["fetch", "--all", "--prune"], cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
        return await RunAsync(["remote", "prune", remote.Trim()], cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<List<GitTag>> GetTagsAsync(CancellationToken cancellationToken = default)
    {
        var format = "%(refname:short)%09%(objecttype)%09%(objectname)%09%(*objectname)%09%(contents:subject)%09%(taggername)%09%(creatordate:iso8601)";
        var result = await RunQueryAsync(["for-each-ref", "--format=" + format, "refs/tags"], cancellationToken).ConfigureAwait(false);
        if (!result.Success) return [];
        return GitCommands.ParseTags(result.Output);
    }

    public async Task<GitResult> CreateTagAsync(string name, string message, bool annotated, bool signed, string? target, CancellationToken cancellationToken = default)
    {
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length == 0) return Error("Enter a tag name.");
        var normalized = (message ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        var args = new List<string> { "tag" };
        if (signed)
        {
            if (string.IsNullOrWhiteSpace(normalized)) return Error("Enter a message for the signed tag.");
            args.Add("-s");
            args.Add(clean);
            args.Add("-F");
            args.Add("-");
        }
        else if (annotated)
        {
            if (string.IsNullOrWhiteSpace(normalized)) return Error("Enter a message for the annotated tag.");
            args.Add("-a");
            args.Add(clean);
            args.Add("-F");
            args.Add("-");
        }
        else
        {
            args.Add(clean);
        }
        if (!string.IsNullOrWhiteSpace(target)) args.Add(target.Trim());
        return await RunAsync(args, cancellationToken, timeout: WriteTimeout, standardInput: signed || annotated ? normalized : null).ConfigureAwait(false);
    }

    public Task<GitResult> DeleteTagAsync(string name, CancellationToken cancellationToken = default)
        => RunAsync(["tag", "-d", "--", name], cancellationToken);

    public async Task<GitResult> RecreateAnnotatedTagAsync(string name, string message, string? target, bool signed, CancellationToken cancellationToken = default)
    {
        var clean = (name ?? string.Empty).Trim();
        if (clean.Length == 0) return Error("Choose a tag first.");
        var normalized = (message ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (string.IsNullOrWhiteSpace(normalized)) return Error("Enter a tag message.");
        var args = new List<string> { "tag", "-f", signed ? "-s" : "-a", clean, "-F", "-" };
        if (!string.IsNullOrWhiteSpace(target)) args.Add(target.Trim());
        return await RunAsync(args, cancellationToken, timeout: WriteTimeout, standardInput: normalized).ConfigureAwait(false);
    }

    public async Task<GitResult> PushTagAsync(string? remote, string? name, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "push" };
        if (!string.IsNullOrWhiteSpace(remote)) args.Add(remote.Trim());
        if (!string.IsNullOrWhiteSpace(name)) args.Add("refs/tags/" + name.Trim());
        else args.Add("--tags");
        return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<GitResult> FetchTagsAsync(string? remote, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "fetch" };
        if (!string.IsNullOrWhiteSpace(remote)) args.Add(remote.Trim());
        args.Add("--tags");
        return await RunAsync(args, cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<GitResult> DeleteRemoteTagAsync(string remote, string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(remote)) return Error("Choose a remote first.");
        if (string.IsNullOrWhiteSpace(name)) return Error("Choose a tag first.");
        return await RunAsync(["push", remote.Trim(), "--delete", "refs/tags/" + name.Trim()], cancellationToken, timeout: NetworkTimeout).ConfigureAwait(false);
    }

    public async Task<List<GitReflogEntry>> GetReflogAsync(int limit = 100, string? reference = null, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "reflog", "show", "--date=iso", "--format=%gd%x1f%H%x1f%h%x1f%gs%x1f%ci%x1f%an%x1e", "-n", Math.Clamp(limit, 1, 1000).ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrWhiteSpace(reference)) args.Add(reference!.Trim());
        var result = await RunQueryAsync(args, cancellationToken).ConfigureAwait(false);
        if (!result.Success) return [];
        return GitCommands.ParseReflog(result.Output);
    }

    public async Task<GitResult> RecoverBranchAsync(string branch, string oid, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(branch)) return Error("Enter a branch name.");
        if (string.IsNullOrWhiteSpace(oid)) return Error("Choose a commit or reflog entry.");
        var status = await RunQueryAsync(GitCommands.StatusArgs, cancellationToken).ConfigureAwait(false);
        var current = status.Success ? GitStatusParser.Parse(status.Output) : null;
        if (current is not null && !current.IsDetached && string.Equals(current.Branch, branch.Trim(), StringComparison.Ordinal))
            return await ResetAsync(oid, GitResetMode.Hard, cancellationToken).ConfigureAwait(false);
        return await RunAsync(["branch", "-f", branch.Trim(), oid.Trim()], cancellationToken).ConfigureAwait(false);
    }

    public Task<GitResult> CreateBranchAtAsync(string branch, string oid, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(branch)) return Task.FromResult(Error("Enter a branch name."));
        if (string.IsNullOrWhiteSpace(oid)) return Task.FromResult(Error("Choose a commit first."));
        return RunAsync(["branch", branch.Trim(), oid.Trim()], cancellationToken);
    }

    public async Task<GitResult> BisectStartAsync(string? badRevision, IReadOnlyList<string> goodRevisions, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "bisect", "start" };
        if (!string.IsNullOrWhiteSpace(badRevision))
        {
            args.Add(badRevision.Trim());
            foreach (var good in goodRevisions.Where(g => !string.IsNullOrWhiteSpace(g)))
                args.Add(good.Trim());
        }
        else if (goodRevisions.Any(g => !string.IsNullOrWhiteSpace(g)))
        {
            return Error("Enter a bad revision before the good revisions.");
        }
        return await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public Task<GitResult> BisectMarkAsync(string state, CancellationToken cancellationToken = default)
    {
        var action = state.ToLowerInvariant();
        if (action is not ("good" or "bad" or "skip")) return Task.FromResult(Error("Choose good, bad, or skip."));
        return RunAsync(["bisect", action], cancellationToken);
    }

    public Task<GitResult> BisectResetAsync(CancellationToken cancellationToken = default)
        => RunAsync(["bisect", "reset"], cancellationToken);

    public async Task<string> GetBisectInfoAsync(CancellationToken cancellationToken = default)
    {
        if (!GetOperationState().IsActive || GetOperationState().Kind != GitOperationKind.Bisect)
            return "No bisect session is active.";
        var log = await RunQueryAsync(["bisect", "log"], cancellationToken).ConfigureAwait(false);
        var head = await RunQueryAsync(["log", "-1", "--no-color", "--format=%H %s"], cancellationToken).ConfigureAwait(false);
        var steps = await RunQueryAsync(["rev-list", "--count", "HEAD"], cancellationToken).ConfigureAwait(false);
        var builder = new System.Text.StringBuilder();
        if (head.Success) builder.Append("Current revision: ").Append(head.Output.Trim()).Append(Environment.NewLine);
        if (steps.Success) builder.Append("Commits remaining: ").Append(steps.Output.Trim()).Append(Environment.NewLine);
        if (log.Success && log.Output.Trim().Length > 0) builder.Append(Environment.NewLine).Append(log.Output.Trim());
        return builder.ToString().Trim();
    }
}
