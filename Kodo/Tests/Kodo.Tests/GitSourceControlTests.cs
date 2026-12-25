// Licensed under the GNU GPL-v3.0
using GitSourceControl;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Kodo.Tests;

public sealed class GitWorkingTreeTests
{
    [Fact]
    public async Task Status_ParsesSpacesUnicodeAndLeadingDashPaths()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("base.txt", "base\n", "base");
        var names = new[] { "with space.txt", "caf\u00e9.txt", "#hash.txt", "-leading.txt", "quote'name.txt", "$dollar.txt" };
        foreach (var name in names) repo.Write(name, "content\n");
        var status = await repo.Repo.GetStatusAsync();
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), status.Changes.Where(c => c.IsUntracked).Select(c => c.Path).OrderBy(n => n, StringComparer.Ordinal));
        Assert.True((await repo.Repo.StageAsync(["-leading.txt"])).Success);
        status = await repo.Repo.GetStatusAsync();
        var leading = Assert.Single(status.Changes, c => c.Path == "-leading.txt");
        Assert.Equal('A', leading.IndexStatus);
        Assert.True(leading.IsStaged);
    }

    [Fact]
    public void StatusParser_ParsesRenameConflictAndNewlinePaths()
    {
        var output = string.Join('\0',
            "1 M. N... 100644 100644 100644 a b file with space.txt",
            "2 R. N... 100644 100644 100644 a b R100 new\nline.txt",
            "old\nline.txt",
            "u UU N... 100644 100644 100644 100644 a b c conflict.txt",
            "? untracked.txt");
        var snapshot = GitStatusParser.Parse(output);
        Assert.Contains(snapshot.Changes, c => c.Path == "file with space.txt" && c.IndexStatus == 'M');
        Assert.Contains(snapshot.Changes, c => c.Path == "new\nline.txt" && c.OriginalPath == "old\nline.txt" && c.IsRenameOrCopy);
        Assert.Contains(snapshot.Changes, c => c.Path == "conflict.txt" && c.IsConflicted);
        Assert.Contains(snapshot.Changes, c => c.Path == "untracked.txt" && c.IsUntracked);
    }

    [Fact]
    public async Task PartialStaging_StagesUnstagesAndDiscardsSingleHunks()
    {
        using var repo = await GitTestRepo.CreateAsync();
        var original = string.Join('\n', Enumerable.Range(1, 20).Select(i => $"line {i}")) + "\n";
        await repo.CommitFileAsync("file.txt", original, "base");
        var changed = original.Replace("line 2\n", "line 2 changed\n").Replace("line 18\n", "line 18 changed\n");
        repo.Write("file.txt", changed);
        var status = await repo.Repo.GetStatusAsync();
        var change = Assert.Single(status.Changes, c => c.Path == "file.txt");
        var patch = await repo.Repo.GetWorktreePatchAsync("file.txt");
        Assert.NotNull(patch);
        Assert.Equal(2, patch!.Hunks.Count);
        var stageFirst = await repo.Repo.StageHunksAsync(change, patch, [patch.Hunks[0]]);
        Assert.True(stageFirst.Success, stageFirst.Error);
        var staged = (await repo.GitOk("diff", "--cached")).Output;
        var unstaged = (await repo.GitOk("diff")).Output;
        Assert.Contains("line 2 changed", staged);
        Assert.DoesNotContain("line 18 changed", staged);
        Assert.Contains("line 18 changed", unstaged);
        Assert.DoesNotContain("line 2 changed", unstaged);
        status = await repo.Repo.GetStatusAsync();
        change = Assert.Single(status.Changes, c => c.Path == "file.txt");
        Assert.True(change.IsStaged);
        Assert.True(change.IsUnstaged);
        var stagedPatch = await repo.Repo.GetFilePatchAsync(change, true);
        Assert.NotNull(stagedPatch);
        Assert.Single(stagedPatch!.Hunks);
        var unstage = await repo.Repo.UnstageHunksAsync(change, stagedPatch, [stagedPatch.Hunks[0]]);
        Assert.True(unstage.Success, unstage.Error);
        Assert.DoesNotContain("line 2 changed", (await repo.GitOk("diff", "--cached")).Output);
        Assert.Contains("line 2 changed", (await repo.GitOk("diff")).Output);
        var worktreePatch = await repo.Repo.GetWorktreePatchAsync("file.txt");
        Assert.NotNull(worktreePatch);
        var targetHunk = worktreePatch!.Hunks.First(h => h.Content.Contains("line 18 changed", StringComparison.Ordinal));
        Assert.True((await repo.Repo.DiscardHunksAsync(worktreePatch, [targetHunk])).Success);
        Assert.Contains("line 2 changed", repo.Read("file.txt"));
        Assert.Contains("line 18\n", repo.Read("file.txt"));
        Assert.True((await repo.Repo.StageAsync(["file.txt"])).Success);
        Assert.True((await repo.Repo.UnstageAsync(["file.txt"], true)).Success);
        Assert.Empty((await repo.GitOk("diff", "--cached", "--name-only")).Output.Trim());
    }

    [Fact]
    public async Task Diffs_KeepStagedAndUnstagedStateSeparate()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        repo.Write("file.txt", "staged\n");
        await repo.Repo.StageAsync(["file.txt"]);
        repo.Write("file.txt", "unstaged\n");
        var change = Assert.Single((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "file.txt");
        Assert.Equal('M', change.IndexStatus);
        Assert.Equal('M', change.WorktreeStatus);
        var staged = await repo.Repo.GetDiffAsync(change, true);
        var unstaged = await repo.Repo.GetDiffAsync(change, false);
        Assert.Contains("-base", staged);
        Assert.Contains("+staged", staged);
        Assert.Contains("-staged", unstaged);
        Assert.Contains("+unstaged", unstaged);
        repo.Write("new.txt", "fresh\n");
        var untracked = Assert.Single((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "new.txt");
        var untrackedDiff = await repo.Repo.GetDiffAsync(untracked, false);
        Assert.Contains("+fresh", untrackedDiff);
    }

    [Fact]
    public async Task IgnorePattern_AddsToGitIgnoreAndLocalExclude()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("base.txt", "base\n", "base");
        repo.Write("secret.log", "secret\n");
        Assert.Single((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "secret.log");
        var content = await repo.Repo.AddIgnorePatternAsync("secret.log", false, false);
        Assert.Contains("/secret.log", content);
        Assert.DoesNotContain((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "secret.log");
        repo.Write("local.tmp", "tmp\n");
        await repo.Repo.AddIgnorePatternAsync("local.tmp", false, true);
        Assert.DoesNotContain((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "local.tmp");
        Assert.Contains("/local.tmp", await repo.Repo.GetIgnoreContentAsync(true));
    }

    [Fact]
    public async Task IndexLock_IsClassifiedAndRecoversAfterRemoval()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        repo.Write("file.txt", "changed\n");
        var lockPath = Path.Combine(repo.Root, ".git", "index.lock");
        File.WriteAllText(lockPath, "lock");
        var failed = await repo.Repo.StageAsync(["file.txt"]);
        Assert.False(failed.Success);
        Assert.Equal(GitErrorKind.Lock, GitErrorClassifier.Classify(failed).Kind);
        File.Delete(lockPath);
        Assert.True((await repo.Repo.StageAsync(["file.txt"])).Success);
        var change = Assert.Single((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "file.txt");
        Assert.True(change.IsStaged);
    }

    [Fact]
    public async Task ExternalModification_IsObservedAndConcurrentReadsSucceed()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        repo.Write("file.txt", "external\n");
        repo.Write("extra.txt", "extra\n");
        var reads = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => repo.Repo.GetStatusAsync()));
        foreach (var snapshot in reads)
        {
            Assert.Contains(snapshot.Changes, c => c.Path == "file.txt" && c.WorktreeStatus == 'M');
            Assert.Contains(snapshot.Changes, c => c.Path == "extra.txt" && c.IsUntracked);
        }
    }
}

public sealed class GitCommitAndHistoryTests
{
    [Fact]
    public async Task Commit_MultilineLiteralMessageMessageOnlyAmendAndEmptyCommit()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "v1\n", "initial");
        var initialHash = await repo.HeadHashAsync();
        repo.Write("file.txt", "v2\n");
        await repo.Repo.StageAsync(["file.txt"]);
        var message = "Subject with \"quotes\" and $(echo nope)\n\nBody line one\nBody line two";
        var commit = await repo.Repo.CommitAsync(message, new GitCommitOptions());
        Assert.True(commit.Success, commit.Error);
        Assert.Equal(message.Replace("\n", Environment.NewLine, StringComparison.Ordinal).Trim(), (await repo.GitOk("log", "-1", "--format=%B")).Output.Trim().Replace("\n", Environment.NewLine, StringComparison.Ordinal));
        var treeBefore = (await repo.GitOk("rev-parse", "HEAD^{tree}")).Output.Trim();
        repo.Write("file.txt", "v3\n");
        await repo.Repo.StageAsync(["file.txt"]);
        var amendMessage = await repo.Repo.CommitAsync("New subject\n\nNew body", new GitCommitOptions(Amend: true, AmendMessageOnly: true));
        Assert.True(amendMessage.Success, amendMessage.Error);
        Assert.Equal("New subject", await repo.HeadSubjectAsync());
        Assert.Equal(treeBefore, (await repo.GitOk("rev-parse", "HEAD^{tree}")).Output.Trim());
        Assert.Contains("file.txt", (await repo.GitOk("diff", "--cached", "--name-only")).Output);
        Assert.Equal("v2\n", (await repo.GitOk("show", "HEAD:file.txt")).Output.Replace("\r\n", "\n", StringComparison.Ordinal));
        var normalAmend = await repo.Repo.CommitAsync("Third subject", new GitCommitOptions(Amend: true));
        Assert.True(normalAmend.Success, normalAmend.Error);
        Assert.Equal("Third subject", await repo.HeadSubjectAsync());
        Assert.Equal("v3\n", (await repo.GitOk("show", "HEAD:file.txt")).Output.Replace("\r\n", "\n", StringComparison.Ordinal));
        var countBefore = int.Parse((await repo.GitOk("rev-list", "--count", "HEAD")).Output.Trim());
        var empty = await repo.Repo.CommitAsync("Empty marker", new GitCommitOptions(AllowEmpty: true));
        Assert.True(empty.Success, empty.Error);
        Assert.Equal("Empty marker", await repo.HeadSubjectAsync());
        Assert.Equal(countBefore + 1, int.Parse((await repo.GitOk("rev-list", "--count", "HEAD")).Output.Trim()));
        Assert.NotEqual(initialHash, await repo.HeadHashAsync());
    }

    [Fact]
    public async Task CommitTemplate_FixupAndAutosquash_RebaseIntoBaseCommit()
    {
        using var repo = await GitTestRepo.CreateAsync();
        var templatePath = Path.Combine(repo.Root, ".git", "message-template.txt");
        File.WriteAllText(templatePath, "Template subject\nTemplate body\n");
        await repo.GitOk("config", "commit.template", templatePath);
        Assert.Contains("Template subject", await repo.Repo.GetCommitTemplateAsync());
        var baseHash = await repo.CommitFileAsync("base.txt", "base\n", "base");
        var featureHash = await repo.CommitFileAsync("feature.txt", "v1\n", "feature one");
        repo.Write("feature.txt", "v2\n");
        await repo.Repo.StageAsync(["feature.txt"]);
        var fixup = await repo.Repo.CommitAsync(string.Empty, new GitCommitOptions(Fixup: featureHash));
        Assert.True(fixup.Success, fixup.Error);
        Assert.StartsWith("fixup!", await repo.HeadSubjectAsync());
        var autosquash = await repo.Repo.AutosquashRebaseAsync(baseHash);
        Assert.True(autosquash.Success, autosquash.Error);
        var subjects = (await repo.GitOk("log", "--reverse", "--format=%s", $"{baseHash}..HEAD")).Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["feature one"], subjects);
        Assert.Equal("v2\n", (await repo.GitOk("show", "HEAD:feature.txt")).Output.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Revert_ResetModes_AndRevertMergeMainline()
    {
        using var repo = await GitTestRepo.CreateAsync();
        var c1 = await repo.CommitFileAsync("file.txt", "one\n", "one");
        await repo.CommitFileAsync("file.txt", "two\n", "two");
        var c3 = await repo.CommitFileAsync("file.txt", "three\n", "three");
        var revert = await repo.Repo.RevertAsync(c3, null, false);
        Assert.True(revert.Success, revert.Error);
        Assert.Equal("two\n", repo.Read("file.txt"));
        Assert.StartsWith("Revert \"three\"", await repo.HeadSubjectAsync());
        var soft = await repo.Repo.ResetAsync(c1, GitResetMode.Soft);
        Assert.True(soft.Success, soft.Error);
        Assert.Equal(c1, await repo.HeadHashAsync());
        Assert.Equal("two\n", repo.Read("file.txt"));
        Assert.NotEmpty((await repo.GitOk("diff", "--cached", "--name-only")).Output.Trim());
        var mixed = await repo.Repo.ResetAsync(c1, GitResetMode.Mixed);
        Assert.True(mixed.Success, mixed.Error);
        Assert.Empty((await repo.GitOk("diff", "--cached", "--name-only")).Output.Trim());
        Assert.Equal("two\n", repo.Read("file.txt"));
        var hard = await repo.Repo.ResetAsync(c1, GitResetMode.Hard);
        Assert.True(hard.Success, hard.Error);
        Assert.Equal("one\n", repo.Read("file.txt"));
        Assert.Empty((await repo.Repo.GetStatusAsync()).Changes);
        await repo.GitOk("reset", "--hard", c3);
        var mergeBase = await repo.HeadHashAsync();
        await repo.GitOk("checkout", "-q", "-b", "side");
        var sideCommit = await repo.CommitFileAsync("side.txt", "side\n", "side change");
        await repo.GitOk("checkout", "-q", "main");
        var mainCommit = await repo.CommitFileAsync("main.txt", "main\n", "main change");
        var merge = await repo.Repo.MergeAsync("side", "no-ff");
        Assert.True(merge.Success, merge.Error);
        var mergeHash = await repo.HeadHashAsync();
        var missingMainline = await repo.Repo.RevertAsync(mergeHash, null, false);
        Assert.False(missingMainline.Success);
        var mergedRevert = await repo.Repo.RevertAsync(mergeHash, 1, false);
        Assert.True(mergedRevert.Success, mergedRevert.Error);
        Assert.False(repo.Exists("side.txt"));
        Assert.True(repo.Exists("main.txt"));
        Assert.NotEqual(mergeHash, await repo.HeadHashAsync());
        Assert.NotEqual(mergeBase, mainCommit);
        Assert.NotEqual(mainCommit, sideCommit);
    }

    [Fact]
    public async Task History_SupportsSearchAuthorPathFollowPagingAndComparison()
    {
        using var repo = await GitTestRepo.CreateAsync();
        var c1 = await repo.CommitFileAsync("a.txt", "a1\n", "alpha feature");
        await repo.GitOk("config", "user.name", "Bob");
        var c2 = await repo.CommitFileAsync("b.txt", "b1\n", "bugfix by bob");
        await repo.GitOk("config", "user.name", "Test User");
        await repo.Repo.StageAsync(["a.txt"]);
        repo.Write("a.txt", "a2\n");
        await repo.Repo.StageAsync(["a.txt"]);
        var c3Result = await repo.Repo.CommitAsync("feature again", new GitCommitOptions());
        Assert.True(c3Result.Success, c3Result.Error);
        var c3 = await repo.HeadHashAsync();
        await repo.GitOk("mv", "a.txt", "renamed.txt");
        await repo.GitOk("commit", "-m", "rename a");
        var featureLog = await repo.Repo.GetLogAsync(new GitHistoryQuery(SearchText: "feature"));
        Assert.Equal(["feature again", "alpha feature"], featureLog.Select(c => c.Subject));
        var bobLog = await repo.Repo.GetLogAsync(new GitHistoryQuery(Author: "Bob"));
        Assert.Equal("bugfix by bob", Assert.Single(bobLog).Subject);
        var paged = await repo.Repo.GetLogAsync(new GitHistoryQuery(Limit: 1, Skip: 1));
        Assert.Equal("feature again", Assert.Single(paged).Subject);
        var range = await repo.Repo.GetLogAsync(new GitHistoryQuery(Revision: $"{c1}..{c2}"));
        Assert.Equal("bugfix by bob", Assert.Single(range).Subject);
        var fileHistory = await repo.Repo.GetLogAsync(new GitHistoryQuery(Path: "renamed.txt", Follow: true));
        Assert.Contains(fileHistory, c => c.Subject == "alpha feature");
        Assert.Contains(fileHistory, c => c.Subject == "feature again");
        var changed = await repo.Repo.GetChangedFilesAsync(await repo.HeadHashAsync());
        var rename = Assert.Single(changed);
        Assert.True(rename.IsRenameOrCopy);
        Assert.Equal("renamed.txt", rename.Path);
        Assert.Equal("a.txt", rename.OriginalPath);
        var patch = await repo.Repo.GetCommitPatchAsync(c3);
        Assert.Contains("feature again", patch);
        Assert.Contains("+a2", patch);
        Assert.Equal("a1\n", (await repo.Repo.ShowFileAtRevisionAsync(c1, "a.txt")).Replace("\r\n", "\n", StringComparison.Ordinal));
        var summary = await repo.Repo.GetRangeSummaryAsync(c1, c3);
        Assert.Contains("feature again", summary);
        Assert.Contains("a.txt", summary);
        var diff = await repo.Repo.GetRevisionDiffAsync(c1, c3, statOnly: true);
        Assert.Contains("a.txt", diff);
        var environment = await repo.Repo.GetEnvironmentInfoAsync();
        Assert.Contains("git version", environment, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(repo.Root.Replace('\\', '/'), environment, StringComparison.OrdinalIgnoreCase);
        var search = await repo.Repo.GetCommitSearchTextAsync(c2);
        Assert.Contains("bugfix by bob", search);
        Assert.Contains("Bob", search);
    }
}

public sealed class GitBranchAndMergeTests
{
    [Fact]
    public async Task BranchCrud_SwitchingUpstreamAndDetachedHead()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        var create = await repo.Repo.BranchCreateAsync("feature", null, false);
        Assert.True(create.Success, create.Error);
        var branches = await repo.Repo.GetBranchesAsync();
        Assert.Contains(branches, b => b.Name == "feature" && !b.IsCurrent);
        Assert.True((await repo.Repo.SwitchAsync("feature")).Success);
        Assert.Equal("feature", (await repo.Repo.GetStatusAsync()).Branch);
        Assert.True((await repo.Repo.BranchRenameAsync("feature", "renamed")).Success);
        Assert.Equal("renamed", (await repo.Repo.GetStatusAsync()).Branch);
        Assert.True((await repo.Repo.BranchSetUpstreamAsync("renamed", "main")).Success);
        branches = await repo.Repo.GetBranchesAsync();
        Assert.Equal("main", Assert.Single(branches, b => b.Name == "renamed").Upstream);
        Assert.True((await repo.Repo.BranchUnsetUpstreamAsync("renamed")).Success);
        Assert.Null(Assert.Single((await repo.Repo.GetBranchesAsync()), b => b.Name == "renamed").Upstream);
        Assert.True((await repo.Repo.SwitchAsync("main")).Success);
        Assert.True((await repo.Repo.BranchDeleteAsync("renamed", false)).Success);
        Assert.DoesNotContain(await repo.Repo.GetBranchesAsync(), b => b.Name == "renamed");
        Assert.True((await repo.Repo.BranchCreateAsync("unmerged", null, true)).Success);
        await repo.CommitFileAsync("extra.txt", "extra\n", "unmerged work");
        await repo.Repo.SwitchAsync("main");
        var safeDelete = await repo.Repo.BranchDeleteAsync("unmerged", false);
        Assert.False(safeDelete.Success);
        var forceDelete = await repo.Repo.BranchDeleteAsync("unmerged", true);
        Assert.True(forceDelete.Success, forceDelete.Error);
        Assert.True((await repo.Repo.CheckoutDetachedAsync("main")).Success);
        var detached = await repo.Repo.GetStatusAsync();
        Assert.True(detached.IsDetached);
        Assert.True((await repo.Repo.SwitchAsync("main")).Success);
        Assert.False((await repo.Repo.GetStatusAsync()).IsDetached);
    }

    [Fact]
    public async Task Merge_ConflictResolveContinueAbortAndModes()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        await repo.Repo.BranchCreateAsync("side", null, true);
        await repo.CommitFileAsync("file.txt", "side\n", "side change");
        await repo.Repo.SwitchAsync("main");
        await repo.CommitFileAsync("file.txt", "main\n", "main change");
        var merge = await repo.Repo.MergeAsync("side", "default");
        Assert.False(merge.Success);
        var conflictState = repo.Repo.GetOperationState();
        Assert.Equal(GitOperationKind.Merge, conflictState.Kind);
        Assert.True(conflictState.CanContinue);
        var conflict = Assert.Single((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "file.txt");
        Assert.True(conflict.IsConflicted);
        var resolved = await repo.Repo.ResolveConflictAsync("file.txt", true);
        Assert.True(resolved.Success, resolved.Error);
        Assert.Equal("side\n", repo.Read("file.txt"));
        var resolvedChange = Assert.Single((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "file.txt");
        Assert.False(resolvedChange.IsConflicted);
        Assert.True(resolvedChange.IsStaged);
        var continued = await repo.Repo.ContinueOperationAsync(GitOperationKind.Merge);
        Assert.True(continued.Success, continued.Error);
        Assert.Equal(GitOperationKind.None, repo.Repo.GetOperationState().Kind);
        Assert.Contains("Merge branch 'side'", await repo.HeadSubjectAsync());
        Assert.Equal("side\n", repo.Read("file.txt"));
        Assert.True((await repo.Repo.BranchCreateAsync("abort-side", null, true)).Success);
        await repo.CommitFileAsync("file.txt", "abort-side\n", "abort branch conflict");
        await repo.Repo.SwitchAsync("main");
        await repo.CommitFileAsync("file.txt", "main again\n", "main second");
        var conflictMerge = await repo.Repo.MergeAsync("abort-side", "default");
        Assert.False(conflictMerge.Success);
        var abort = await repo.Repo.AbortOperationAsync(GitOperationKind.Merge);
        Assert.True(abort.Success, abort.Error);
        Assert.Equal(GitOperationKind.None, repo.Repo.GetOperationState().Kind);
        Assert.Equal("main again\n", repo.Read("file.txt"));
        Assert.True((await repo.Repo.BranchCreateAsync("ff", null, true)).Success);
        var ffCommit = await repo.CommitFileAsync("ff.txt", "ff\n", "ff work");
        await repo.Repo.SwitchAsync("main");
        var ff = await repo.Repo.MergeAsync("ff", "ff-only");
        Assert.True(ff.Success, ff.Error);
        Assert.Equal(ffCommit, await repo.HeadHashAsync());
        Assert.True((await repo.Repo.BranchCreateAsync("nff", null, true)).Success);
        await repo.CommitFileAsync("nff.txt", "nff\n", "nff work");
        await repo.Repo.SwitchAsync("main");
        var noff = await repo.Repo.MergeAsync("nff", "no-ff");
        Assert.True(noff.Success, noff.Error);
        var parents = (await repo.GitOk("rev-list", "--parents", "-n", "1", "HEAD")).Output.Trim().Split(' ');
        Assert.Equal(3, parents.Length);
        Assert.True((await repo.Repo.BranchCreateAsync("sq", null, true)).Success);
        await repo.CommitFileAsync("sq.txt", "sq\n", "sq work");
        await repo.Repo.SwitchAsync("main");
        var squash = await repo.Repo.MergeAsync("sq", "squash");
        Assert.True(squash.Success, squash.Error);
        Assert.Contains("sq.txt", (await repo.GitOk("diff", "--cached", "--name-only")).Output);
        Assert.NotEqual("sq work", await repo.HeadSubjectAsync());
    }

    [Fact]
    public async Task Rebase_ConflictContinueAndAbort_PreserveState()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        await repo.Repo.BranchCreateAsync("topic", null, true);
        var topicOriginal = await repo.CommitFileAsync("file.txt", "topic\n", "topic change");
        await repo.Repo.SwitchAsync("main");
        var mainHash = await repo.CommitFileAsync("file.txt", "main\n", "main change");
        await repo.Repo.SwitchAsync("topic");
        var rebase = await repo.Repo.RebaseAsync("main");
        Assert.False(rebase.Success);
        Assert.Equal(GitOperationKind.Rebase, repo.Repo.GetOperationState().Kind);
        repo.Write("file.txt", "resolved\n");
        await repo.Repo.StageAsync(["file.txt"]);
        var continued = await repo.Repo.ContinueOperationAsync(GitOperationKind.Rebase);
        Assert.True(continued.Success, continued.Error);
        Assert.Equal(GitOperationKind.None, repo.Repo.GetOperationState().Kind);
        Assert.Equal("topic change", await repo.HeadSubjectAsync());
        Assert.True((await repo.GitOk("merge-base", "--is-ancestor", mainHash, "HEAD")).Success);
        Assert.Contains("resolved", repo.Read("file.txt"));
        await repo.Repo.BranchCreateAsync("topic2", "main", true);
        await repo.CommitFileAsync("file.txt", "topic2\n", "topic2 change");
        await repo.Repo.SwitchAsync("main");
        await repo.CommitFileAsync("file.txt", "main2\n", "main2 change");
        await repo.Repo.SwitchAsync("topic2");
        var conflict = await repo.Repo.RebaseAsync("main");
        Assert.False(conflict.Success);
        var abort = await repo.Repo.AbortOperationAsync(GitOperationKind.Rebase);
        Assert.True(abort.Success, abort.Error);
        Assert.Equal(GitOperationKind.None, repo.Repo.GetOperationState().Kind);
        Assert.Equal("topic2 change", await repo.HeadSubjectAsync());
        Assert.NotEqual(topicOriginal, await repo.HeadHashAsync());
    }

    [Fact]
    public async Task InteractiveRebase_ReorderDropAndReword()
    {
        using var repo = await GitTestRepo.CreateAsync();
        var baseHash = await repo.CommitFileAsync("base.txt", "base\n", "base");
        var one = await repo.CommitFileAsync("a.txt", "1\n", "one");
        var two = await repo.CommitFileAsync("b.txt", "2\n", "two");
        var three = await repo.CommitFileAsync("c.txt", "3\n", "three");
        var plan = new List<GitRebasePlanItem>
        {
            new('p', three),
            new('d', two),
            new('r', one, "one reworded")
        };
        var result = await repo.Repo.InteractiveRebaseAsync(baseHash, plan);
        Assert.True(result.Success, result.Error + "\n" + result.Output);
        var subjects = (await repo.GitOk("log", "--reverse", "--format=%s", $"{baseHash}..HEAD")).Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["three", "one reworded"], subjects);
        Assert.False(repo.Exists("b.txt"));
        Assert.True(repo.Exists("a.txt"));
        Assert.True(repo.Exists("c.txt"));
    }

    [Fact]
    public async Task CherryPick_MultipleCommitsAndNoCommit()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("base.txt", "base\n", "base");
        await repo.Repo.BranchCreateAsync("source", null, true);
        var first = await repo.CommitFileAsync("first.txt", "first\n", "first change");
        var second = await repo.CommitFileAsync("second.txt", "second\n", "second change");
        await repo.Repo.SwitchAsync("main");
        var cherry = await repo.Repo.CherryPickAsync([first, second], false);
        Assert.True(cherry.Success, cherry.Error);
        Assert.True(repo.Exists("first.txt"));
        Assert.True(repo.Exists("second.txt"));
        Assert.Equal("first change", (await repo.GitOk("log", "-1", "--format=%s", "HEAD~1")).Output.Trim());
        Assert.Equal("second change", await repo.HeadSubjectAsync());
        await repo.Repo.BranchCreateAsync("source2", null, true);
        var third = await repo.CommitFileAsync("third.txt", "third\n", "third change");
        await repo.Repo.SwitchAsync("main");
        var noCommit = await repo.Repo.CherryPickAsync([third], true);
        Assert.True(noCommit.Success, noCommit.Error);
        Assert.Equal("second change", await repo.HeadSubjectAsync());
        Assert.Contains("third.txt", (await repo.GitOk("diff", "--cached", "--name-only")).Output);
    }
}

public sealed class GitStashManagementTests
{
    [Fact]
    public async Task Stash_FullLifecycle_IncludingUntrackedIgnoredInspectionDropAndBranch()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync(".gitignore", "ignored.log\n", "ignore");
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        repo.Write("file.txt", "staged\n");
        await repo.Repo.StageAsync(["file.txt"]);
        repo.Write("file.txt", "unstaged\n");
        repo.Write("untracked.txt", "new file\n");
        repo.Write("ignored.log", "ignored content\n");
        var push = await repo.Repo.StashPushAsync(new GitStashOptions(Message: "work in progress", IncludeUntracked: true));
        Assert.True(push.Success, push.Error);
        Assert.False(repo.Exists("untracked.txt"));
        Assert.True(repo.Exists("ignored.log"));
        Assert.Equal("base\n", repo.Read("file.txt"));
        var stashes = await repo.Repo.GetStashesAsync();
        var stash = Assert.Single(stashes);
        Assert.Contains("work in progress", stash.Message);
        Assert.Equal("main", stash.Branch);
        Assert.True(stash.HasUntracked);
        var files = await repo.Repo.GetStashFilesAsync(stash.Ref);
        Assert.Contains(files, f => f.Path == "file.txt");
        Assert.Contains(files, f => f.Path == "untracked.txt");
        var stashPatch = await repo.Repo.GetStashPatchAsync(stash.Ref, true);
        Assert.Contains("untracked.txt", stashPatch);
        Assert.Contains("+new file", stashPatch);
        Assert.Equal("new file\n", (await repo.Repo.ShowFileAtRevisionAsync(stash.Ref, "untracked.txt")).Replace("\r\n", "\n", StringComparison.Ordinal));
        var comparison = await repo.Repo.CompareStashToWorktreeAsync(stash.Ref);
        Assert.False(string.IsNullOrWhiteSpace(comparison));
        var apply = await repo.Repo.StashApplyAsync(stash.Ref, false);
        Assert.True(apply.Success, apply.Error);
        Assert.Equal("unstaged\n", repo.Read("file.txt"));
        Assert.True(repo.Exists("untracked.txt"));
        Assert.Single(await repo.Repo.GetStashesAsync());
        await repo.GitOk("reset", "--hard", "HEAD");
        await repo.Repo.CleanAsync(null, false, true, false);
        var pop = await repo.Repo.StashPopAsync(stash.Ref, false);
        Assert.True(pop.Success, pop.Error);
        Assert.Empty(await repo.Repo.GetStashesAsync());
        Assert.Equal("unstaged\n", repo.Read("file.txt"));
        Assert.True(repo.Exists("untracked.txt"));
        await repo.GitOk("reset", "--hard", "HEAD");
        await repo.Repo.CleanAsync(null, false, true, false);
        repo.Write("ignored.log", "ignored stash\n");
        var ignoredStash = await repo.Repo.StashPushAsync(new GitStashOptions(Message: "with ignored", IncludeIgnored: true));
        Assert.True(ignoredStash.Success, ignoredStash.Error);
        Assert.False(repo.Exists("ignored.log"));
        var ignoredList = await repo.Repo.GetStashesAsync();
        Assert.Contains("with ignored", Assert.Single(ignoredList).Message);
        Assert.True((await repo.Repo.StashPopAsync(ignoredList[0].Ref, false)).Success);
        Assert.Equal("ignored stash\n", repo.Read("ignored.log"));
        repo.Write("file.txt", "first stash\n");
        Assert.True((await repo.Repo.StashPushAsync(new GitStashOptions(Message: "first"))).Success);
        repo.Write("file.txt", "second stash\n");
        Assert.True((await repo.Repo.StashPushAsync(new GitStashOptions(Message: "second"))).Success);
        var two = await repo.Repo.GetStashesAsync();
        Assert.Equal(2, two.Count);
        var older = two.First(s => s.Message.Contains("first", StringComparison.Ordinal));
        Assert.True((await repo.Repo.StashDropAsync(older.Ref)).Success);
        Assert.Contains("second", Assert.Single(await repo.Repo.GetStashesAsync()).Message);
        Assert.True((await repo.Repo.StashClearAsync()).Success);
        Assert.Empty(await repo.Repo.GetStashesAsync());
        repo.Write("file.txt", "branch work\n");
        Assert.True((await repo.Repo.StashPushAsync(new GitStashOptions(Message: "branch work"))).Success);
        var stashRef = Assert.Single(await repo.Repo.GetStashesAsync()).Ref;
        var branch = await repo.Repo.StashBranchAsync("recovered", stashRef);
        Assert.True(branch.Success, branch.Error);
        Assert.Equal("recovered", (await repo.Repo.GetStatusAsync()).Branch);
        Assert.Equal("branch work\n", repo.Read("file.txt"));
        Assert.Empty(await repo.Repo.GetStashesAsync());
    }

    [Fact]
    public async Task Stash_KeepIndexStagedOnlyAndRestoreIndex()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "line1\nline2\n", "base");
        await repo.CommitFileAsync("other.txt", "other\n", "other");
        repo.Write("file.txt", "stage-line\nline2\n");
        await repo.Repo.StageAsync(["file.txt"]);
        repo.Write("file.txt", "stage-line\nwork-line\n");
        repo.Write("other.txt", "unstaged other\n");
        var keep = await repo.Repo.StashPushAsync(new GitStashOptions(Message: "keep index", KeepIndex: true));
        Assert.True(keep.Success, keep.Error);
        Assert.Contains("stage-line", (await repo.GitOk("diff", "--cached")).Output);
        Assert.Empty((await repo.GitOk("diff")).Output.Trim());
        Assert.Equal("other\n", repo.Read("other.txt"));
        var keepStash = Assert.Single(await repo.Repo.GetStashesAsync());
        Assert.Contains(await repo.Repo.GetStashFilesAsync(keepStash.Ref), f => f.Path == "other.txt");
        await repo.Repo.ResetAsync("HEAD", GitResetMode.Hard);
        Assert.Equal("line1\nline2\n", repo.Read("file.txt").Replace("\r\n", "\n", StringComparison.Ordinal));
        var restore = await repo.Repo.StashApplyAsync(keepStash.Ref, true);
        Assert.True(restore.Success, restore.Error);
        Assert.Contains("work-line", (await repo.GitOk("diff")).Output);
        Assert.Contains("stage-line", (await repo.GitOk("diff", "--cached")).Output);
        await repo.Repo.StashDropAsync(keepStash.Ref);
        await repo.Repo.ResetAsync("HEAD", GitResetMode.Hard);
        repo.Write("file.txt", "staged only\n");
        await repo.Repo.StageAsync(["file.txt"]);
        repo.Write("other.txt", "other unstaged\n");
        var stagedOnly = await repo.Repo.StashPushAsync(new GitStashOptions(Message: "staged only", StagedOnly: true));
        Assert.True(stagedOnly.Success, stagedOnly.Error);
        var stagedStash = Assert.Single(await repo.Repo.GetStashesAsync());
        Assert.Contains("staged only", stagedStash.Message);
        Assert.Equal("line1\nline2\n", repo.Read("file.txt").Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal("other unstaged\n", repo.Read("other.txt"));
        var files = await repo.Repo.GetStashFilesAsync(stagedStash.Ref);
        Assert.Contains(files, f => f.Path == "file.txt");
        Assert.DoesNotContain(files, f => f.Path == "other.txt");
    }

    [Fact]
    public async Task StashPop_OnConflict_PreservesStashAndReportsConflict()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        repo.Write("file.txt", "stashed\n");
        Assert.True((await repo.Repo.StashPushAsync(new GitStashOptions(Message: "conflicting stash"))).Success);
        repo.Write("file.txt", "local conflicting\n");
        await repo.Repo.StageAsync(["file.txt"]);
        Assert.True((await repo.Repo.CommitAsync("local conflicting change", new GitCommitOptions())).Success);
        var stash = Assert.Single(await repo.Repo.GetStashesAsync());
        var pop = await repo.Repo.StashPopAsync(stash.Ref, false);
        Assert.False(pop.Success);
        Assert.Equal(GitErrorKind.Conflict, GitErrorClassifier.Classify(pop).Kind);
        var remaining = Assert.Single(await repo.Repo.GetStashesAsync());
        Assert.Contains("conflicting stash", remaining.Message);
        Assert.Contains((await repo.Repo.GetStatusAsync()).Changes, c => c.Path == "file.txt" && c.IsConflicted);
    }
}

public sealed class GitRemoteTagAndRecoveryTests
{
    [Fact]
    public async Task Remotes_FetchPullPushRejectForceWithLeaseAndDelete()
    {
        using var remoteTemp = new TempDirectory();
        var bare = remoteTemp.Combine("remote.git");
        await GitProcess.RunAsync(remoteTemp.Path, ["init", "--bare", "-q", bare], TimeSpan.FromSeconds(30), CancellationToken.None);
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "v1\n", "initial");
        Assert.True((await repo.Repo.AddRemoteAsync("origin", bare)).Success);
        var remotes = await repo.Repo.GetRemotesAsync();
        Assert.Equal("origin", Assert.Single(remotes).Name);
        var push = await repo.Repo.PushAsync(new GitPushOptions(Remote: "origin", Branch: "main", SetUpstream: true));
        Assert.True(push.Success, push.Error);
        var status = await repo.Repo.GetStatusAsync();
        Assert.Equal("origin/main", status.Upstream);
        using var cloneTemp = new TempDirectory();
        var clonePath = cloneTemp.Combine("clone");
        var clone = await GitProcess.RunAsync(cloneTemp.Path, ["clone", "-q", "-b", "main", bare, clonePath], TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.True(clone.Success, clone.Error);
        await repo.GitOkAt(clonePath, "config", "user.name", "Other User");
        await repo.GitOkAt(clonePath, "config", "user.email", "other@example.com");
        await repo.GitOkAt(clonePath, "config", "core.autocrlf", "false");
        await repo.GitOkAt(clonePath, "config", "commit.gpgsign", "false");
        File.WriteAllText(Path.Combine(clonePath, "remote.txt"), "remote\n");
        await repo.GitOkAt(clonePath, "add", "remote.txt");
        await repo.GitOkAt(clonePath, "commit", "-m", "remote change");
        await repo.GitOkAt(clonePath, "push", "origin", "main");
        var fetch = await repo.Repo.FetchAsync("origin", true, null, false, false);
        Assert.True(fetch.Success, fetch.Error);
        status = await repo.Repo.GetStatusAsync();
        Assert.Equal(1, status.Behind);
        await repo.CommitFileAsync("local.txt", "local\n", "local change");
        var rejected = await repo.Repo.PushAsync(new GitPushOptions());
        Assert.False(rejected.Success);
        Assert.Equal(GitErrorKind.Rejected, GitErrorClassifier.Classify(rejected).Kind);
        var pull = await repo.Repo.PullAsync(new GitPullOptions(Rebase: true));
        Assert.True(pull.Success, pull.Error);
        Assert.True(repo.Exists("remote.txt"));
        status = await repo.Repo.GetStatusAsync();
        Assert.Equal(1, status.Ahead);
        Assert.Equal(0, status.Behind);
        Assert.True((await repo.Repo.PushAsync(new GitPushOptions())).Success);
        await repo.GitOkAt(clonePath, "pull", "--ff-only");
        await repo.CommitFileAsync("diverged.txt", "diverged\n", "local diverged");
        File.WriteAllText(Path.Combine(clonePath, "clone2.txt"), "clone2\n");
        await repo.GitOkAt(clonePath, "add", "clone2.txt");
        await repo.GitOkAt(clonePath, "commit", "-m", "clone second");
        await repo.GitOkAt(clonePath, "push", "origin", "main");
        var staleLease = await repo.Repo.PushAsync(new GitPushOptions(ForceWithLease: true));
        Assert.False(staleLease.Success);
        Assert.True((await repo.Repo.FetchAsync("origin", false, null, false, false)).Success);
        var lease = await repo.Repo.PushAsync(new GitPushOptions(ForceWithLease: true));
        Assert.True(lease.Success, lease.Error);
        Assert.True((await repo.Repo.BranchCreateAsync("remote-feature", null, true)).Success);
        await repo.CommitFileAsync("feature.txt", "feature\n", "feature");
        Assert.True((await repo.Repo.PushAsync(new GitPushOptions(Remote: "origin", Branch: "remote-feature", SetUpstream: true))).Success);
        var delete = await repo.Repo.PushAsync(new GitPushOptions(Remote: "origin", Branch: "remote-feature", Delete: true));
        Assert.True(delete.Success, delete.Error);
        Assert.True((await repo.Repo.FetchAsync("origin", true, null, false, false)).Success);
        Assert.DoesNotContain(await repo.Repo.GetBranchesAsync(), b => b.IsRemote && b.Name.Contains("remote-feature", StringComparison.Ordinal));
        Assert.True((await repo.Repo.RenameRemoteAsync("origin", "upstream")).Success);
        Assert.Equal("upstream", Assert.Single(await repo.Repo.GetRemotesAsync()).Name);
        Assert.True((await repo.Repo.SetRemoteUrlAsync("upstream", bare, false)).Success);
        Assert.True((await repo.Repo.RemoveRemoteAsync("upstream")).Success);
        Assert.Empty(await repo.Repo.GetRemotesAsync());
    }

    [Fact]
    public async Task Tags_CreateInspectRecreateCheckoutAndRemoteOperations()
    {
        using var remoteTemp = new TempDirectory();
        var bare = remoteTemp.Combine("remote.git");
        await GitProcess.RunAsync(remoteTemp.Path, ["init", "--bare", "-q", bare], TimeSpan.FromSeconds(30), CancellationToken.None);
        using var repo = await GitTestRepo.CreateAsync();
        var c1 = await repo.CommitFileAsync("file.txt", "v1\n", "initial");
        Assert.True((await repo.Repo.CreateTagAsync("v1", string.Empty, false, false, null)).Success);
        var emptyAnnotated = await repo.Repo.CreateTagAsync("bad", string.Empty, true, false, null);
        Assert.False(emptyAnnotated.Success);
        var annotated = await repo.Repo.CreateTagAsync("v2", "Release two\nrelease notes", true, false, c1);
        Assert.True(annotated.Success, annotated.Error);
        var tags = await repo.Repo.GetTagsAsync();
        var lightweight = Assert.Single(tags, t => t.Name == "v1");
        Assert.False(lightweight.IsAnnotated);
        Assert.Equal(c1, lightweight.Target);
        var v2 = Assert.Single(tags, t => t.Name == "v2");
        Assert.True(v2.IsAnnotated);
        Assert.Equal(c1, v2.CommitOid);
        Assert.Contains("Release two", v2.Message ?? string.Empty);
        var detail = await repo.Repo.GetLogAsync(new GitHistoryQuery(Revision: "v2"));
        Assert.Equal("initial", Assert.Single(detail).Subject);
        var recreate = await repo.Repo.RecreateAnnotatedTagAsync("v2", "New tag message", v2.Target, false);
        Assert.True(recreate.Success, recreate.Error);
        Assert.Contains("New tag message", Assert.Single(await repo.Repo.GetTagsAsync(), t => t.Name == "v2").Message ?? string.Empty);
        Assert.True((await repo.Repo.CheckoutDetachedAsync("v1")).Success);
        Assert.True((await repo.Repo.GetStatusAsync()).IsDetached);
        Assert.True((await repo.Repo.SwitchAsync("main")).Success);
        Assert.True((await repo.Repo.DeleteTagAsync("v1")).Success);
        Assert.DoesNotContain(await repo.Repo.GetTagsAsync(), t => t.Name == "v1");
        Assert.True((await repo.Repo.AddRemoteAsync("origin", bare)).Success);
        Assert.True((await repo.Repo.PushTagAsync("origin", "v2")).Success);
        var lsRemote = await repo.GitOk("ls-remote", "--tags", "origin");
        Assert.Contains("refs/tags/v2", lsRemote.Output);
        var deleteRemote = await repo.Repo.DeleteRemoteTagAsync("origin", "v2");
        Assert.True(deleteRemote.Success, deleteRemote.Error);
        lsRemote = await repo.GitOk("ls-remote", "--tags", "origin");
        Assert.DoesNotContain("refs/tags/v2", lsRemote.Output);
        Assert.True((await repo.Repo.FetchTagsAsync("origin")).Success);
        Assert.True((await repo.Repo.BranchCreateAsync("from-tag", "v2", false)).Success);
        Assert.Contains(await repo.Repo.GetBranchesAsync(), b => b.Name == "from-tag");
    }

    [Fact]
    public async Task Reflog_RecoversPreviousCommitAndBranch()
    {
        using var repo = await GitTestRepo.CreateAsync();
        var c1 = await repo.CommitFileAsync("file.txt", "one\n", "one");
        var c2 = await repo.CommitFileAsync("file.txt", "two\n", "two");
        Assert.True((await repo.Repo.ResetAsync(c1, GitResetMode.Hard)).Success);
        var reflog = await repo.Repo.GetReflogAsync();
        Assert.Contains(reflog, e => e.Hash == c2 && e.Selector.StartsWith("HEAD@", StringComparison.Ordinal));
        Assert.Contains(reflog, e => e.Hash == c1);
        var createBranch = await repo.Repo.RecoverBranchAsync("recovered", c2);
        Assert.True(createBranch.Success, createBranch.Error);
        Assert.Equal(c2, (await repo.GitOk("rev-parse", "recovered")).Output.Trim());
        var recoveredLog = await repo.Repo.GetLogAsync(new GitHistoryQuery(Revision: "recovered", Limit: 1));
        Assert.Equal("two", Assert.Single(recoveredLog).Subject);
        var resetBack = await repo.Repo.RecoverBranchAsync("main", c2);
        Assert.True(resetBack.Success, resetBack.Error);
        Assert.Equal(c2, await repo.HeadHashAsync());
        Assert.Equal("two\n", repo.Read("file.txt"));
    }

    [Fact]
    public async Task Bisect_StartMarkGoodBadSkipAndReset()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "1\n", "c1");
        await repo.CommitFileAsync("file.txt", "2\n", "c2");
        await repo.CommitFileAsync("file.txt", "3\n", "c3");
        await repo.CommitFileAsync("file.txt", "4\n", "c4");
        await repo.CommitFileAsync("file.txt", "5\n", "c5");
        var bad = await repo.CommitFileAsync("file.txt", "6\n", "c6");
        var originalBranch = (await repo.Repo.GetStatusAsync()).Branch;
        var start = await repo.Repo.BisectStartAsync(bad, ["HEAD~5"]);
        Assert.True(start.Success, start.Error);
        Assert.Equal(GitOperationKind.Bisect, repo.Repo.GetOperationState().Kind);
        var info = await repo.Repo.GetBisectInfoAsync();
        Assert.Contains("Current revision", info);
        var skip = await repo.Repo.BisectMarkAsync("skip");
        Assert.True(skip.Success, skip.Error);
        Assert.Equal(GitOperationKind.Bisect, repo.Repo.GetOperationState().Kind);
        var good = await repo.Repo.BisectMarkAsync("good");
        Assert.True(good.Success, good.Error);
        if (repo.Repo.GetOperationState().Kind == GitOperationKind.Bisect)
        {
            var badMark = await repo.Repo.BisectMarkAsync("bad");
            Assert.True(badMark.Success, badMark.Error);
        }
        var reset = await repo.Repo.BisectResetAsync();
        Assert.True(reset.Success, reset.Error);
        Assert.Equal(GitOperationKind.None, repo.Repo.GetOperationState().Kind);
        Assert.Equal(originalBranch, (await repo.Repo.GetStatusAsync()).Branch);
        Assert.Equal(bad, await repo.HeadHashAsync());
    }
}

public sealed class GitAdvancedFeatureTests
{
    [Fact]
    public async Task Worktrees_AddListLockRemoveForcePruneAndDetached()
    {
        using var temp = new TempDirectory();
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        var path = temp.Combine("worktree-one");
        var add = await repo.Repo.WorktreeAddAsync(path, "wt-one", true, "HEAD", false);
        Assert.True(add.Success, add.Error);
        var worktrees = await repo.Repo.GetWorktreesAsync();
        var created = Assert.Single(worktrees, w => string.Equals(Path.GetFullPath(w.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
        Assert.Equal("wt-one", created.Branch);
        Assert.True(File.Exists(Path.Combine(path, "file.txt")));
        Assert.True((await repo.Repo.WorktreeLockAsync(path, false)).Success);
        Assert.True(Assert.Single(await repo.Repo.GetWorktreesAsync(), w => string.Equals(Path.GetFullPath(w.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)).Locked);
        Assert.True((await repo.Repo.WorktreeLockAsync(path, true)).Success);
        File.WriteAllText(Path.Combine(path, "dirty.txt"), "dirty\n");
        var refused = await repo.Repo.WorktreeRemoveAsync(path, false);
        Assert.False(refused.Success);
        var forced = await repo.Repo.WorktreeRemoveAsync(path, true);
        Assert.True(forced.Success, forced.Error);
        Assert.DoesNotContain(await repo.Repo.GetWorktreesAsync(), w => string.Equals(Path.GetFullPath(w.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
        var detachedPath = temp.Combine("worktree-detached");
        var addDetached = await repo.Repo.WorktreeAddAsync(detachedPath, null, false, "HEAD", true);
        Assert.True(addDetached.Success, addDetached.Error);
        var detached = Assert.Single(await repo.Repo.GetWorktreesAsync(), w => string.Equals(Path.GetFullPath(w.Path), Path.GetFullPath(detachedPath), StringComparison.OrdinalIgnoreCase));
        Assert.True(detached.IsDetached);
        Directory.Delete(detachedPath, recursive: true);
        var prune = await repo.Repo.WorktreePruneAsync();
        Assert.True(prune.Success, prune.Error);
        Assert.DoesNotContain(await repo.Repo.GetWorktreesAsync(), w => string.Equals(Path.GetFullPath(w.Path), Path.GetFullPath(detachedPath), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Submodules_AddStatusDeinitUpdateSyncAndNestedChanges()
    {
        using var sub = await GitTestRepo.CreateAsync();
        await sub.CommitFileAsync("sub.txt", "sub v1\n", "sub initial");
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("base.txt", "base\n", "base");
        var previousAllow = Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL");
        Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file");
        GitResult add;
        try
        {
            add = await repo.Repo.SubmoduleAddAsync(sub.Root, "libs/sub", false);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", previousAllow);
        }
        Assert.True(add.Success, add.Error);
        await repo.GitOk("commit", "-m", "add submodule");
        var modules = await repo.Repo.GetSubmodulesAsync();
        var module = Assert.Single(modules);
        Assert.Equal("libs/sub", module.Path);
        Assert.True(module.IsInitialized);
        Assert.True(Directory.Exists(Path.Combine(repo.Root, "libs", "sub")));
        Assert.True((await repo.Repo.SubmoduleSyncAsync("libs/sub")).Success);
        Assert.True((await repo.Repo.SubmoduleDeinitAsync("libs/sub", true)).Success);
        module = Assert.Single(await repo.Repo.GetSubmodulesAsync());
        Assert.False(module.IsInitialized);
        var update = await repo.Repo.SubmoduleUpdateAsync("libs/sub", true, false, false);
        Assert.True(update.Success, update.Error);
        module = Assert.Single(await repo.Repo.GetSubmodulesAsync());
        Assert.True(module.IsInitialized);
        var modulePath = Path.Combine(repo.Root, "libs", "sub");
        await repo.GitOkAt(modulePath, "config", "user.name", "Sub User");
        await repo.GitOkAt(modulePath, "config", "user.email", "sub@example.com");
        await repo.GitOkAt(modulePath, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(modulePath, "sub.txt"), "sub v2\n");
        await repo.GitOkAt(modulePath, "add", "sub.txt");
        await repo.GitOkAt(modulePath, "commit", "-m", "sub update");
        module = Assert.Single(await repo.Repo.GetSubmodulesAsync());
        Assert.True(module.HasNewCommits);
        var status = await repo.Repo.GetStatusAsync();
        Assert.Contains(status.Changes, c => c.Path == "libs/sub" && c.IsSubmodule);
        var forceUpdate = await repo.Repo.SubmoduleUpdateAsync("libs/sub", false, false, true);
        Assert.True(forceUpdate.Success, forceUpdate.Error);
        module = Assert.Single(await repo.Repo.GetSubmodulesAsync());
        Assert.False(module.HasNewCommits);
    }

    [Fact]
    public async Task PatchAndBundle_ExportCheckApplyAndFetch()
    {
        using var temp = new TempDirectory();
        using var repo = await GitTestRepo.CreateAsync();
        var baseHash = await repo.CommitFileAsync("base.txt", "base\n", "base");
        var changeHash = await repo.CommitFileAsync("patch.txt", "patched\n", "add patched file");
        var export = await repo.Repo.GeneratePatchAsync(changeHash, true);
        Assert.Contains("Subject: [PATCH]", export);
        Assert.Contains("add patched file", export);
        var patchFile = temp.Combine("change.patch");
        File.WriteAllText(patchFile, export);
        Assert.True((await repo.Repo.ResetAsync(baseHash, GitResetMode.Hard)).Success);
        Assert.False(repo.Exists("patch.txt"));
        var check = await repo.Repo.CheckPatchFileAsync(patchFile);
        Assert.True(check.Success, check.Error);
        var apply = await repo.Repo.ApplyPatchFileAsync(patchFile, false, false, true, true);
        Assert.True(apply.Success, apply.Error);
        Assert.Equal("patched\n", repo.Read("patch.txt"));
        Assert.Equal("add patched file", await repo.HeadSubjectAsync());
        repo.Write("patch.txt", "uncommitted\n");
        var diffPatch = await repo.Repo.GeneratePatchAsync("HEAD", false);
        Assert.Contains("+uncommitted", diffPatch);
        var diffFile = temp.Combine("worktree.diff");
        File.WriteAllText(diffFile, diffPatch);
        await repo.GitOk("reset", "--hard", "HEAD");
        var diffCheck = await repo.Repo.CheckPatchFileAsync(diffFile);
        Assert.True(diffCheck.Success, diffCheck.Error);
        var diffApply = await repo.Repo.ApplyPatchFileAsync(diffFile, false, false, false, false);
        Assert.True(diffApply.Success, diffApply.Error);
        Assert.Equal("uncommitted\n", repo.Read("patch.txt"));
        await repo.Repo.ResetAsync("HEAD", GitResetMode.Hard);
        var bundlePath = temp.Combine("repo.bundle");
        var bundle = await repo.Repo.CreateBundleAsync(bundlePath, null, true);
        Assert.True(bundle.Success, bundle.Error);
        Assert.True((await repo.Repo.VerifyBundleAsync(bundlePath)).Success);
        var heads = await repo.Repo.ListBundleHeadsAsync(bundlePath);
        Assert.True(heads.Success, heads.Error);
        Assert.Contains("refs/heads/main", heads.Output);
        using var target = await GitTestRepo.CreateAsync();
        var fetchBundle = await target.Repo.FetchBundleAsync(bundlePath, "refs/heads/main", "imported");
        Assert.True(fetchBundle.Success, fetchBundle.Error);
        Assert.Equal(await repo.HeadHashAsync(), (await target.GitOk("rev-parse", "imported")).Output.Trim());
        Assert.Contains(await target.Repo.GetBranchesAsync(), b => b.Name == "imported");
    }

    [Fact]
    public async Task ConfigHooksSigningAndSecrets_AreInspectedAndRedacted()
    {
        using var temp = new TempDirectory();
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "base\n", "base");
        Assert.True((await repo.Repo.SetConfigAsync("local", "alias.co", "checkout")).Success);
        Assert.True((await repo.Repo.SetConfigAsync("local", "http.extraheader", "Authorization: Bearer top-secret")).Success);
        var config = await repo.Repo.GetConfigAsync();
        var alias = Assert.Single(config, c => c.Key == "alias.co" && c.Scope == "local");
        Assert.Equal("checkout", alias.DisplayValue);
        var header = Assert.Single(config, c => c.Key == "http.extraheader" && c.Scope == "local");
        Assert.DoesNotContain("top-secret", header.DisplayValue);
        Assert.Contains("***", header.DisplayValue);
        Assert.True((await repo.Repo.UnsetConfigAsync("local", "alias.co")).Success);
        Assert.DoesNotContain(await repo.Repo.GetConfigAsync(), c => c.Key == "alias.co" && c.Scope == "local");
        var hooksDirectory = temp.Combine("hooks");
        Directory.CreateDirectory(hooksDirectory);
        File.WriteAllText(Path.Combine(hooksDirectory, "pre-commit"), "#!/bin/sh\nexit 0\n");
        Assert.True((await repo.Repo.SetConfigAsync("local", "core.hooksPath", hooksDirectory)).Success);
        var hooks = await repo.Repo.GetHooksAsync();
        var hook = Assert.Single(hooks);
        Assert.Equal("pre-commit", hook.Name);
        Assert.True(hook.IsExecutable);
        Assert.Equal("core.hooksPath", hook.Scope);
        var signing = await repo.Repo.GetSigningSummaryAsync();
        Assert.Contains("Commit signing: false", signing);
        Assert.Contains("Tag signing: false", signing);
        Assert.Contains("Hooks path:", signing);
        Assert.Contains("Credential helper:", signing);
        Assert.Equal("https://user:***@example.com/repo.git", GitSecrets.RedactUrl("https://user:token@example.com/repo.git"));
        var redacted = GitSecrets.RedactOutput("fatal: https://user:secret@host.example/repo.git token=abc123");
        Assert.DoesNotContain("secret", redacted);
        Assert.DoesNotContain("abc123", redacted);
        var classifier = GitErrorClassifier.Classify(new GitResult(128, string.Empty, "fatal: Authentication failed for 'https://example.com/repo.git'"));
        Assert.Equal(GitErrorKind.Authentication, classifier.Kind);
        Assert.NotEmpty(classifier.Guidance);
        Assert.Equal(GitErrorKind.Network, GitErrorClassifier.Classify(new GitResult(128, string.Empty, "fatal: unable to access 'https://example.com': Could not resolve host: example.com")).Kind);
        Assert.Equal(GitErrorKind.MissingIdentity, GitErrorClassifier.Classify(new GitResult(128, string.Empty, "*** Please tell me who you are.")).Kind);
        Assert.Equal(GitErrorKind.NotARepository, GitErrorClassifier.Classify(new GitResult(128, string.Empty, "fatal: not a git repository")).Kind);
    }

    [Fact]
    public async Task Maintenance_DiagnosticsDescribeGcArchiveBlameGrepAndSparseCheckout()
    {
        using var temp = new TempDirectory();
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("dir/one.txt", "alpha\nbeta\n", "first");
        await repo.CommitFileAsync("dir/two.txt", "gamma\n", "second");
        Assert.True((await repo.Repo.CreateTagAsync("v1.0", "Release", true, false, null)).Success);
        var diagnostics = await repo.Repo.RunDiagnosticsAsync();
        Assert.Contains("Integrity check", diagnostics);
        Assert.Contains("No problems reported", diagnostics);
        Assert.Contains("Exit status: 0", diagnostics);
        Assert.Contains("git version", diagnostics, StringComparison.OrdinalIgnoreCase);
        var describe = await repo.Repo.DescribeAsync(null);
        Assert.Contains("v1.0", describe);
        Assert.Contains("alpha", await repo.Repo.BlameAsync("dir/one.txt", null));
        var grep = await repo.Repo.GrepAsync("beta", null, null, false, true);
        Assert.Contains("dir/one.txt:2:beta", grep);
        var archivePath = temp.Combine("archive.zip");
        var archive = await repo.Repo.ArchiveAsync("HEAD", "zip", archivePath);
        Assert.True(archive.Success, archive.Error);
        Assert.True(File.Exists(archivePath));
        var gc = await repo.Repo.RunGcAsync(false);
        Assert.True(gc.Success, gc.Error);
        var sparse = await repo.Repo.SparseCheckoutInitAsync(true);
        Assert.True(sparse.Success, sparse.Error);
        var set = await repo.Repo.SparseCheckoutSetAsync(["dir"], true);
        Assert.True(set.Success, set.Error);
        Assert.Contains("dir", await repo.Repo.GetSparseCheckoutAsync());
        Assert.True((await repo.Repo.SparseCheckoutDisableAsync()).Success);
        repo.Write("clean-me.tmp", "temp\n");
        var preview = await repo.Repo.CleanAsync(null, false, true, true);
        Assert.Contains("clean-me.tmp", preview.Output);
        Assert.True(repo.Exists("clean-me.tmp"));
        var clean = await repo.Repo.CleanAsync(null, false, true, false);
        Assert.True(clean.Success, clean.Error);
        Assert.False(repo.Exists("clean-me.tmp"));
    }

    [Fact]
    public async Task CorruptionAndInvalidState_ReturnStructuredErrorsWithoutCrashing()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "content\n", "base");
        var headPath = Path.Combine(repo.Root, ".git", "HEAD");
        var headText = File.ReadAllText(headPath);
        File.WriteAllText(headPath, "not-a-valid-head\n");
        await Assert.ThrowsAnyAsync<GitCommandException>(() => repo.Repo.GetStatusAsync());
        File.WriteAllText(headPath, headText);
        Assert.Empty((await repo.Repo.GetStatusAsync()).Changes);
        var objectDirectory = Path.Combine(repo.Root, ".git", "objects");
        var loose = Directory.EnumerateFiles(objectDirectory, "*", SearchOption.AllDirectories).FirstOrDefault(f => !f.EndsWith(".pack", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".idx", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".rev", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".keep", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(loose);
        File.SetAttributes(loose!, FileAttributes.Normal);
        File.WriteAllText(loose!, "corrupted");
        var diagnostics = await repo.Repo.RunDiagnosticsAsync();
        Assert.DoesNotContain("No problems reported", diagnostics);
        Assert.DoesNotContain("Exit status: 0", diagnostics);
    }

    [Fact]
    public async Task CommandInterface_ClassifiesRiskAndParsesArgumentsSafely()
    {
        Assert.Equal(["status", "--porcelain"], GitCommandLine.Parse("git status --porcelain"));
        Assert.Equal(["commit", "-m", "hello world"], GitCommandLine.Parse("commit -m \"hello world\""));
        Assert.Equal(["diff", "--", "path with space.txt"], GitCommandLine.Parse("diff -- \"path with space.txt\""));
        Assert.Equal(["log", "--grep=fix"], GitCommandLine.Parse("log --grep='fix'"));
        Assert.Throws<FormatException>(() => GitCommandLine.Parse("log \"unclosed"));
        Assert.Throws<FormatException>(() => GitCommandLine.BuildPlan("   "));
        Assert.Equal(GitCommandRisk.ReadOnly, GitCommandLine.BuildPlan("status --short").Risk);
        Assert.Equal(GitCommandRisk.ReadOnly, GitCommandLine.BuildPlan("stash list").Risk);
        Assert.Equal(GitCommandRisk.ReadOnly, GitCommandLine.BuildPlan("clean -n").Risk);
        Assert.Equal(GitCommandRisk.ReadOnly, GitCommandLine.BuildPlan("branch -a").Risk);
        Assert.Equal(GitCommandRisk.ReadOnly, GitCommandLine.BuildPlan("config --get user.name").Risk);
        Assert.Equal(GitCommandRisk.Modifying, GitCommandLine.BuildPlan("add -- file.txt").Risk);
        Assert.Equal(GitCommandRisk.Modifying, GitCommandLine.BuildPlan("restore --staged file.txt").Risk);
        Assert.Equal(GitCommandRisk.Modifying, GitCommandLine.BuildPlan("branch new-branch").Risk);
        Assert.Equal(GitCommandRisk.Destructive, GitCommandLine.BuildPlan("reset --hard HEAD~1").Risk);
        Assert.Equal(GitCommandRisk.Destructive, GitCommandLine.BuildPlan("clean -fd").Risk);
        Assert.Equal(GitCommandRisk.Destructive, GitCommandLine.BuildPlan("stash clear").Risk);
        Assert.Equal(GitCommandRisk.Destructive, GitCommandRiskWith("push --force origin main"));
        Assert.Equal(GitCommandRisk.Destructive, GitCommandRiskWith("push --force-with-lease origin main"));
        Assert.Equal(GitCommandRisk.Destructive, GitCommandRiskWith("branch -D old"));
        Assert.Equal(GitCommandRisk.Destructive, GitCommandRiskWith("commit --amend -m x"));
        Assert.Equal(GitCommandRisk.Destructive, GitCommandRiskWith("config --global user.name X"));
        Assert.False(string.IsNullOrWhiteSpace(GitCommandLine.BuildPlan("reset --hard HEAD").Warning));
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "content\n", "base");
        var direct = await repo.Repo.ExecuteCommandAsync("status --porcelain");
        Assert.True(direct.Success, direct.Error);
        var invalid = await repo.Repo.ExecuteCommandAsync("log \"unclosed");
        Assert.False(invalid.Success);
        var argsResult = await repo.Repo.ExecuteArgumentsAsync(["log", "--format=%s", "-1"]);
        Assert.True(argsResult.Success, argsResult.Error);
        Assert.Contains("base", argsResult.Output);
    }

    [Fact]
    public async Task Process_TimeoutAndCancellation_DoNotHang()
    {
        using var repo = await GitTestRepo.CreateAsync();
        await repo.CommitFileAsync("file.txt", "content\n", "base");
        var timeout = await GitProcess.RunAsync(repo.Root, ["-c", "alias.kodowait=!sleep 4", "kodowait"], TimeSpan.FromMilliseconds(250), CancellationToken.None);
        Assert.True(timeout.TimedOut);
        Assert.False(timeout.Success);
        Assert.Equal(GitErrorKind.Timeout, GitErrorClassifier.Classify(timeout).Kind);
        using var cts = new CancellationTokenSource(150);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitProcess.RunAsync(repo.Root, ["-c", "alias.kodowait=!sleep 4", "kodowait"], TimeSpan.FromSeconds(10), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repo.Repo.GetStatusAsync(new CancellationToken(true)));
    }

    private static GitCommandRisk GitCommandRiskWith(string command) => GitCommandLine.BuildPlan(command).Risk;
}
