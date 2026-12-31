// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Kodo;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitSourceControl;

internal sealed partial class GitSourceControlIntegration
{
    private bool EnsureRepository()
    {
        if (_repository is not null) return true;
        SetStatus("No Git repository is open.");
        return false;
    }

    private static string FormValue(IReadOnlyDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) ? value.Trim() : string.Empty;

    private static bool FormBool(IReadOnlyDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) && string.Equals(value, "true", StringComparison.Ordinal);

    private async Task<bool> ConfirmAsync(string title, string message, string submitText, bool danger = false, string? warning = null, string? icon = null)
    {
        var result = await ShowFormDialogAsync(
            title,
            message,
            [],
            submitText,
            icon ?? (danger ? KodoIcons.ExclamationTriangle : KodoIcons.InformationCircle),
            danger,
            warning);
        return result is not null;
    }

    private async Task<bool> RunRepositoryOperationAsync(
        Func<CancellationToken, Task<GitResult>> operation,
        string successMessage,
        string? failureTitle = null,
        bool network = false)
    {
        if (_operationRunning)
        {
            SetStatus("Another Git operation is still running...");
            return false;
        }
        if (_repository is null)
        {
            SetStatus("No Git repository is open.");
            return false;
        }
        _operationRunning = true;
        _operationIsNetwork = network;
        _lastOperationSucceeded = false;
        _lastOperationError = string.Empty;
        _lastOperationOutput = string.Empty;
        if (!network) SetOperationBusy(true);
        ApplyControlStates();
        SetStatus(network ? "Working...  (Cancel to abort)" : "Working...");
        var operationStatus = string.Empty;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime?.Token ?? CancellationToken.None);
        _operationCts = cts;
        GitErrorInfo? error = null;
        var succeeded = false;
        try
        {
            var result = await operation(cts.Token);
            _lastOperationOutput = result.Output;
            if (result.Success)
            {
                succeeded = true;
                _lastOperationSucceeded = true;
                operationStatus = successMessage;
                if (_statusLabel is { } pulseTarget) AnimationKit.PulseAccent(pulseTarget, 520);
            }
            else if (result.Cancelled)
            {
                operationStatus = RegionalSpelling.Cancelled + ".";
            }
            else
            {
                error = GitErrorClassifier.Classify(result);
                _lastOperationError = error.Message;
                operationStatus = error.Message;
            }
        }
        catch (OperationCanceledException)
        {
            operationStatus = _lifetime?.IsCancellationRequested == true ? string.Empty : RegionalSpelling.Cancelled + ".";
        }
        catch (GitCommandException ex)
        {
            error = ex.Error;
            _lastOperationError = error.Message;
            operationStatus = error.Message;
        }
        catch (Exception ex)
        {
            operationStatus = $"Git operation failed: {ex.Message}";
        }
        finally
        {
            _operationRunning = false;
            _operationIsNetwork = false;
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            cts.Dispose();
            _forceFullRefresh = true;
            _lastSignature = string.Empty;
            await RefreshRepositoryAsync();
            SetOperationBusy(false);
            ApplyControlStates();
            if (!string.IsNullOrWhiteSpace(operationStatus)) SetStatus(operationStatus);
        }
        if (error is not null && !string.IsNullOrWhiteSpace(failureTitle))
            await ShowGitErrorAsync(failureTitle!, error);
        return succeeded;
    }

    private List<GitActionOption> BuildChangeActionOptions(GitChange change, ChangeGroupKind kind)
    {
        var staged = kind == ChangeGroupKind.Staged;
        var options = new List<GitActionOption>();
        if (kind == ChangeGroupKind.Conflicts)
        {
            options.Add(new GitActionOption("Open conflicted file", "Open the file in the editor to resolve conflict markers.", async () => { await OpenWorkingFileAsync(change); _window?.ShowEditorPage(); }));
            options.Add(new GitActionOption("Take ours (stage 2)", "Check out stage 2 (ours) and stage it. During a rebase, stage 2 is the branch being rebased onto.", () => ResolveConflictFromViewAsync(change, false)));
            options.Add(new GitActionOption("Take theirs (stage 3)", "Check out stage 3 (theirs) and stage it. During a rebase, stage 3 is the commit being replayed.", () => ResolveConflictFromViewAsync(change, true)));
            options.Add(new GitActionOption("Mark as resolved (stage)", "Stage the resolved file to mark the conflict as resolved.", () => StageChangeFromViewAsync(change, true)));
        }
        else
        {
            options.Add(new GitActionOption("View diff", "Open the textual diff in a read-only editor tab.", () => ShowDiffAsync(change, staged)));
            if (!change.IsDeletedInWorktree || staged)
                options.Add(new GitActionOption("Open file", "Open the working tree file in the editor.", async () => { await OpenWorkingFileAsync(change); _window?.ShowEditorPage(); }));
        }
        if (!change.IsConflicted)
        {
            if (staged)
            {
                options.Add(new GitActionOption("Unstage file", "Remove this file's changes from the index.", () => StageChangeFromViewAsync(change, false)));
                if (!change.IsUntracked && change.IsRenameOrCopy == false)
                    options.Add(new GitActionOption("Unstage selected hunks...", "Choose staged hunks to remove from the index.", () => StageSelectedHunksFromViewAsync(change, HunkAction.Unstage)));
            }
            else
            {
                options.Add(new GitActionOption("Stage file", "Stage all changes to this file.", () => StageChangeFromViewAsync(change, true)));
                if (!change.IsUntracked)
                {
                    options.Add(new GitActionOption("Stage selected hunks...", "Choose working tree hunks to stage.", () => StageSelectedHunksFromViewAsync(change, HunkAction.Stage)));
                    if (!change.IsDeletedInWorktree)
                        options.Add(new GitActionOption("Discard selected hunks...", "Discard chosen working tree hunks. This cannot be undone.", () => StageSelectedHunksFromViewAsync(change, HunkAction.Discard), Danger: true));
                }
            }
        }
        options.Add(new GitActionOption("Restore from revision...", "Restore this file from a commit, branch, or tag.", () => RestoreFromRevisionFromViewAsync(change)));
        if (!staged && !change.IsConflicted)
        {
            if (change.IsUntracked)
            {
                options.Add(new GitActionOption("Track file", "Add this untracked file to the index.", () => StageChangeFromViewAsync(change, true)));
                options.Add(new GitActionOption("Delete untracked file...", "Permanently delete this untracked file.", () => DeleteUntrackedAsync(change), Danger: true));
            }
            else if (!change.IsDeletedInWorktree)
            {
                options.Add(new GitActionOption("Discard changes...", "Discard unstaged changes to this file. This cannot be undone.", () => DiscardChangeAsync(change), Danger: true));
            }
        }
        if (!change.IsUntracked && !change.IsDeletedInWorktree)
        {
            options.Add(new GitActionOption("Stop tracking this file...", "Remove this file from Git tracking with git rm --cached while keeping it on disk.", () => UntrackFromViewAsync(change), Danger: true));
        }
        if (!change.IsDeletedInWorktree)
            options.Add(new GitActionOption("Add to ignore file...", "Add this path to .gitignore or the local exclude file.", () => IgnoreFromViewAsync(change)));
        options.Add(new GitActionOption("File history", "Open History filtered to this file.", () => ShowFileHistoryFromViewAsync(change)));
        options.Add(new GitActionOption("Copy path", "Copy the repository-relative path.", async () =>
        {
            try { await TopLevel.GetTopLevel(_window)!.Clipboard!.SetTextAsync(change.Path); } catch { }
            SetStatus("Path copied.");
        }));
        return options;
    }

    private async Task ShowChangeActionsDialogAsync(GitChange change, ChangeGroupKind kind)
    {
        if (_window is null) return;
        await ShowActionListDialogAsync(Path.GetFileName(change.Path), "Choose an action for this changed file.", BuildChangeActionOptions(change, kind), KodoIcons.DocumentText);
    }

    private void AttachChangeContextMenu(Button button, GitChange change, ChangeGroupKind kind)
    {
        if (_window is null) return;
        var menu = new ContextMenu();
        foreach (var option in BuildChangeActionOptions(change, kind))
        {
            var captured = option;
            var item = new MenuItem { Header = option.Label };
            item.Click += async (_, _) => await captured.Action();
            menu.Items.Add(item);
        }
        button.ContextMenu = menu;
        button.DoubleTapped += async (_, _) => await ShowChangeActionsDialogAsync(change, kind);
    }

    private Task ResolveConflictFromViewAsync(GitChange change, bool theirs)
    {
        if (!EnsureRepository()) return Task.CompletedTask;
        return RunRepositoryOperationAsync(ct => _repository!.ResolveConflictAsync(change.Path, theirs, ct), theirs ? "Took theirs (stage 3) and staged the file." : "Took ours (stage 2) and staged the file.", "Conflict Resolution Error");
    }

    private Task StageChangeFromViewAsync(GitChange change, bool stage)
    {
        if (!EnsureRepository()) return Task.CompletedTask;
        if (change.IsConflicted || stage)
        {
            var paths = change.IsConflicted ? new List<string> { change.Path } : change.Pathspecs.ToList();
            return RunRepositoryOperationAsync(ct => _repository!.StageAsync(paths, ct),
                change.IsConflicted ? "Marked as resolved." : "Change staged.",
                "Stage Error");
        }
        return RunRepositoryOperationAsync(ct => _repository!.UnstageAsync(change.Pathspecs, _hasHead, ct), "Change unstaged.", "Unstage Error");
    }

    private enum HunkAction { Stage, Unstage, Discard }

    private async Task StageSelectedHunksFromViewAsync(GitChange change, HunkAction action)
    {
        if (!EnsureRepository() || _window is null) return;
        try
        {
            var token = _lifetime?.Token ?? CancellationToken.None;
            GitFilePatch? patch;
            if (action == HunkAction.Stage) patch = await _repository!.GetWorktreePatchAsync(change.Path, token);
            else if (action == HunkAction.Unstage) patch = await _repository!.GetFilePatchAsync(change, true, token);
            else patch = await _repository!.GetWorktreePatchAsync(change.Path, token);
            if (patch is null || patch.Hunks.Count == 0)
            {
                await ShowInfoDialogAsync("No Hunks", "No textual hunks are available for this operation. Binary, untracked, or fully staged files may not support partial staging.", 640, 360, KodoIcons.InformationCircle);
                return;
            }
            var title = action switch { HunkAction.Stage => "Stage Selected Hunks", HunkAction.Unstage => "Unstage Selected Hunks", _ => "Discard Selected Hunks" };
            var description = action switch
            {
                HunkAction.Stage => "Check the hunks to add to the index. Unchecked changes stay in the working tree.",
                HunkAction.Unstage => "Check the staged hunks to move back to the working tree.",
                _ => "Check the working tree hunks to discard. This cannot be undone."
            };
            var selected = await SelectHunksDialogAsync(title, description, patch);
            if (selected is null || selected.Count == 0) return;
            if (action == HunkAction.Discard)
            {
                var confirmed = await ConfirmAsync("Discard Selected Hunks", $"Discard {selected.Count} selected hunk(s) from '{change.Path}'? This cannot be undone.", "Discard Hunks", danger: true);
                if (!confirmed) return;
            }
            if (action == HunkAction.Stage)
                await RunRepositoryOperationAsync(ct => _repository!.StageHunksAsync(change, patch, selected, ct), "Selected hunks staged.", "Partial Stage Error");
            else if (action == HunkAction.Unstage)
                await RunRepositoryOperationAsync(ct => _repository!.UnstageHunksAsync(change, patch, selected, ct), "Selected hunks unstaged.", "Partial Unstage Error");
            else
                await RunRepositoryOperationAsync(ct => _repository!.DiscardHunksAsync(patch, selected, ct), "Selected hunks discarded.", "Discard Error");
        }
        catch (GitCommandException ex)
        {
            await ShowGitErrorAsync("Partial Staging Error", ex.Error);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SetStatus($"Could not prepare hunks: {ex.Message}");
        }
    }

    private async Task RestoreFromRevisionFromViewAsync(GitChange change)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Restore File From Revision",
            $"Restore '{change.Path}' from another revision.",
            [
                new GitFormField("revision", "Revision", "HEAD", "Commit hash, branch, tag, or revision", Help: "The file is read from this revision."),
                new GitFormField("staged", "Restore to the index only (leave the working tree file unchanged)", IsCheckBox: true)
            ],
            "Restore",
            KodoIcons.ArrowUturnLeft,
            warning: "Restoring overwrites the selected destination. Use View Diff first if you are unsure.");
        if (values is null) return;
        var revision = FormValue(values, "revision");
        if (revision.Length == 0)
        {
            SetStatus("Enter a revision first.");
            return;
        }
        await RunRepositoryOperationAsync(ct => _repository!.RestoreFromRevisionAsync(revision, change.Pathspecs, FormBool(values, "staged"), ct), $"Restored '{change.Path}' from {revision}.", "Restore Error");
    }

    private async Task UntrackFromViewAsync(GitChange change)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Stop Tracking File", $"Remove '{change.Path}' from Git tracking? The file stays on disk and becomes untracked. This stages the removal.", "Stop Tracking", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.UntrackAsync(change.Pathspecs, ct), "File is no longer tracked.", "Untrack Error");
    }

    private async Task IgnoreFromViewAsync(GitChange change)
    {
        if (!EnsureRepository() || _repository is null) return;
        var isDirectory = false;
        try { isDirectory = Directory.Exists(Path.Combine(_repository.Root, change.Path)); } catch { }
        var values = await ShowFormDialogAsync(
            "Add to Ignore File",
            $"Add an ignore rule for '{change.Path}'.",
            [
                new GitFormField("local", "Use the local .git/info/exclude file instead of .gitignore", IsCheckBox: true, Help: "Local excludes stay out of commits.")
            ],
            "Add Rule",
            KodoIcons.Trash,
            warning: change.IsUntracked ? null : "Ignoring a tracked file has no effect until you stop tracking it.");
        if (values is null) return;
        try
        {
            var content = await _repository.AddIgnorePatternAsync(change.Path, isDirectory, FormBool(values, "local"), _lifetime?.Token ?? CancellationToken.None);
            SetStatus("Ignore rule added.");
            await ShowInfoDialogAsync("Ignore File Updated", content, 620, 420, KodoIcons.DocumentText, "The new rule was added at the end of the file.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not update ignore file: {ex.Message}");
        }
    }

    private async Task ShowFileHistoryFromViewAsync(GitChange change)
    {
        _historyPath = change.Path;
        _historySearch = string.Empty;
        _historyAuthor = string.Empty;
        _historyRevision = string.Empty;
        _historyLimit = 50;
        _historyFollow = true;
        _viewDataLoaded = false;
        await SetActiveViewAsync(GitViewTab.History);
    }

    private async Task ApplyHistoryFiltersAsync()
    {
        _historyLimit = 50;
        _viewDataLoaded = false;
        await ReloadActiveViewAsync();
    }

    private async Task ClearHistoryFiltersAsync()
    {
        _historySearch = string.Empty;
        _historyAuthor = string.Empty;
        _historyPath = string.Empty;
        _historyRevision = string.Empty;
        _historySince = string.Empty;
        _historyUntil = string.Empty;
        _historyFollow = false;
        _historyShowFilters = false;
        _historyLimit = 50;
        _viewDataLoaded = false;
        await ReloadActiveViewAsync();
    }

    private async Task LoadMoreHistoryAsync()
    {
        _historyLimit += 50;
        await ReloadActiveViewAsync();
    }

    private void AttachHistoryContextMenu(Button row, GitCommit commit)
    {
        var menu = new ContextMenu();
        void Add(string header, Func<Task> action)
        {
            var item = new MenuItem { Header = header };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }
        Add("Open commit diff", () => ShowCommitAsync(commit));
        Add("Commit actions...", () => ShowCommitDetailsAsync(commit));
        Add("Cherry-pick onto current branch", () => CherryPickCommitFromDialogAsync(commit));
        Add("Revert commit...", () => RevertCommitFromDialogAsync(commit));
        Add("Reset current branch to this commit...", () => ResetToCommitFromDialogAsync(commit));
        Add("Create branch here...", () => CreateBranchFromCommitDialogAsync(commit));
        Add("Create tag here...", () => CreateTagForCommitDialogAsync(commit));
        Add("Checkout detached", () => CheckoutCommitDetachedAsync(commit.Hash));
        Add("Export patch...", () => ExportCommitPatchAsync(commit.Hash));
        Add("Compare with working tree", () => CompareCommitWithWorktreeAsync(commit.Hash));
        Add("Copy hash", async () =>
        {
            try { await TopLevel.GetTopLevel(_window)!.Clipboard!.SetTextAsync(commit.Hash); } catch { }
            SetStatus("Commit hash copied.");
        });
        row.ContextMenu = menu;
    }

    private Task CherryPickCommitFromDialogAsync(GitCommit commit)
    {
        if (!EnsureRepository()) return Task.CompletedTask;
        return RunRepositoryOperationAsync(ct => _repository!.CherryPickAsync([commit.Hash], false, ct), $"Cherry-picked {commit.ShortHash}.", "Cherry-pick Error");
    }

    private async Task RevertCommitFromDialogAsync(GitCommit commit)
    {
        if (!EnsureRepository()) return;
        var parentCount = commit.ParentHashes.Count;
        var values = await ShowFormDialogAsync(
            "Revert Commit",
            $"Create a new commit that reverses {commit.ShortHash}: {commit.Subject}",
            [
                new GitFormField("mainline", parentCount > 1 ? "Mainline parent number" : "Mainline parent (leave empty for a normal commit)", string.Empty, parentCount > 1 ? $"Choose 1 to {parentCount}" : "Not needed for this commit", Help: parentCount > 1 ? "Merge commits need the parent that remains as the mainline." : null),
                new GitFormField("noCommit", "Apply the result to the index without creating a commit yet", IsCheckBox: true)
            ],
            "Revert",
            KodoIcons.ArrowUturnLeft);
        if (values is null) return;
        int? mainline = null;
        var mainlineText = FormValue(values, "mainline");
        if (parentCount > 1)
        {
            if (!int.TryParse(mainlineText, out var parent) || parent < 1 || parent > parentCount)
            {
                SetStatus($"Enter a mainline parent between 1 and {parentCount}.");
                return;
            }
            mainline = parent;
        }
        else if (mainlineText.Length > 0)
        {
            if (!int.TryParse(mainlineText, out var parent) || parent < 1)
            {
                SetStatus("Enter a valid mainline parent number.");
                return;
            }
            mainline = parent;
        }
        await RunRepositoryOperationAsync(ct => _repository!.RevertAsync(commit.Hash, mainline, FormBool(values, "noCommit"), ct), $"Reverted {commit.ShortHash}.", "Revert Error");
    }

    private async Task ResetToCommitFromDialogAsync(GitCommit commit)
    {
        if (!EnsureRepository()) return;
        var branchLabel = _snapshot?.IsDetached == true ? "HEAD" : _snapshot?.Branch ?? "the current branch";
        await ShowActionListDialogAsync(
            $"Reset {branchLabel} to {commit.ShortHash}",
            "Choose how Git should move the current branch. Reset changes where the branch points; it does not create a commit.",
            [
                new GitActionOption("Soft reset", "Move the branch to this commit and keep all changes staged.", () => ConfirmAndResetAsync(commit, GitResetMode.Soft, branchLabel)),
                new GitActionOption("Mixed reset", "Move the branch to this commit and keep all changes as unstaged working tree changes.", () => ConfirmAndResetAsync(commit, GitResetMode.Mixed, branchLabel)),
                new GitActionOption("Hard reset (discard changes)", "Move the branch to this commit and discard all staged and unstaged changes. This cannot be undone.", () => ConfirmAndResetAsync(commit, GitResetMode.Hard, branchLabel), Danger: true)
            ],
            KodoIcons.ArrowUturnLeft);
    }

    private async Task ConfirmAndResetAsync(GitCommit commit, GitResetMode mode, string branchLabel)
    {
        var modeName = mode switch { GitResetMode.Soft => "soft", GitResetMode.Mixed => "mixed", _ => "hard" };
        var message = $"Reset {branchLabel} to {commit.ShortHash} ({commit.Subject}) with --{modeName}?";
        if (mode == GitResetMode.Hard)
            message += " All uncommitted changes in tracked files and the index will be discarded.";
        var confirmed = await ConfirmAsync($"Confirm {modeName} reset", message, $"Reset --{modeName}", danger: mode == GitResetMode.Hard, warning: mode == GitResetMode.Hard ? "This operation cannot be undone. Commits may still be recoverable from the reflog." : null);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.ResetAsync(commit.Hash, mode, ct), $"Reset to {commit.ShortHash} ({modeName}).", "Reset Error");
    }

    private async Task CreateBranchFromCommitDialogAsync(GitCommit commit)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Create Branch",
            $"Create a branch at {commit.ShortHash}.",
            [
                new GitFormField("name", "Branch name", string.Empty, "feature/my-branch"),
                new GitFormField("checkout", "Switch to the new branch after creating it", IsCheckBox: true)
            ],
            "Create Branch",
            KodoIcons.Branch);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.BranchCreateAsync(name, commit.Hash, FormBool(values, "checkout"), ct), $"Created branch {name}.", "Create Branch Error");
    }

    private async Task CheckoutCommitDetachedAsync(string hash)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Checkout Detached HEAD", $"Switch to commit {hash[..Math.Min(10, hash.Length)]} in detached HEAD state? This does not discard local changes; Git will stop if a switch would overwrite them.", "Checkout Detached", icon: KodoIcons.Branch);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.CheckoutDetachedAsync(hash, ct), "Checked out commit in detached HEAD state.", "Checkout Error");
    }

    private async Task ExportCommitPatchAsync(string hash)
    {
        if (!EnsureRepository()) return;
        var defaultPath = DefaultExportPath($"commit-{hash[..Math.Min(10, hash.Length)]}.patch");
        var values = await ShowFormDialogAsync(
            "Export Commit Patch",
            $"Save commit {hash[..Math.Min(10, hash.Length)]} as a patch file.",
            [new GitFormField("path", "Patch file path", defaultPath)],
            "Export",
            KodoIcons.DocumentText);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter an output path."); return; }
        try
        {
            var content = await _repository!.GeneratePatchAsync(hash, true, _lifetime?.Token ?? CancellationToken.None);
            await WriteExportFileAsync(path, content);
            SetStatus($"Patch saved to {path}.");
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Export Error", ex.Error); }
        catch (Exception ex) { SetStatus($"Could not export patch: {ex.Message}"); }
    }

    private async Task CompareCommitWithWorktreeAsync(string hash)
    {
        if (!EnsureRepository()) return;
        try
        {
            var diff = await _repository!.GetRevisionDiffAsync(hash, null, _lifetime?.Token ?? CancellationToken.None);
            var shortHash = hash[..Math.Min(7, hash.Length)];
            await OpenDiffPreviewAsync(
                $"compare|{hash}|worktree",
                ".diff",
                $"working-vs-{shortHash}",
                $"Working Tree vs {shortHash}",
                string.IsNullOrWhiteSpace(diff) ? "No differences." : diff,
                workspacePath: _repositoryRoot);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Compare Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private static string DefaultExportPath(string fileName)
        => Path.Combine(Path.GetTempPath(), "Kodo", "Exports", fileName);

    private async Task WriteExportFileAsync(string path, string content)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(full, content, new UTF8Encoding(false));
    }

    private async Task ShowCreateBranchDialogAsync()
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Create Branch",
            "Create a local branch.",
            [
                new GitFormField("name", "Branch name", string.Empty, "feature/my-branch"),
                new GitFormField("start", "Start point (optional)", "HEAD", "Branch, tag, or commit"),
                new GitFormField("checkout", "Switch to the new branch after creating it", IsCheckBox: true, IsChecked: true)
            ],
            "Create Branch",
            KodoIcons.Plus);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.BranchCreateAsync(name, FormValue(values, "start"), FormBool(values, "checkout"), ct), $"Created branch {name}.", "Create Branch Error");
    }

    private async Task ShowCheckoutRevisionDialogAsync()
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Checkout Revision",
            "Switch to a branch, tag, or commit.",
            [
                new GitFormField("revision", "Revision", "HEAD", "Branch, tag, commit hash, or HEAD~1"),
                new GitFormField("detach", "Detach HEAD (required for tags and raw commits)", IsCheckBox: true, IsChecked: true)
            ],
            "Checkout",
            KodoIcons.Branch,
            warning: "Git will refuse the switch if uncommitted changes would be overwritten.");
        if (values is null) return;
        var revision = FormValue(values, "revision");
        if (revision.Length == 0) { SetStatus("Enter a revision."); return; }
        var detach = FormBool(values, "detach");
        await RunRepositoryOperationAsync(ct => detach ? _repository!.CheckoutDetachedAsync(revision, ct) : _repository!.SwitchAsync(revision, false, ct), detach ? "Checked out in detached HEAD state." : $"Checked out {revision}.", "Checkout Error");
    }

    private async Task ShowBranchActionsAsync(GitBranch branch)
    {
        if (!EnsureRepository() || _window is null) return;
        var options = new List<GitActionOption>();
        if (branch.IsRemote)
        {
            options.Add(new GitActionOption("Switch and track remote branch", $"Run git switch --track {branch.Name}. Creates or uses a local branch that tracks this remote branch.", async () => await RunRepositoryOperationAsync(ct => _repository!.SwitchTrackAsync(branch.Name, ct), $"Checked out {branch.Name}.", "Switch Error")));
            options.Add(new GitActionOption("Create local branch from remote...", "Create a local branch at this remote-tracking branch.", () => CreateBranchFromRemoteAsync(branch)));
            options.Add(new GitActionOption("Compare with current HEAD", "Show commits and diff statistics between HEAD and this branch.", () => CompareWithHeadAsync(branch.Name)));
            options.Add(new GitActionOption("Checkout detached", "Check out this remote-tracking commit in detached HEAD state.", () => CheckoutCommitDetachedAsync(branch.Name)));
            options.Add(new GitActionOption("Copy branch name", "Copy the full remote-tracking branch name.", async () =>
            {
                try { await TopLevel.GetTopLevel(_window)!.Clipboard!.SetTextAsync(branch.Name); } catch { }
                SetStatus("Branch name copied.");
            }));
            var slash = branch.Name.IndexOf('/');
            if (slash > 0)
            {
                var remoteName = branch.Name[..slash];
                var shortName = branch.Name[(slash + 1)..];
                options.Add(new GitActionOption("Delete remote branch...", $"Delete '{shortName}' on remote '{remoteName}' with an explicit confirmation.", () => DeleteRemoteBranchWithConfirmAsync(remoteName, shortName), Danger: true));
            }
            await ShowActionListDialogAsync(branch.Name, "Remote-tracking branch actions.", options, KodoIcons.Branch);
            return;
        }

        if (!branch.IsCurrent)
        {
            options.Add(new GitActionOption("Switch to branch", $"Check out '{branch.Name}'. Git stops if local changes would be overwritten.", () => SwitchToBranchAsync(branch)));
            options.Add(new GitActionOption("Merge into current branch...", $"Merge '{branch.Name}' into the current branch.", () => ShowMergeOptionsAsync(branch.Name)));
            options.Add(new GitActionOption("Rebase current branch onto this branch", $"Rebase the current branch onto '{branch.Name}'. This rewrites local commit history.", () => ConfirmAndRebaseAsync(branch.Name)));
            options.Add(new GitActionOption("Interactive rebase onto this branch...", $"Choose order and actions for commits after '{branch.Name}'.", () => ShowInteractiveRebasePlannerAsync(branch.Name)));
        }
        if (branch.IsCurrent)
            options.Add(new GitActionOption("Autosquash fixup commits...", "Start an interactive rebase that automatically squashes fixup! and squash! commits onto a base revision.", ShowAutosquashDialogAsync));
        options.Add(new GitActionOption("Create branch from this branch...", "Create another local branch at this branch tip.", () => CreateBranchFromBranchAsync(branch)));
        options.Add(new GitActionOption("Compare with current HEAD", "Show commits and diff statistics between HEAD and this branch.", () => CompareWithHeadAsync(branch.Name)));
        options.Add(new GitActionOption("Set or change upstream...", "Configure the upstream branch for this branch.", () => SetBranchUpstreamAsync(branch)));
        if (!string.IsNullOrWhiteSpace(branch.Upstream))
            options.Add(new GitActionOption("Remove upstream configuration", $"Unset the upstream ({branch.Upstream}) for this branch. Does not change commits or files.", () => UnsetBranchUpstreamAsync(branch)));
        options.Add(new GitActionOption("Rename branch...", "Rename this local branch.", () => RenameBranchAsync(branch)));
        options.Add(new GitActionOption("Checkout detached at branch tip", "Check out this branch's commit without being on a branch.", () => CheckoutCommitDetachedAsync(branch.Name)));
        options.Add(new GitActionOption("Copy branch name", "Copy the branch name.", async () =>
        {
            try { await TopLevel.GetTopLevel(_window)!.Clipboard!.SetTextAsync(branch.Name); } catch { }
            SetStatus("Branch name copied.");
        }));
        if (!branch.IsCurrent)
        {
            options.Add(new GitActionOption("Delete branch...", $"Run git branch -d {branch.Name}. Git refuses to delete unmerged branches.", () => DeleteBranchFromViewAsync(branch, force: false), Danger: true));
            options.Add(new GitActionOption("Force delete branch...", $"Run git branch -D {branch.Name}. Unmerged commits can be lost.", () => DeleteBranchFromViewAsync(branch, force: true), Danger: true));
        }
        await ShowActionListDialogAsync(branch.Name, "Local branch actions.", options, KodoIcons.Branch);
    }

    private async Task SwitchToBranchAsync(GitBranch branch)
    {
        if (!EnsureRepository()) return;
        var result = branch.IsRemote
            ? RunRepositoryOperationAsync(ct => _repository!.SwitchTrackAsync(branch.Name, ct), $"Checked out {branch.Name}.", "Switch Error")
            : RunRepositoryOperationAsync(ct => _repository!.SwitchAsync(branch.Name, false, ct), $"Checked out {branch.Name}.", "Switch Error");
        await result;
    }

    private async Task SwitchOrTrackRemoteBranchAsync(GitBranch branch)
    {
        await ShowBranchActionsAsync(branch);
    }

    private async Task CreateBranchFromRemoteAsync(GitBranch branch)
    {
        var slash = branch.Name.IndexOf('/');
        var suggested = slash > 0 ? branch.Name[(slash + 1)..] : branch.Name;
        var values = await ShowFormDialogAsync(
            "Create Local Branch",
            $"Create a local branch at '{branch.Name}'.",
            [
                new GitFormField("name", "Branch name", suggested),
                new GitFormField("checkout", "Switch to the new branch after creating it", IsCheckBox: true, IsChecked: true)
            ],
            "Create Branch",
            KodoIcons.Plus);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.BranchCreateAsync(name, branch.Name, FormBool(values, "checkout"), ct), $"Created branch {name}.", "Create Branch Error");
    }

    private async Task CreateBranchFromBranchAsync(GitBranch branch)
    {
        var values = await ShowFormDialogAsync(
            "Create Branch",
            $"Create a branch at '{branch.Name}'.",
            [
                new GitFormField("name", "Branch name", string.Empty, "new-branch"),
                new GitFormField("checkout", "Switch to the new branch after creating it", IsCheckBox: true, IsChecked: true)
            ],
            "Create Branch",
            KodoIcons.Plus);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.BranchCreateAsync(name, branch.Name, FormBool(values, "checkout"), ct), $"Created branch {name}.", "Create Branch Error");
    }

    private async Task ShowMergeOptionsAsync(string branchName)
    {
        await ShowActionListDialogAsync(
            $"Merge {branchName}",
            "Choose the merge strategy. Merge creates a merge commit when needed and keeps existing history.",
            [
                new GitActionOption("Merge (default)", RegionalSpelling.Apply("Use Git's configured merge behaviour."), () => MergeBranchFromDialogAsync(branchName, "default")),
                new GitActionOption("Fast-forward only", "Merge only if the current branch can fast-forward.", () => MergeBranchFromDialogAsync(branchName, "ff-only")),
                new GitActionOption("No fast-forward", "Always create a merge commit.", () => MergeBranchFromDialogAsync(branchName, "no-ff")),
                new GitActionOption("Squash merge", "Combine all changes into the working tree and index without creating a merge commit.", () => MergeBranchFromDialogAsync(branchName, "squash"))
            ],
            KodoIcons.Branch);
    }

    private async Task MergeBranchFromDialogAsync(string branchName, string mode)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Merge Branch", $"Merge '{branchName}' into the current branch using {(mode == "default" ? "Git's default strategy" : mode)}?", "Merge", icon: KodoIcons.Branch);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.MergeAsync(branchName, mode, ct), $"Merged {branchName}.", "Merge Error");
    }

    private async Task ConfirmAndRebaseAsync(string onto)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Rebase Branch", $"Rebase the current branch onto '{onto}'?", "Rebase", danger: true, warning: "Rebasing rewrites commit history. Only rebase commits that have not been shared with others. Conflicts pause the rebase so you can resolve them.");
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.RebaseAsync(onto, ct), $"Rebased onto {onto}.", "Rebase Error");
    }

    private async Task SetBranchUpstreamAsync(GitBranch branch)
    {
        var values = await ShowFormDialogAsync(
            "Set Upstream Branch",
            $"Set the upstream branch for '{branch.Name}'.",
            [new GitFormField("upstream", "Upstream branch", branch.Upstream ?? string.Empty, "origin/main")],
            "Set Upstream",
            KodoIcons.CloudArrowUp);
        if (values is null) return;
        var upstream = FormValue(values, "upstream");
        if (upstream.Length == 0) { SetStatus("Enter an upstream branch."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.BranchSetUpstreamAsync(branch.Name, upstream, ct), $"Upstream set to {upstream}.", "Upstream Error");
    }

    private async Task UnsetBranchUpstreamAsync(GitBranch branch)
    {
        var confirmed = await ConfirmAsync("Remove Upstream", $"Remove the upstream configuration from '{branch.Name}'? Pushes and pulls will need a remote or upstream again.", "Remove Upstream");
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.BranchUnsetUpstreamAsync(branch.Name, ct), "Upstream removed.", "Upstream Error");
    }

    private async Task RenameBranchAsync(GitBranch branch)
    {
        var values = await ShowFormDialogAsync(
            "Rename Branch",
            $"Rename '{branch.Name}'.",
            [new GitFormField("name", "New branch name", branch.Name)],
            "Rename",
            KodoIcons.Branch);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.BranchRenameAsync(branch.Name, name, ct), $"Renamed branch to {name}.", "Rename Branch Error");
    }

    private async Task DeleteBranchFromViewAsync(GitBranch branch, bool force)
    {
        if (!EnsureRepository()) return;
        var message = force
            ? $"Force delete local branch '{branch.Name}' even if it has unmerged commits?"
            : $"Delete local branch '{branch.Name}'? Git deletes it only if it is fully merged.";
        var confirmed = await ConfirmAsync(force ? "Force Delete Branch" : "Delete Branch", message, force ? "Force Delete" : "Delete Branch", danger: true, warning: force ? "Unmerged commits on this branch may become unreachable. Reflog may still recover them for a while." : null);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.BranchDeleteAsync(branch.Name, force, ct), $"Deleted branch {branch.Name}.", "Delete Branch Error");
    }

    private async Task CompareWithHeadAsync(string other)
    {
        if (!EnsureRepository()) return;
        try
        {
            var summary = await _repository!.GetRangeSummaryAsync("HEAD", other, _lifetime?.Token ?? CancellationToken.None);
            await OpenDiffPreviewAsync(
                $"compare|HEAD|{other}",
                ".diff",
                $"compare-HEAD-{other}",
                $"HEAD vs {other}",
                string.IsNullOrWhiteSpace(summary) ? "No differences." : summary,
                workspacePath: _repositoryRoot);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Compare Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task DeleteRemoteBranchWithConfirmAsync(string remoteName, string branchName)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Delete Remote Branch", $"Delete remote branch '{branchName}' on remote '{remoteName}'?", "Delete Remote Branch", danger: true, warning: "This deletes the branch reference on the remote. Other people using that branch will be affected.");
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.PushAsync(new GitPushOptions(Remote: remoteName, Branch: branchName, Delete: true), ct), $"Deleted remote branch {remoteName}/{branchName}.", "Delete Remote Branch Error", network: true);
    }

    private sealed class RebasePlanRow
    {
        public GitCommit Commit = null!;
        public char Action = 'p';
        public string Message = string.Empty;
        public static string ActionLabel(char action) => action switch
        {
            'p' => "pick",
            'r' => "reword",
            'e' => "edit",
            's' => "squash",
            'f' => "fixup",
            'd' => "drop",
            _ => "pick"
        };
    }

    private async Task ShowInteractiveRebasePlannerAsync(string upstream)
    {
        if (!EnsureRepository() || _window is null) return;
        List<GitCommit> commits;
        try
        {
            commits = await _repository!.GetLogAsync(new GitHistoryQuery(Limit: 200, Revision: upstream + "..HEAD"), _lifetime?.Token ?? CancellationToken.None);
        }
        catch (GitCommandException ex)
        {
            await ShowGitErrorAsync("Interactive Rebase Error", ex.Error);
            return;
        }
        if (commits.Count == 0)
        {
            await ShowInfoDialogAsync("Interactive Rebase", $"There are no commits between '{upstream}' and HEAD to rebase.", 600, 320, KodoIcons.InformationCircle);
            return;
        }
        commits.Reverse();
        var rows = commits.Select(c => new RebasePlanRow { Commit = c }).ToList();
        var syncs = new List<IDisposable>();
        var dialog = CreateDialogWindow($"Interactive Rebase onto {upstream}", 820);
        dialog.MinWidth = 520;
        dialog.MaxWidth = 900;
        dialog.MaxHeight = 720;
        dialog.CanResize = true;
        TrackTheme(dialog, Window.BackgroundProperty, "WindowBackgroundBrush", syncs);
        var header = DialogHeader.Create(
            GetWindowBrush("AccentBrush") ?? Brushes.Purple,
            GetWindowBrush("PrimaryTextBrush") ?? Brushes.White,
            GetWindowBrush("AccentForegroundBrush") ?? Brushes.White,
            KodoIcons.Branch,
            $"Interactive Rebase onto {upstream}");
        var divider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(divider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var note = new TextBlock
        {
            Text = "Commits are listed oldest first. Click an action to cycle between pick, reword, edit, squash, fixup, and drop. Use the arrows to reorder. Reword uses the message you enter, otherwise it keeps the current message.",
            FontSize = 13,
            Foreground = GetWindowBrush("MutedTextBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };
        TrackTheme(note, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
        var rowsHost = new StackPanel { Spacing = 8 };
        void BuildRows()
        {
            rowsHost.Children.Clear();
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var capturedIndex = i;
                var card = new Border
                {
                    Padding = new Thickness(10),
                    CornerRadius = KodoDesignTokens.ControlRadius,
                    Background = GetWindowBrush("WindowBackgroundBrush"),
                    BorderBrush = GetWindowBrush("SurfaceBorderBrush"),
                    BorderThickness = new Thickness(1)
                };
                TrackTheme(card, Border.BackgroundProperty, "WindowBackgroundBrush", syncs);
                TrackTheme(card, Border.BorderBrushProperty, "SurfaceBorderBrush", syncs);
                var stack = new StackPanel { Spacing = 6 };
                var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
                var actionButton = CreateDialogButton(RebasePlanRow.ActionLabel(row.Action), "Click to cycle the action for this commit", async () =>
                {
                    row.Action = row.Action switch { 'p' => 'r', 'r' => 'e', 'e' => 's', 's' => 'f', 'f' => 'd', _ => 'p' };
                    BuildRows();
                    await Task.CompletedTask;
                }, syncs, foregroundBrush: row.Action == 'd' ? "DangerBrush" : "PrimaryTextBrush");
                actionButton.HorizontalAlignment = HorizontalAlignment.Left;
                actionButton.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(actionButton, 0);
                top.Children.Add(actionButton);
                var label = new StackPanel { Spacing = 2 };
                var subject = new TextBlock { Text = $"{row.Commit.ShortHash}  {row.Commit.Subject}", FontSize = 13, Foreground = GetWindowBrush("PrimaryTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
                TrackTheme(subject, TextBlock.ForegroundProperty, "PrimaryTextBrush", syncs);
                label.Children.Add(subject);
                var author = new TextBlock { Text = $"{row.Commit.Author} · {row.Commit.RelativeDate}", FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
                TrackTheme(author, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
                label.Children.Add(author);
                Grid.SetColumn(label, 1);
                top.Children.Add(label);
                var up = CreateSmallButton(KodoIcons.ChevronUp, "Move earlier", async () =>
                {
                    if (capturedIndex <= 0) return;
                    (rows[capturedIndex - 1], rows[capturedIndex]) = (rows[capturedIndex], rows[capturedIndex - 1]);
                    BuildRows();
                    await Task.CompletedTask;
                }, syncs);
                up.IsEnabled = i > 0;
                Grid.SetColumn(up, 2);
                top.Children.Add(up);
                var down = CreateSmallButton(KodoIcons.ChevronDown, "Move later", async () =>
                {
                    if (capturedIndex >= rows.Count - 1) return;
                    (rows[capturedIndex + 1], rows[capturedIndex]) = (rows[capturedIndex], rows[capturedIndex + 1]);
                    BuildRows();
                    await Task.CompletedTask;
                }, syncs);
                down.IsEnabled = i < rows.Count - 1;
                Grid.SetColumn(down, 3);
                top.Children.Add(down);
                stack.Children.Add(top);
                if (row.Action == 'r')
                {
                    var messageBox = new TextBox
                    {
                        Text = row.Message,
                        PlaceholderText = "New commit message for reword (leave empty to keep the current message)",
                        AcceptsReturn = true,
                        TextWrapping = TextWrapping.Wrap,
                        MinHeight = 52,
                        MaxHeight = 110,
                        FontSize = 13,
                        Padding = new Thickness(8, 6),
                        CornerRadius = KodoDesignTokens.ControlRadius
                    };
                    messageBox.TextChanged += (_, _) => row.Message = messageBox.Text ?? string.Empty;
                    TrackTheme(messageBox, TextBox.BackgroundProperty, "ButtonBrush", syncs);
                    TrackTheme(messageBox, TextBox.ForegroundProperty, "PrimaryTextBrush", syncs);
                    TrackTheme(messageBox, TextBox.BorderBrushProperty, "SurfaceBorderBrush", syncs);
                    TrackTheme(messageBox, TextBox.CaretBrushProperty, "PrimaryTextBrush", syncs);
                    stack.Children.Add(messageBox);
                }
                card.Child = stack;
                rowsHost.Children.Add(card);
            }
        }
        BuildRows();
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);
        body.Children.Add(divider);
        body.Children.Add(note);
        body.Children.Add(rowsHost);
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var footerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(footerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(CreateDialogButton("Cancel", "Close without rebasing", async () =>
        {
            dialog.Close(null);
            await Task.CompletedTask;
        }, syncs));
        footer.Children.Add(CreateDialogButton("Start Rebase", "Run the interactive rebase with this plan", async () =>
        {
            var plan = rows.Select(r => new GitRebasePlanItem(r.Action, r.Commit.Hash, r.Action == 'r' && !string.IsNullOrWhiteSpace(r.Message) ? r.Message : null)).ToList();
            dialog.Close(plan);
            await Task.CompletedTask;
        }, syncs, "AccentBrush", "AccentForegroundBrush", "AccentBrush", true));
        var content = new DockPanel { LastChildFill = true };
        content.Children.Add(footer);
        DockPanel.SetDock(footer, Dock.Bottom);
        content.Children.Add(footerDivider);
        DockPanel.SetDock(footerDivider, Dock.Bottom);
        content.Children.Add(scroll);
        dialog.Content = CreateDialogSurface(content, syncs);
        List<GitRebasePlanItem>? selected;
        try
        {
            using (PerformanceBudget.TrackModal())
            {
                selected = await dialog.ShowDialog<List<GitRebasePlanItem>?>(_window);
            }
        }
        finally
        {
            DisposeThemeSyncs(syncs);
        }
        if (selected is null) return;
        await RunRepositoryOperationAsync(ct => _repository!.InteractiveRebaseAsync(upstream, selected, ct), "Interactive rebase finished.", "Interactive Rebase Error");
    }

    private async Task ShowCreateStashDialogAsync()
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Create Stash",
            "Save changes without creating a commit.",
            [
                new GitFormField("message", "Stash message (optional)", string.Empty, "Work in progress", Multiline: true),
                new GitFormField("untracked", "Include untracked files", IsCheckBox: true),
                new GitFormField("ignored", "Include ignored files (uses --all)", IsCheckBox: true),
                new GitFormField("keepIndex", "Keep staged changes in the index (--keep-index)", IsCheckBox: true),
                new GitFormField("staged", "Stash only staged changes (--staged)", IsCheckBox: true, Help: "Cannot be combined with keep-index in one operation.")
            ],
            "Stash",
            KodoIcons.ArchiveBox,
            warning: "Including ignored files can put build output, caches, or local secrets into the stash. Review your ignore rules first.");
        if (values is null) return;
        var options = new GitStashOptions(
            Message: FormValue(values, "message"),
            IncludeUntracked: FormBool(values, "untracked"),
            IncludeIgnored: FormBool(values, "ignored"),
            KeepIndex: FormBool(values, "keepIndex"),
            StagedOnly: FormBool(values, "staged"));
        if (options.KeepIndex && options.StagedOnly)
        {
            SetStatus("Choose either keep-index or staged-only, not both.");
            return;
        }
        var success = await RunRepositoryOperationAsync(ct => _repository!.StashPushAsync(options, ct), "Changes stashed.", "Stash Error");
        if (success && _lastOperationOutput.Contains("No local changes", StringComparison.OrdinalIgnoreCase))
            SetStatus("No local changes to stash.");
    }

    private async Task ShowFixupDialogAsync()
    {
        if (!EnsureRepository()) return;
        if (!_changes.Any(c => c.IsStaged))
        {
            SetStatus("Stage changes before creating a fixup or squash commit.");
            return;
        }
        var values = await ShowFormDialogAsync(
            "Create Fixup Commit",
            "Create a fixup! or squash! commit from the staged changes. Use Autosquash rebase from a branch action to combine it later.",
            [
                new GitFormField("target", "Target commit", "HEAD", "Commit hash or revision"),
                new GitFormField("squash", "Use squash! instead of fixup! (keeps message for editing)", IsCheckBox: true)
            ],
            "Create Fixup Commit",
            KodoIcons.Plus);
        if (values is null) return;
        var target = FormValue(values, "target");
        if (target.Length == 0) { SetStatus("Enter a target commit."); return; }
        var squash = FormBool(values, "squash");
        await RunRepositoryOperationAsync(ct => _repository!.CommitAsync(string.Empty, new GitCommitOptions(Fixup: squash ? null : target, Squash: squash ? target : null, Sign: _signCommit), ct), squash ? $"Created squash commit for {target}." : $"Created fixup commit for {target}.", "Fixup Commit Error");
    }

    private async Task ShowAutosquashDialogAsync()
    {
        if (!EnsureRepository()) return;
        var suggested = _snapshot?.Upstream ?? string.Empty;
        var values = await ShowFormDialogAsync(
            "Autosquash Rebase",
            "Rebase the current branch onto a base revision and automatically squash fixup! and squash! commits into their targets.",
            [new GitFormField("base", "Base revision", suggested, "origin/main or a commit hash")],
            "Start Autosquash Rebase",
            KodoIcons.ArrowUturnLeft,
            danger: true,
            warning: "Rebasing rewrites local commit history. Only rebase commits that have not been shared. Conflicts pause the rebase.");
        if (values is null) return;
        var baseRevision = FormValue(values, "base");
        if (baseRevision.Length == 0) { SetStatus("Enter a base revision."); return; }
        var confirmed = await ConfirmAsync("Confirm Autosquash Rebase", $"Rebase HEAD onto '{baseRevision}' with autosquash? Local commit history will be rewritten.", "Start Rebase", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.AutosquashRebaseAsync(baseRevision, ct), "Autosquash rebase finished.", "Autosquash Rebase Error");
    }

    private async Task ShowCompareRevisionsDialogAsync()
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Compare Revisions",
            "Compare two commits, branches, tags, or a revision against the working tree.",
            [
                new GitFormField("from", "From revision", "HEAD", "Branch, tag, or commit"),
                new GitFormField("to", "To revision (leave empty for the working tree)", string.Empty, "Second branch, tag, or commit")
            ],
            "Compare",
            KodoIcons.Branch);
        if (values is null) return;
        var from = FormValue(values, "from");
        var to = FormValue(values, "to");
        if (from.Length == 0) { SetStatus("Enter a revision to compare from."); return; }
        try
        {
            string text;
            if (to.Length == 0)
                text = await _repository!.GetRevisionDiffAsync(from, null, _lifetime?.Token ?? CancellationToken.None);
            else
                text = await _repository!.GetRangeSummaryAsync(from, to, _lifetime?.Token ?? CancellationToken.None);
            await OpenDiffPreviewAsync(
                $"compare-rev|{from}|{to}",
                ".diff",
                to.Length == 0 ? $"compare-{from}-worktree" : $"compare-{from}-{to}",
                to.Length == 0 ? $"Working Tree vs {from}" : $"{from}..{to}",
                string.IsNullOrWhiteSpace(text) ? "No differences." : text,
                workspacePath: _repositoryRoot);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Compare Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task ShowCherryPickMultipleDialogAsync()
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Cherry-pick Commits",
            "Apply one or more commits onto the current branch.",
            [
                new GitFormField("commits", "Commits", string.Empty, "One commit hash per line, or separate with spaces or commas", Multiline: true),
                new GitFormField("noCommit", "Apply changes without committing yet (--no-commit)", IsCheckBox: true)
            ],
            "Cherry-pick",
            KodoIcons.ArrowUturnLeft,
            warning: "Cherry-picking creates new commits with new hashes. Conflicts pause the operation so you can continue, skip, or abort.");
        if (values is null) return;
        var raw = values.TryGetValue("commits", out var text) ? text : string.Empty;
        var commits = raw.Split([' ', ',', ';', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
        if (commits.Count == 0) { SetStatus("Enter at least one commit."); return; }
        var noCommit = FormBool(values, "noCommit");
        await RunRepositoryOperationAsync(ct => _repository!.CherryPickAsync(commits, noCommit, ct), $"Cherry-picked {commits.Count} commit(s).", "Cherry-pick Error");
    }

    private async Task ClearStashesFromViewAsync()
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Clear All Stashes", $"Drop all {_viewStashes.Count} stashes? This permanently removes saved work and cannot be undone.", "Clear All Stashes", danger: true, warning: "Every stash entry will be deleted. Consider creating a branch from important stashes first.");
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.StashClearAsync(ct), "All stashes cleared.", "Clear Stashes Error");
    }

    private async Task SelectStashAsync(GitStash stash)
    {
        _selectedStashRef = stash.Ref;
        _viewRenderVersion++;
        await LoadSelectedStashDetailsAsync(_lifetime?.Token ?? CancellationToken.None);
        _lastSignature = string.Empty;
        RefreshPanelContent();
    }

    private async Task ApplyStashFromViewAsync(GitStash stash, bool pop)
    {
        if (!EnsureRepository()) return;
        var word = pop ? "Pop" : "Apply";
        var confirmed = await ConfirmAsync($"{word} Stash", $"{word} {stash.Ref} ({stash.Message})?{(pop ? " Git removes the stash only if the operation succeeds without conflicts." : " The stash stays in the list.")}", $"{word} Stash", icon: KodoIcons.ArchiveBox);
        if (!confirmed) return;
        var restoreIndex = _stashApplyIndex;
        if (pop)
            await RunRepositoryOperationAsync(ct => _repository!.StashPopAsync(stash.Ref, restoreIndex, ct), $"Popped {stash.Ref}.", "Pop Stash Error");
        else
            await RunRepositoryOperationAsync(ct => _repository!.StashApplyAsync(stash.Ref, restoreIndex, ct), $"Applied {stash.Ref}.", "Apply Stash Error");
    }

    private async Task DropStashFromViewAsync(GitStash stash)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Drop Stash", $"Drop {stash.Ref} ({stash.Message})? This deletes saved work and cannot be undone.", "Drop Stash", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.StashDropAsync(stash.Ref, ct), $"Dropped {stash.Ref}.", "Drop Stash Error");
    }

    private async Task StashBranchFromViewAsync(GitStash stash)
    {
        if (!EnsureRepository()) return;
        var suggested = "stash-branch-" + stash.Index;
        var values = await ShowFormDialogAsync(
            "Create Branch From Stash",
            $"Create a new branch from the base of {stash.Ref}, apply the stash there, and remove the stash if it applies cleanly.",
            [new GitFormField("name", "New branch name", suggested)],
            "Create Branch",
            KodoIcons.Branch,
            warning: "Git removes the stash after a successful restore. If restoring conflicts, the stash is kept.");
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.StashBranchAsync(name, stash.Ref, ct), $"Created branch {name} from {stash.Ref}.", "Stash Branch Error");
    }

    private async Task ShowStashDiffAsync(GitStash stash)
    {
        if (!EnsureRepository()) return;
        try
        {
            var patch = string.Equals(stash.Ref, _selectedStashRef, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(_stashPatch)
                ? _stashPatch
                : await _repository!.GetStashPatchAsync(stash.Ref, stash.HasUntracked, _lifetime?.Token ?? CancellationToken.None);
            await OpenDiffPreviewAsync(
                $"stash|{stash.Ref}|diff|{stash.HasUntracked}",
                ".diff",
                $"stash-{stash.Index}-diff",
                $"Stash {stash.Ref} Diff",
                string.IsNullOrWhiteSpace(patch) ? "No textual diff is available." : patch,
                workspacePath: _repositoryRoot);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Stash Diff Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task ShowStashCompareAsync(GitStash stash)
    {
        if (!EnsureRepository()) return;
        try
        {
            var diff = await _repository!.CompareStashToWorktreeAsync(stash.Ref, _lifetime?.Token ?? CancellationToken.None);
            await OpenDiffPreviewAsync(
                $"stash|{stash.Ref}|worktree",
                ".diff",
                $"stash-{stash.Index}-compare",
                $"Stash {stash.Ref} vs Working Tree",
                string.IsNullOrWhiteSpace(diff) ? "No differences." : diff,
                workspacePath: _repositoryRoot);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Stash Compare Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task OpenStashedFileAsync(GitStash stash, GitChangedFile file)
    {
        if (!EnsureRepository() || _window is null) return;
        try
        {
            var content = await _repository!.ShowFileAtRevisionAsync(stash.Ref, file.Path, _lifetime?.Token ?? CancellationToken.None);
            var extension = Path.GetExtension(file.Path);
            if (string.IsNullOrWhiteSpace(extension)) extension = ".diff";
            var sourcePath = string.IsNullOrWhiteSpace(_repositoryRoot) ? null : Path.Combine(_repositoryRoot, file.Path);
            await OpenDiffPreviewAsync(
                $"stash-file|{stash.Ref}|{file.Path}",
                extension,
                $"stash-{stash.Index}-{Path.GetFileName(file.Path)}",
                $"{file.Path} ({stash.Ref})",
                content,
                sourcePath: sourcePath,
                workspacePath: _repositoryRoot);
            _window.ShowEditorPage();
            SetStatus($"Opened {file.Path} from {stash.Ref} in a temporary read-only copy. The working tree was not changed.");
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Open Stashed File Error", ex.Error); }
        catch (Exception ex) { SetStatus($"Could not open the stashed file: {ex.Message}"); }
    }

    private async Task ShowAddRemoteDialogAsync()
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Add Remote",
            "Add a remote repository.",
            [
                new GitFormField("name", "Remote name", "origin", "origin"),
                new GitFormField("fetch", "Fetch URL", string.Empty, "https://... or git@..."),
                new GitFormField("push", "Push URL (optional)", string.Empty, "Leave empty to use the fetch URL")
            ],
            "Add Remote",
            KodoIcons.Plus);
        if (values is null) return;
        var name = FormValue(values, "name");
        var fetch = FormValue(values, "fetch");
        var push = FormValue(values, "push");
        if (name.Length == 0 || fetch.Length == 0) { SetStatus("Enter a remote name and URL."); return; }
        await RunRepositoryOperationAsync(async ct =>
        {
            var result = await _repository!.AddRemoteAsync(name, fetch, ct);
            if (!result.Success || push.Length == 0) return result;
            return await _repository.SetRemoteUrlAsync(name, push, true, ct);
        }, $"Added remote {name}.", "Add Remote Error");
    }

    private async Task ShowEditRemoteDialogAsync(GitRemote remote)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Edit Remote URLs",
            $"Edit remote '{remote.Name}'.",
            [
                new GitFormField("fetch", "Fetch URL", remote.FetchUrl),
                new GitFormField("push", "Push URL", remote.PushUrl)
            ],
            "Save Remote",
            KodoIcons.Pencil);
        if (values is null) return;
        var fetch = FormValue(values, "fetch");
        var push = FormValue(values, "push");
        if (fetch.Length == 0) { SetStatus("Enter a fetch URL."); return; }
        await RunRepositoryOperationAsync(async ct =>
        {
            var result = await _repository!.SetRemoteUrlAsync(remote.Name, fetch, false, ct);
            if (!result.Success || push.Length == 0 || string.Equals(push, fetch, StringComparison.Ordinal)) return result;
            return await _repository.SetRemoteUrlAsync(remote.Name, push, true, ct);
        }, "Remote URLs updated.", "Edit Remote Error");
    }

    private async Task ShowRenameRemoteDialogAsync(GitRemote remote)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Rename Remote",
            $"Rename remote '{remote.Name}'. Remote-tracking branch names and upstream settings are updated by Git.",
            [new GitFormField("name", "New remote name", remote.Name)],
            "Rename",
            KodoIcons.Pencil);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a remote name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.RenameRemoteAsync(remote.Name, name, ct), $"Renamed remote to {name}.", "Rename Remote Error");
    }

    private async Task RemoveRemoteFromViewAsync(GitRemote remote)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Remove Remote", $"Remove remote '{remote.Name}'? Remote-tracking branches for this remote are removed. The remote server is not changed.", "Remove Remote", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.RemoveRemoteAsync(remote.Name, ct), $"Removed remote {remote.Name}.", "Remove Remote Error");
    }

    private async Task FetchRemoteFromViewAsync(GitRemote remote)
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.FetchAsync(remote.Name, false, null, false, false, ct), $"Fetched from {remote.Name}.", "Fetch Error", network: true);
    }

    private async Task FetchAllRemotesFromViewAsync()
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.FetchAsync(null, true, null, false, true, ct), "Fetched all remotes and pruned stale refs.", "Fetch Error", network: true);
    }

    private async Task ShowFetchBranchDialogAsync(GitRemote remote)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Fetch From Remote",
            $"Fetch specific branches or tags from '{remote.Name}'.",
            [
                new GitFormField("branch", "Branch or refspec (optional)", string.Empty, "main or refs/heads/main:refs/remotes/origin/main"),
                new GitFormField("prune", "Prune stale remote-tracking refs (--prune)", IsCheckBox: true),
                new GitFormField("tags", "Also fetch tags (--tags)", IsCheckBox: true)
            ],
            "Fetch",
            KodoIcons.CloudArrowDown);
        if (values is null) return;
        var branch = FormValue(values, "branch");
        await RunRepositoryOperationAsync(ct => _repository!.FetchAsync(remote.Name, FormBool(values, "prune"), branch.Length == 0 ? null : branch, FormBool(values, "tags"), false, ct), $"Fetched from {remote.Name}.", "Fetch Error", network: true);
    }

    private async Task PruneRemoteFromViewAsync(GitRemote remote)
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.PruneRemoteAsync(remote.Name, ct), $"Pruned stale refs for {remote.Name}.", "Prune Error", network: true);
    }

    private async Task ShowPullDialogAsync()
    {
        if (!EnsureRepository()) return;
        var defaultRemote = _viewRemotes.FirstOrDefault(r => string.Equals(r.Name, "origin", StringComparison.Ordinal))?.Name ?? _viewRemotes.FirstOrDefault()?.Name ?? string.Empty;
        var values = await ShowFormDialogAsync(
            "Pull",
            "Fetch from a remote and integrate its changes into the current branch.",
            [
                new GitFormField("remote", "Remote (optional)", defaultRemote, "origin"),
                new GitFormField("branch", "Branch (optional)", string.Empty, "current upstream branch"),
                new GitFormField("ffOnly", "Fast-forward only", IsCheckBox: true, Help: "Refuses to merge when the branch has diverged."),
                new GitFormField("rebase", "Rebase local commits onto the upstream changes", IsCheckBox: true)
            ],
            "Pull",
            KodoIcons.ArrowDownLine,
            warning: "Pull modifies your current branch. If conflicts occur, resolve them and use Continue or Abort in the operation banner.");
        if (values is null) return;
        var ffOnly = FormBool(values, "ffOnly");
        var rebase = FormBool(values, "rebase");
        if (ffOnly && rebase) { SetStatus("Choose either fast-forward only or rebase, not both."); return; }
        var options = new GitPullOptions(FormValue(values, "remote"), FormValue(values, "branch"), rebase, ffOnly);
        await RunRepositoryOperationAsync(ct => _repository!.PullAsync(options, ct), "Pulled changes.", "Pull Error", network: true);
    }

    private async Task ShowPushDialogAsync(string? remoteName = null)
    {
        if (!EnsureRepository()) return;
        var defaultRemote = !string.IsNullOrWhiteSpace(remoteName)
            ? remoteName!
            : _viewRemotes.FirstOrDefault(r => string.Equals(r.Name, "origin", StringComparison.Ordinal))?.Name ?? _viewRemotes.FirstOrDefault()?.Name ?? "origin";
        var currentBranch = _snapshot?.IsDetached == true ? string.Empty : _snapshot?.Branch ?? string.Empty;
        var values = await ShowFormDialogAsync(
            "Push",
            "Push commits, branches, or tags to a remote.",
            [
                new GitFormField("remote", "Remote", defaultRemote, "origin"),
                new GitFormField("branch", "Branch or remote branch to delete", currentBranch, "current branch"),
                new GitFormField("upstream", "Set upstream tracking (-u)", IsCheckBox: true),
                new GitFormField("tags", "Also push all tags (--tags)", IsCheckBox: true),
                new GitFormField("lease", "Force with lease (--force-with-lease)", IsCheckBox: true, Help: "Replaces remote history only if the remote ref matches what you last fetched."),
                new GitFormField("force", "Force push (--force)", IsCheckBox: true, Help: "Dangerous: can overwrite remote history and other people's work."),
                new GitFormField("delete", "Delete the remote branch named above", IsCheckBox: true)
            ],
            "Push",
            KodoIcons.CloudArrowUp,
            warning: "Pushing changes the remote repository. Force options rewrite remote history. Git never bypasses rejection checks unless you choose a force option.");
        if (values is null) return;
        var remote = FormValue(values, "remote");
        var branch = FormValue(values, "branch");
        var forceWithLease = FormBool(values, "lease");
        var force = FormBool(values, "force");
        var delete = FormBool(values, "delete");
        if (force && forceWithLease) { SetStatus("Choose either force-with-lease or force, not both."); return; }
        if (delete && (remote.Length == 0 || branch.Length == 0)) { SetStatus("Enter a remote and a remote branch to delete."); return; }
        if (delete)
        {
            var confirmedDelete = await ConfirmAsync("Delete Remote Branch", $"Delete remote branch '{branch}' on remote '{remote}'?", "Delete Remote Branch", danger: true);
            if (!confirmedDelete) return;
        }
        if (force || forceWithLease)
        {
            var title = force ? "Force Push" : "Force Push With Lease";
            var warning = force
                ? "This rewrites remote history and can overwrite other people's work. Use force-with-lease when possible."
                : "This replaces remote history if the remote ref still matches your last fetch. Fetch first to avoid overwriting newer work.";
            var confirmedForce = await ConfirmAsync(title, $"Push '{branch}' to '{remote}' using {(force ? "--force" : "--force-with-lease")}?", "Force Push", danger: true, warning: warning);
            if (!confirmedForce) return;
        }
        var options = new GitPushOptions(
            Remote: remote.Length == 0 ? null : remote,
            Branch: branch.Length == 0 ? null : branch,
            SetUpstream: FormBool(values, "upstream"),
            Tags: FormBool(values, "tags"),
            ForceWithLease: forceWithLease,
            Force: force,
            Delete: delete);
        await RunRepositoryOperationAsync(ct => _repository!.PushAsync(options, ct), delete ? "Remote branch deleted." : "Pushed changes.", "Push Error", network: true);
    }

    private async Task DeleteRemoteBranchAsync(GitRemote remote, string branchName)
    {
        await DeleteRemoteBranchWithConfirmAsync(remote.Name, branchName);
    }

    private async Task ShowCreateTagDialogAsync(string? target = null)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Create Tag",
            "Create a lightweight, annotated, or signed tag. Tags are not necessarily releases.",
            [
                new GitFormField("name", "Tag name", string.Empty, "v1.0.0"),
                new GitFormField("target", "Target revision", string.IsNullOrWhiteSpace(target) ? "HEAD" : target!, "Commit, branch, or tag"),
                new GitFormField("message", "Tag message", string.Empty, "Message for an annotated or signed tag", Multiline: true),
                new GitFormField("annotated", "Annotated tag (-a)", IsCheckBox: true, Help: "Stores a tagger, date, and message."),
                new GitFormField("signed", "Sign tag (-s)", IsCheckBox: true, Help: "Uses your Git signing configuration. Requires a message.")
            ],
            "Create Tag",
            KodoIcons.Tag);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a tag name."); return; }
        var message = values.TryGetValue("message", out var raw) ? raw : string.Empty;
        var signed = FormBool(values, "signed");
        var annotated = FormBool(values, "annotated") || signed || !string.IsNullOrWhiteSpace(message);
        if ((annotated || signed) && string.IsNullOrWhiteSpace(message))
        {
            SetStatus("Enter a tag message for an annotated or signed tag.");
            return;
        }
        await RunRepositoryOperationAsync(ct => _repository!.CreateTagAsync(name, message, annotated, signed, FormValue(values, "target"), ct), $"Created tag {name}.", "Create Tag Error");
    }

    private Task CreateTagForCommitDialogAsync(GitCommit commit) => ShowCreateTagDialogAsync(commit.Hash);

    private async Task FetchTagsFromViewAsync()
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.FetchTagsAsync(null, ct), "Fetched tags.", "Fetch Tags Error", network: true);
    }

    private async Task ShowPushTagsDialogAsync()
    {
        if (!EnsureRepository()) return;
        var defaultRemote = _viewRemotes.FirstOrDefault(r => string.Equals(r.Name, "origin", StringComparison.Ordinal))?.Name ?? _viewRemotes.FirstOrDefault()?.Name ?? "origin";
        var values = await ShowFormDialogAsync(
            "Push Tags",
            "Push one tag or all tags to a remote.",
            [
                new GitFormField("remote", "Remote", defaultRemote, "origin"),
                new GitFormField("tag", "Tag name (leave empty to push all tags)", string.Empty, "v1.0.0"),
                new GitFormField("all", "Push all tags explicitly", IsCheckBox: true)
            ],
            "Push Tags",
            KodoIcons.CloudArrowUp);
        if (values is null) return;
        var remote = FormValue(values, "remote");
        var tag = FormValue(values, "tag");
        var all = FormBool(values, "all");
        if (tag.Length > 0 && !all)
        {
            await RunRepositoryOperationAsync(ct => _repository!.PushTagAsync(remote.Length == 0 ? null : remote, tag, ct), $"Pushed tag {tag}.", "Push Tag Error", network: true);
            return;
        }
        if (!all && tag.Length == 0)
        {
            var confirmed = await ConfirmAsync("Push All Tags", $"Push every tag to '{(remote.Length == 0 ? "the configured remote" : remote)}'?", "Push All Tags", icon: KodoIcons.Tag);
            if (!confirmed) return;
        }
        await RunRepositoryOperationAsync(ct => _repository!.PushTagAsync(remote.Length == 0 ? null : remote, null, ct), "Pushed tags.", "Push Tags Error", network: true);
    }

    private async Task ShowTagActionsAsync(GitTag tag)
    {
        if (!EnsureRepository() || _window is null) return;
        var options = new List<GitActionOption>
        {
            new("View commit", "Open the commit patch for this tag in a read-only editor tab.", () => InspectTagCommitAsync(tag)),
            new("Compare with current HEAD", "Show commits and diff statistics between HEAD and this tag.", () => CompareWithHeadAsync(tag.Name)),
            new("Edit tag message...", "Recreate this tag as an annotated tag with a new message at the same target.", () => ShowEditTagMessageDialogAsync(tag)),
            new("Checkout tag (detached HEAD)", "Switch to this tag in detached HEAD state. Git stops if local changes would be overwritten.", () => CheckoutTagDetachedAsync(tag)),
            new("Create branch from tag...", "Create a local branch at this tag.", () => CreateBranchFromTagAsync(tag)),
            new("Push tag...", "Push this tag to a remote.", () => ShowPushSingleTagDialogAsync(tag)),
            new("Delete local tag...", "Delete this tag from this repository. Remote tags are not changed.", () => DeleteTagFromViewAsync(tag), Danger: true),
            new("Delete remote tag...", "Delete this tag from a remote repository.", () => ShowDeleteRemoteTagDialogAsync(tag), Danger: true),
            new("Copy tag name", "Copy the tag name.", async () =>
            {
                try { await TopLevel.GetTopLevel(_window)!.Clipboard!.SetTextAsync(tag.Name); } catch { }
                SetStatus("Tag name copied.");
            })
        };
        await ShowActionListDialogAsync(tag.Name, tag.IsAnnotated ? "Annotated tag actions." : "Lightweight tag actions.", options, KodoIcons.Tag);
    }

    private async Task InspectTagCommitAsync(GitTag tag)
    {
        if (!EnsureRepository()) return;
        try
        {
            var commits = await _repository!.GetLogAsync(new GitHistoryQuery(Limit: 1, Revision: tag.Name), _lifetime?.Token ?? CancellationToken.None);
            if (commits.Count > 0) await ShowCommitAsync(commits[0]);
            else
            {
                var patch = await _repository.GetCommitPatchAsync(tag.Name, _lifetime?.Token ?? CancellationToken.None);
                await OpenDiffPreviewAsync(
                    $"tag|{tag.Name}",
                    ".diff",
                    $"tag-{tag.Name}",
                    $"Tag {tag.Name}",
                    string.IsNullOrWhiteSpace(patch) ? tag.Message ?? "No details." : patch,
                    workspacePath: _repositoryRoot);
            }
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Tag Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task CheckoutTagDetachedAsync(GitTag tag)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Checkout Tag", $"Check out tag '{tag.Name}' in detached HEAD state?", "Checkout Tag", icon: KodoIcons.Tag);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.CheckoutDetachedAsync(tag.Name, ct), $"Checked out tag {tag.Name} (detached HEAD).", "Checkout Tag Error");
    }

    private async Task CreateBranchFromTagAsync(GitTag tag)
    {
        var suggested = tag.Name.Replace('/', '-');
        var values = await ShowFormDialogAsync(
            "Create Branch From Tag",
            $"Create a branch at tag '{tag.Name}'.",
            [
                new GitFormField("name", "Branch name", suggested),
                new GitFormField("checkout", "Switch to the new branch after creating it", IsCheckBox: true, IsChecked: true)
            ],
            "Create Branch",
            KodoIcons.Branch);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.BranchCreateAsync(name, tag.Name, FormBool(values, "checkout"), ct), $"Created branch {name}.", "Create Branch Error");
    }

    private async Task ShowPushSingleTagDialogAsync(GitTag tag)
    {
        var defaultRemote = _viewRemotes.FirstOrDefault(r => string.Equals(r.Name, "origin", StringComparison.Ordinal))?.Name ?? _viewRemotes.FirstOrDefault()?.Name ?? "origin";
        var values = await ShowFormDialogAsync(
            "Push Tag",
            $"Push tag '{tag.Name}'.",
            [new GitFormField("remote", "Remote", defaultRemote)],
            "Push Tag",
            KodoIcons.CloudArrowUp);
        if (values is null) return;
        var remote = FormValue(values, "remote");
        await RunRepositoryOperationAsync(ct => _repository!.PushTagAsync(remote.Length == 0 ? null : remote, tag.Name, ct), $"Pushed tag {tag.Name}.", "Push Tag Error", network: true);
    }

    private async Task ShowEditTagMessageDialogAsync(GitTag tag)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Edit Tag Message",
            $"Recreate tag '{tag.Name}' as an annotated tag at the same target with a new message.",
            [new GitFormField("message", "Tag message", tag.Message ?? string.Empty, Multiline: true)],
            "Recreate Tag",
            KodoIcons.Pencil,
            danger: true,
            warning: "Git cannot edit a tag message in place. Recreating replaces the local tag object. If the tag was pushed, force-push it only when you intend to replace the remote tag.");
        if (values is null) return;
        var message = values.TryGetValue("message", out var raw) ? raw : string.Empty;
        if (string.IsNullOrWhiteSpace(message)) { SetStatus("Enter a tag message."); return; }
        var confirmed = await ConfirmAsync("Confirm Tag Replacement", $"Replace local tag '{tag.Name}' with a new annotated tag? The old tag object will no longer be referenced by this tag name.", "Replace Tag", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.RecreateAnnotatedTagAsync(tag.Name, message, tag.Target, false, ct), $"Recreated tag {tag.Name} with a new message.", "Edit Tag Error");
    }

    private async Task DeleteTagFromViewAsync(GitTag tag)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Delete Tag", $"Delete local tag '{tag.Name}'?", "Delete Tag", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.DeleteTagAsync(tag.Name, ct), $"Deleted tag {tag.Name}.", "Delete Tag Error");
    }

    private async Task ShowDeleteRemoteTagDialogAsync(GitTag tag)
    {
        var defaultRemote = _viewRemotes.FirstOrDefault(r => string.Equals(r.Name, "origin", StringComparison.Ordinal))?.Name ?? _viewRemotes.FirstOrDefault()?.Name ?? "origin";
        var values = await ShowFormDialogAsync(
            "Delete Remote Tag",
            $"Delete tag '{tag.Name}' from a remote.",
            [new GitFormField("remote", "Remote", defaultRemote)],
            "Delete Remote Tag",
            KodoIcons.Trash,
            danger: true,
            warning: "This deletes the tag on the remote server. The local tag is not removed.");
        if (values is null) return;
        var remote = FormValue(values, "remote");
        if (remote.Length == 0) { SetStatus("Enter a remote."); return; }
        var confirmed = await ConfirmAsync("Confirm Remote Tag Deletion", $"Delete tag '{tag.Name}' from remote '{remote}'?", "Delete Remote Tag", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.DeleteRemoteTagAsync(remote, tag.Name, ct), $"Deleted remote tag {tag.Name}.", "Delete Remote Tag Error", network: true);
    }

    private async Task ShowAddWorktreeDialogAsync()
    {
        if (!EnsureRepository()) return;
        var suggested = Path.Combine(Path.GetDirectoryName(_repository!.Root) ?? _repository.Root, Path.GetFileName(_repository.Root) + "-worktree");
        var values = await ShowFormDialogAsync(
            "Add Worktree",
            "Create a linked working tree that shares this repository's Git data.",
            [
                new GitFormField("path", "Worktree path", suggested),
                new GitFormField("branch", "Branch name", string.Empty, "Existing branch, or new branch when checked below"),
                new GitFormField("create", "Create a new branch (-b)", IsCheckBox: true),
                new GitFormField("start", "Start point for new branch (optional)", "HEAD"),
                new GitFormField("detach", "Detach HEAD at start point", IsCheckBox: true)
            ],
            "Add Worktree",
            KodoIcons.FolderPlus);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a worktree path."); return; }
        var create = FormBool(values, "create");
        var detach = FormBool(values, "detach");
        var branch = FormValue(values, "branch");
        if (create && branch.Length == 0) { SetStatus("Enter a new branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.WorktreeAddAsync(path, branch.Length == 0 ? null : branch, create, FormValue(values, "start"), detach, ct), "Worktree added.", "Add Worktree Error");
    }

    private async Task PruneWorktreesFromViewAsync()
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.WorktreePruneAsync(ct), "Pruned stale worktree metadata.", "Prune Worktrees Error");
    }

    private async Task ToggleWorktreeLockFromViewAsync(GitWorktree worktree)
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.WorktreeLockAsync(worktree.Path, worktree.Locked, ct), worktree.Locked ? "Worktree unlocked." : "Worktree locked.", "Worktree Lock Error");
    }

    private async Task RemoveWorktreeFromViewAsync(GitWorktree worktree)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Remove Worktree",
            $"Remove the linked worktree at '{worktree.Path}'? The branch and commits are kept.",
            [new GitFormField("force", "Force removal and discard uncommitted worktree changes", IsCheckBox: true)],
            "Remove Worktree",
            KodoIcons.Trash,
            danger: true,
            warning: "Git refuses to remove a dirty worktree unless you choose force. Force removal permanently discards uncommitted files in that worktree.");
        if (values is null) return;
        var force = FormBool(values, "force");
        if (force)
        {
            var confirmed = await ConfirmAsync("Force Remove Worktree", $"Force remove '{worktree.Path}' and discard its uncommitted changes?", "Force Remove", danger: true);
            if (!confirmed) return;
        }
        await RunRepositoryOperationAsync(ct => _repository!.WorktreeRemoveAsync(worktree.Path, force, ct), "Worktree removed.", "Remove Worktree Error");
    }

    private async Task ShowAddSubmoduleDialogAsync()
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Add Submodule",
            "Add a Git repository as a submodule.",
            [
                new GitFormField("url", "Repository URL"),
                new GitFormField("path", "Path in this repository", string.Empty, "libs/example"),
                new GitFormField("recursive", "Clone recursively", IsCheckBox: true, IsChecked: true)
            ],
            "Add Submodule",
            KodoIcons.FolderPlus);
        if (values is null) return;
        var url = FormValue(values, "url");
        var path = FormValue(values, "path");
        if (url.Length == 0 || path.Length == 0) { SetStatus("Enter a URL and path."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.SubmoduleAddAsync(url, path, FormBool(values, "recursive"), ct), "Submodule added.", "Add Submodule Error", network: true);
    }

    private async Task SubmoduleUpdateFromViewAsync(GitSubmodule? submodule)
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.SubmoduleUpdateAsync(submodule?.Path, true, true, false, ct), "Submodules updated.", "Update Submodule Error", network: true);
    }

    private async Task SubmoduleSyncFromViewAsync(GitSubmodule submodule)
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.SubmoduleSyncAsync(submodule.Path, ct), "Submodule URL synchronized.", "Sync Submodule Error");
    }

    private async Task SubmoduleDeinitFromViewAsync(GitSubmodule submodule)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Deinitialize Submodule", $"Deinitialize submodule '{submodule.Path}'? Git removes the submodule's working tree files and unregisters it from the index until it is updated again.", "Deinitialize", danger: true, warning: "Uncommitted commits or files inside the submodule may be lost unless they are pushed to its remote.");
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.SubmoduleDeinitAsync(submodule.Path, true, ct), "Submodule deinitialized.", "Deinitialize Submodule Error");
    }

    private Task BisectMarkFromViewAsync(string state)
    {
        if (!EnsureRepository()) return Task.CompletedTask;
        return RunRepositoryOperationAsync(async ct =>
        {
            var result = await _repository!.BisectMarkAsync(state, ct);
            if (result.Success && result.Output.Contains("first bad commit", StringComparison.OrdinalIgnoreCase))
                SetStatus($"Bisect finished: {result.Output.Trim()}");
            return result;
        }, $"Marked current revision as {state}.", "Bisect Error");
    }

    private async Task ResetBisectFromViewAsync()
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Reset Bisect", "End the bisect session and return to the original branch and revision?", "Reset Bisect", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.BisectResetAsync(ct), "Bisect session ended.", "Reset Bisect Error");
    }

    private async Task ShowBisectDialogAsync()
    {
        if (!EnsureRepository()) return;
        if (_operationState.Kind == GitOperationKind.Bisect)
        {
            string info;
            try
            {
                info = await _repository!.GetBisectInfoAsync(_lifetime?.Token ?? CancellationToken.None);
            }
            catch (GitCommandException ex)
            {
                await ShowGitErrorAsync("Bisect Error", ex.Error);
                return;
            }
            await ShowActionListDialogAsync("Bisect Session", info, [
                new GitActionOption("Mark current revision good", "Run git bisect good.", () => BisectMarkFromViewAsync("good")),
                new GitActionOption("Mark current revision bad", "Run git bisect bad.", () => BisectMarkFromViewAsync("bad")),
                new GitActionOption("Skip current revision", "Run git bisect skip.", () => BisectMarkFromViewAsync("skip")),
                new GitActionOption("Inspect current revision", "Open commit details for the checked out revision.", () => InspectCurrentHeadAsync()),
                new GitActionOption("Reset bisect", "Run git bisect reset and return to the original branch.", ResetBisectFromViewAsync, Danger: true)
            ], KodoIcons.Magnifier);
            return;
        }
        var values = await ShowFormDialogAsync(
            "Start Bisect",
            "Find the commit that introduced a problem. Git checks out revisions between the known good and bad revisions. Mark each midpoint as good or bad until Git reports the first bad commit.",
            [
                new GitFormField("bad", "Known bad revision", "HEAD", "Branch, tag, or commit"),
                new GitFormField("good", "Known good revision(s)", string.Empty, "One revision, or separate several with commas", Multiline: false)
            ],
            "Start Bisect",
            KodoIcons.Magnifier,
            warning: "Bisect checks out intermediate commits. Keep uncommitted work stashed or committed first.");
        if (values is null) return;
        var bad = FormValue(values, "bad");
        if (bad.Length == 0) { SetStatus("Enter a bad revision."); return; }
        var goods = FormValue(values, "good").Split([',', ' ', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        await RunRepositoryOperationAsync(ct => _repository!.BisectStartAsync(bad, goods, ct), "Bisect started.", "Start Bisect Error");
    }

    private async Task InspectCurrentHeadAsync()
    {
        if (!EnsureRepository()) return;
        try
        {
            var commits = await _repository!.GetLogAsync(new GitHistoryQuery(Limit: 1, Revision: "HEAD"), _lifetime?.Token ?? CancellationToken.None);
            if (commits.Count > 0) await ShowCommitAsync(commits[0]);
            else SetStatus("No current commit to inspect.");
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Commit Error", ex.Error); }
    }

    private async Task ContinueOperationFromViewAsync(GitOperationKind kind)
    {
        if (!EnsureRepository()) return;
        await RunRepositoryOperationAsync(ct => _repository!.ContinueOperationAsync(kind, ct), "Operation continued.", "Continue Error");
    }

    private async Task SkipOperationFromViewAsync(GitOperationKind kind)
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Skip Current Commit", "Skip the current commit and continue the operation? The skipped changes are left for Git to undo in this step.", "Skip", icon: KodoIcons.ArrowUturnLeft);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.SkipOperationAsync(kind, ct), "Current commit skipped.", "Skip Error");
    }

    private async Task AbortOperationFromViewAsync(GitOperationKind kind, bool confirm)
    {
        if (!EnsureRepository()) return;
        if (confirm)
        {
            var confirmed = await ConfirmAsync("Abort Operation", $"Abort the in-progress {kind.ToString().ToLowerInvariant()} operation? Git returns to the state before the operation started. Conflict resolutions made during the operation may be discarded.", "Abort Operation", danger: true);
            if (!confirmed) return;
        }
        await RunRepositoryOperationAsync(ct => _repository!.AbortOperationAsync(kind, ct), "Operation aborted.", "Abort Error");
    }

    private async Task ShowReflogDialogAsync()
    {
        if (!EnsureRepository()) return;
        List<GitReflogEntry> entries;
        try
        {
            entries = await _repository!.GetReflogAsync(150, null, _lifetime?.Token ?? CancellationToken.None);
        }
        catch (GitCommandException ex)
        {
            await ShowGitErrorAsync("Reflog Error", ex.Error);
            return;
        }
        if (entries.Count == 0)
        {
            await ShowInfoDialogAsync("Reflog", "The reflog is empty.", 560, 300, KodoIcons.ArrowUturnLeft);
            return;
        }
        var options = entries.Select(entry => new GitActionOption(
            $"{entry.Selector}  {entry.ShortHash}",
            $"{entry.Date} · {entry.Author}{Environment.NewLine}{entry.Action}",
            () => ShowReflogEntryActionsAsync(entry)
        )).ToList();
        await ShowActionListDialogAsync("Reflog", "Choose a reflog entry to inspect it or recover work from it. Reflog entries are local and can expire.", options, KodoIcons.ArrowUturnLeft);
    }

    private async Task ShowReflogEntryActionsAsync(GitReflogEntry entry)
    {
        await ShowActionListDialogAsync($"Reflog {entry.ShortHash}", $"{entry.Action}{Environment.NewLine}{entry.Date} · {entry.Author}", [
            new GitActionOption("View commit", "Open the commit patch for this entry in a read-only editor tab.", () => InspectCommitByHashAsync(entry.Hash)),
            new GitActionOption("Recover a branch at this commit...", "Move or create a branch pointing to this commit. If it is the current branch, Git resets it and the working tree with --hard.", () => RecoverBranchFromReflogAsync(entry)),
            new GitActionOption("Create a new branch here...", "Create a new branch at this commit without moving the current branch.", () => CreateBranchAtReflogEntryAsync(entry)),
            new GitActionOption("Checkout detached", "Check out this commit in detached HEAD state.", () => CheckoutCommitDetachedAsync(entry.Hash)),
            new GitActionOption("Copy hash", "Copy the full commit hash.", async () =>
            {
                try { await TopLevel.GetTopLevel(_window)!.Clipboard!.SetTextAsync(entry.Hash); } catch { }
                SetStatus("Hash copied.");
            })
        ], KodoIcons.ArrowUturnLeft);
    }

    private async Task InspectCommitByHashAsync(string hash)
    {
        if (!EnsureRepository()) return;
        try
        {
            var commits = await _repository!.GetLogAsync(new GitHistoryQuery(Limit: 1, Revision: hash), _lifetime?.Token ?? CancellationToken.None);
            if (commits.Count > 0) await ShowCommitAsync(commits[0]);
            else await InspectTagCommitAsync(new GitTag(hash[..Math.Min(7, hash.Length)], false, hash, hash, null, null, null));
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Commit Error", ex.Error); }
    }

    private async Task RecoverBranchFromReflogAsync(GitReflogEntry entry)
    {
        if (!EnsureRepository()) return;
        var currentBranch = _snapshot?.IsDetached == true ? "HEAD" : _snapshot?.Branch ?? "main";
        var values = await ShowFormDialogAsync(
            "Recover Branch",
            $"Move or create a branch at commit {entry.ShortHash} from the reflog.",
            [new GitFormField("branch", "Branch name", currentBranch)],
            "Recover Branch",
            KodoIcons.ArrowUturnLeft,
            danger: true,
            warning: "If this is the current branch, Git runs reset --hard to move it. Uncommitted changes and untracked files? Tracked changes can be lost. Use Create a new branch here if you want a safer recovery.");
        if (values is null) return;
        var branch = FormValue(values, "branch");
        if (branch.Length == 0) { SetStatus("Enter a branch name."); return; }
        var isCurrent = _snapshot is { IsDetached: false } && string.Equals(branch, _snapshot.Branch, StringComparison.Ordinal);
        if (isCurrent)
        {
            var confirmed = await ConfirmAsync("Reset Current Branch From Reflog", $"Reset current branch '{branch}' to {entry.ShortHash} with --hard? Uncommitted changes to tracked files will be lost.", "Reset Branch", danger: true);
            if (!confirmed) return;
        }
        await RunRepositoryOperationAsync(ct => _repository!.RecoverBranchAsync(branch, entry.Hash, ct), $"Recovered branch {branch} at {entry.ShortHash}.", "Recover Branch Error");
    }

    private async Task CreateBranchAtReflogEntryAsync(GitReflogEntry entry)
    {
        if (!EnsureRepository()) return;
        var values = await ShowFormDialogAsync(
            "Create Branch From Reflog",
            $"Create a new branch at reflog commit {entry.ShortHash}.",
            [new GitFormField("name", "Branch name", "recovered-" + entry.ShortHash)],
            "Create Branch",
            KodoIcons.Branch);
        if (values is null) return;
        var name = FormValue(values, "name");
        if (name.Length == 0) { SetStatus("Enter a branch name."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.CreateBranchAtAsync(name, entry.Hash, ct), $"Created branch {name}.", "Create Branch Error");
    }

    private async Task ShowConfigDialogAsync()
    {
        if (!EnsureRepository()) return;
        await ShowActionListDialogAsync("Git Configuration", "Inspect system, global, local, and worktree configuration. Secret-looking values and URL credentials are masked.", [
            new GitActionOption("Inspect all configuration", "Show configuration entries with their scope, origin, key, and redacted value.", () => ShowAllConfigAsync()),
            new GitActionOption("Show aliases", "List configured Git aliases.", () => ShowConfigAliasesAsync()),
            new GitActionOption("Show signing and credential helpers", "Show configured signing, credential helper, and hooks path settings.", () => ShowSigningSummaryAsync()),
            new GitActionOption("Set local configuration value...", "Write a value to this repository's .git/config.", () => ShowSetConfigDialogAsync("local")),
            new GitActionOption("Set global configuration value...", "Write a value to your user-wide Git configuration. Affects all repositories.", () => ShowSetConfigDialogAsync("global"), Danger: true),
            new GitActionOption("Set worktree configuration value...", "Write a value to this worktree's configuration.", () => ShowSetConfigDialogAsync("worktree")),
            new GitActionOption("Unset local configuration value...", "Remove a key from this repository's .git/config.", () => ShowUnsetConfigDialogAsync("local")),
            new GitActionOption("Unset global configuration value...", "Remove a key from your user-wide Git configuration. Affects all repositories.", () => ShowUnsetConfigDialogAsync("global"), Danger: true)
        ], KodoIcons.Gear);
    }

    private async Task ShowAllConfigAsync()
    {
        if (!EnsureRepository()) return;
        try
        {
            var entries = await _repository!.GetConfigAsync(_lifetime?.Token ?? CancellationToken.None);
            var text = string.Join(Environment.NewLine, entries
                .OrderBy(e => e.Scope, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .Select(e => $"[{e.Scope}] {e.Key} = {e.DisplayValue}    ({e.Origin})"));
            await ShowInfoDialogAsync("Git Configuration", string.IsNullOrWhiteSpace(text) ? "No configuration entries." : text, 860, 650, KodoIcons.Gear, "Values that look like credentials or tokens are masked. URL credentials are masked.");
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Configuration Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task ShowConfigAliasesAsync()
    {
        if (!EnsureRepository()) return;
        try
        {
            var entries = (await _repository!.GetConfigAsync(_lifetime?.Token ?? CancellationToken.None))
                .Where(e => e.Key.StartsWith("alias.", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var text = entries.Count == 0 ? "No aliases are configured." : string.Join(Environment.NewLine, entries.Select(e => $"{e.Key[(e.Key.IndexOf('.') + 1)..]} = {e.DisplayValue}    [{e.Scope}]"));
            await ShowInfoDialogAsync("Git Aliases", text, 700, 500, KodoIcons.CommandLine);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Configuration Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task ShowSigningSummaryAsync()
    {
        if (!EnsureRepository()) return;
        try
        {
            var summary = await _repository!.GetSigningSummaryAsync(_lifetime?.Token ?? CancellationToken.None);
            await ShowInfoDialogAsync("Signing and Credentials", summary, 700, 420, KodoIcons.Keyboard);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Configuration Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task ShowSetConfigDialogAsync(string scope)
    {
        var isGlobal = string.Equals(scope, "global", StringComparison.Ordinal);
        var values = await ShowFormDialogAsync(
            "Set Git Configuration",
            $"Set a {scope} configuration value.",
            [
                new GitFormField("key", "Configuration key", string.Empty, "user.name"),
                new GitFormField("value", "Value", string.Empty, "New value")
            ],
            "Set Value",
            KodoIcons.Gear,
            danger: isGlobal,
            warning: isGlobal ? "This changes your user-wide Git configuration for every repository." : null);
        if (values is null) return;
        var key = FormValue(values, "key");
        var value = values.TryGetValue("value", out var raw) ? raw : string.Empty;
        if (key.Length == 0) { SetStatus("Enter a configuration key."); return; }
        if (isGlobal)
        {
            var confirmed = await ConfirmAsync("Change Global Git Configuration", $"Set {key} in your global Git configuration? This affects every repository for this user.", "Change Global Configuration", danger: true);
            if (!confirmed) return;
        }
        var result = await _repository!.SetConfigAsync(scope, key, value, _lifetime?.Token ?? CancellationToken.None);
        if (!result.Success)
        {
            await ShowGitErrorAsync("Configuration Error", GitErrorClassifier.Classify(result));
            return;
        }
        SetStatus($"Set {key} in {scope} configuration.");
        _lastSignature = string.Empty;
    }

    private async Task ShowUnsetConfigDialogAsync(string scope)
    {
        var isGlobal = string.Equals(scope, "global", StringComparison.Ordinal);
        var values = await ShowFormDialogAsync(
            "Unset Git Configuration",
            $"Remove a key from {scope} configuration.",
            [new GitFormField("key", "Configuration key", string.Empty, "user.signingkey")],
            "Unset Value",
            KodoIcons.Trash,
            danger: true,
            warning: isGlobal ? "This changes your user-wide Git configuration for every repository." : "This removes the key from this repository's configuration.");
        if (values is null) return;
        var key = FormValue(values, "key");
        if (key.Length == 0) { SetStatus("Enter a configuration key."); return; }
        if (isGlobal)
        {
            var confirmed = await ConfirmAsync("Change Global Git Configuration", $"Remove {key} from your global Git configuration? This affects every repository for this user.", "Change Global Configuration", danger: true);
            if (!confirmed) return;
        }
        var result = await _repository!.UnsetConfigAsync(scope, key, _lifetime?.Token ?? CancellationToken.None);
        if (!result.Success)
        {
            await ShowGitErrorAsync("Configuration Error", GitErrorClassifier.Classify(result));
            return;
        }
        SetStatus($"Removed {key} from {scope} configuration.");
    }

    private async Task ShowHooksDialogAsync()
    {
        if (!EnsureRepository()) return;
        List<GitHookInfo> hooks;
        string summary;
        try
        {
            hooks = await _repository!.GetHooksAsync(_lifetime?.Token ?? CancellationToken.None);
            summary = await _repository.GetSigningSummaryAsync(_lifetime?.Token ?? CancellationToken.None);
        }
        catch (GitCommandException ex)
        {
            await ShowGitErrorAsync("Hooks Error", ex.Error);
            return;
        }
        var options = new List<GitActionOption>
        {
            new("Show signing, credentials, and hooks path", "Display configured signing, credential helper, and hooks path values.", async () => await ShowInfoDialogAsync("Signing and Credentials", summary, 700, 420, KodoIcons.Keyboard))
        };
        if (hooks.Count == 0)
            options.Add(new GitActionOption("Show active hooks", "No active hooks were found. Git uses .git/hooks or core.hooksPath.", async () => await ShowInfoDialogAsync("Active Hooks", "No active hooks were found. Sample hook files ending in .sample are ignored.", 640, 320, KodoIcons.Keyboard)));
        else
        {
            options.Add(new GitActionOption("Show active hooks", "List active hook files, paths, and scopes.", async () =>
            {
                var text = string.Join(Environment.NewLine, hooks.Select(h => $"{h.Name}  [{h.Scope}]{(h.IsExecutable ? string.Empty : "  (not executable)")}{Environment.NewLine}  {h.Path}"));
                await ShowInfoDialogAsync("Active Hooks", text, 760, 480, KodoIcons.Keyboard);
            }));
            foreach (var hook in hooks.Take(20))
            {
                var captured = hook;
                options.Add(new GitActionOption($"Open hook: {hook.Name}", $"Open {hook.Path} in the editor to inspect or edit it. Git runs this hook automatically.", () => OpenHookFileAsync(captured)));
            }
        }
        await ShowActionListDialogAsync("Hooks and Signing", "Inspect configured hooks, signing, and credential helpers. Kodo does not change your configuration automatically.", options, KodoIcons.Keyboard);
    }

    private async Task OpenHookFileAsync(GitHookInfo hook)
    {
        if (_window is null) return;
        try
        {
            await _window.OpenFileFromPathAsync(hook.Path);
            _window.ShowEditorPage();
            SetStatus($"Opened hook {hook.Name}. Save the file to keep changes; ensure it stays executable on Unix.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open hook: {ex.Message}");
        }
    }

    private async Task ShowDiagnosticsDialogAsync()
    {
        if (!EnsureRepository()) return;
        await ShowActionListDialogAsync("Git Diagnostics", "Inspect the Git environment and repository integrity. Diagnostics report problems; they do not repair them automatically.", [
            new GitActionOption("Version and environment", "Show the installed Git version, repository paths, branch, and exec path.", ShowGitEnvironmentInfoAsync),
            new GitActionOption("Run integrity check (git fsck --full)", "Check object storage and refs, and show object counts. This can take time on large repositories.", RunDiagnosticsActionAsync),
            new GitActionOption("Run garbage collection (git gc)", "Pack loose objects and run routine repository maintenance. This rewrites object storage but does not change commits.", () => RunGcActionAsync())
        ], KodoIcons.InformationCircle);
    }

    private async Task ShowGitEnvironmentInfoAsync()
    {
        try
        {
            var info = await _repository!.GetEnvironmentInfoAsync(_lifetime?.Token ?? CancellationToken.None);
            await ShowInfoDialogAsync("Git Environment", info, 720, 460, KodoIcons.InformationCircle);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Git Environment Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task RunDiagnosticsActionAsync()
    {
        if (!EnsureRepository() || _repository is null) return;
        SetStatus("Running Git diagnostics...");
        try
        {
            var text = await _repository.RunDiagnosticsAsync(_lifetime?.Token ?? CancellationToken.None);
            await ShowInfoDialogAsync("Git Diagnostics", text, 880, 650, KodoIcons.InformationCircle, "Problems reported here are not repaired automatically. Review the output before running maintenance.");
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Diagnostics Error", ex.Error); }
        catch (OperationCanceledException) { }
        finally
        {
            if (!_operationRunning) SetStatus("Ready");
        }
    }

    private async Task RunGcActionAsync()
    {
        if (!EnsureRepository()) return;
        var confirmed = await ConfirmAsync("Run Git Garbage Collection", "Run git gc? Git packs objects and removes unreachable loose objects after its normal safety checks. Do not run it if another Git process is using the repository.", "Run git gc", icon: KodoIcons.ArchiveBox);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.RunGcAsync(false, ct), "Git garbage collection finished.", "Git GC Error");
    }

    private async Task ShowPatchBundleDialogAsync()
    {
        if (!EnsureRepository()) return;
        await ShowActionListDialogAsync("Patches and Bundles", "Patches carry changes as text and usually modify files or commits. Bundles carry Git objects and are imported by fetching. Preview checks only read state.", [
            new GitActionOption("Export working tree diff to a patch...", "Save git diff against a revision (default HEAD) to a patch file.", ExportDiffPatchFromViewAsync),
            new GitActionOption("Export commit or range as format-patch...", "Save one commit or a commit range as a mailbox patch file.", ExportFormatPatchFromViewAsync),
            new GitActionOption("Preview patch (check only)...", "Run git apply --check on a patch file without changing files.", PreviewPatchFromViewAsync),
            new GitActionOption("Apply patch to working tree or index...", "Apply a patch file with optional --cached, --reverse, and --3way.", ApplyPatchFromViewAsync),
            new GitActionOption("Apply mailbox patch with git am...", "Apply a format-patch email file and create commits from it. Conflicts can pause git am.", ApplyMailboxPatchFromViewAsync),
            new GitActionOption("Create bundle...", "Write commits and refs to a Git bundle file.", CreateBundleFromViewAsync),
            new GitActionOption("Verify bundle...", "Check that a bundle is valid for this repository.", VerifyBundleFromViewAsync),
            new GitActionOption("List bundle heads...", "Show refs stored in a bundle file.", ListBundleHeadsFromViewAsync),
            new GitActionOption("Fetch from bundle...", "Import refs from a bundle file into this repository.", FetchBundleFromViewAsync)
        ], KodoIcons.Archive);
    }

    private async Task ExportDiffPatchFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Export Diff Patch",
            "Write git diff output to a patch file. With HEAD this includes staged and unstaged changes to tracked files.",
            [
                new GitFormField("revision", "Revision to compare against", "HEAD", "HEAD, commit hash, branch, or tag"),
                new GitFormField("path", "Patch file path", DefaultExportPath("working-tree.patch"))
            ],
            "Export Patch",
            KodoIcons.DocumentText);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a patch file path."); return; }
        try
        {
            var content = await _repository!.GeneratePatchAsync(FormValue(values, "revision"), false, _lifetime?.Token ?? CancellationToken.None);
            await WriteExportFileAsync(path, content);
            SetStatus($"Patch saved to {path}.");
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Export Patch Error", ex.Error); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetStatus($"Could not save patch: {ex.Message}"); }
    }

    private async Task ExportFormatPatchFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Export Format Patch",
            "Write git format-patch output for one commit or a commit range such as A..B.",
            [
                new GitFormField("revision", "Commit or range", "HEAD", "HEAD, commit hash, or A..B"),
                new GitFormField("path", "Patch file path", DefaultExportPath("commit.patch"))
            ],
            "Export Patch",
            KodoIcons.DocumentText);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a patch file path."); return; }
        try
        {
            var content = await _repository!.GeneratePatchAsync(FormValue(values, "revision"), true, _lifetime?.Token ?? CancellationToken.None);
            await WriteExportFileAsync(path, content);
            SetStatus($"Format patch saved to {path}.");
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Export Patch Error", ex.Error); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetStatus($"Could not save patch: {ex.Message}"); }
    }

    private async Task PreviewPatchFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Preview Patch",
            "Run git apply --check --verbose on a patch file. This does not change the repository.",
            [new GitFormField("path", "Patch file path")],
            "Check Patch",
            KodoIcons.DocumentText);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a patch file path."); return; }
        var result = await _repository!.CheckPatchFileAsync(path, _lifetime?.Token ?? CancellationToken.None);
        var output = result.Success
            ? "The patch applies cleanly.\n\n" + result.Output
            : (result.Error.Trim().Length > 0 ? result.Error : result.Output);
        await ShowInfoDialogAsync("Patch Check", output.Trim(), 760, 500, KodoIcons.DocumentText, $"Exit status: {result.ExitCode}");
    }

    private async Task ApplyPatchFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Apply Patch",
            "Apply a patch file to the working tree or index.",
            [
                new GitFormField("path", "Patch file path"),
                new GitFormField("cached", "Apply to index only (--cached)", IsCheckBox: true),
                new GitFormField("reverse", "Reverse patch (--reverse)", IsCheckBox: true),
                new GitFormField("threeWay", "Use three-way merge (--3way)", IsCheckBox: true)
            ],
            "Apply Patch",
            KodoIcons.ArchiveBox,
            danger: true,
            warning: "Applying a patch modifies files. Run Preview Patch first when possible. Conflicts leave the repository needing resolution.");
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a patch file path."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.ApplyPatchFileAsync(path, FormBool(values, "cached"), FormBool(values, "reverse"), FormBool(values, "threeWay"), false, ct), "Patch applied.", "Apply Patch Error");
    }

    private async Task ApplyMailboxPatchFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Apply Mailbox Patch",
            "Run git am to apply a format-patch file and create commits from it.",
            [new GitFormField("path", "Mailbox patch file path")],
            "Apply With git am",
            KodoIcons.Archive,
            danger: true,
            warning: "This creates commits and can pause on conflicts. Resolve conflicts and continue or abort from the operation banner.");
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a patch file path."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.ApplyPatchFileAsync(path, false, false, true, true, ct), "Mailbox patch applied.", "Apply Mailbox Patch Error");
    }

    private async Task CreateBundleFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Create Bundle",
            "Write commits and refs into a Git bundle file that another repository can fetch.",
            [
                new GitFormField("path", "Bundle file path", DefaultExportPath("repository.bundle")),
                new GitFormField("all", "Include all refs (--all)", IsCheckBox: true, IsChecked: true),
                new GitFormField("range", "Revision range (used when all refs is off)", "HEAD", "For example main..feature")
            ],
            "Create Bundle",
            KodoIcons.ArchiveBox);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a bundle file path."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.CreateBundleAsync(path, FormValue(values, "range"), FormBool(values, "all"), ct), "Bundle created.", "Create Bundle Error");
    }

    private async Task VerifyBundleFromViewAsync()
    {
        var values = await ShowFormDialogAsync("Verify Bundle", "Run git bundle verify on a bundle file.", [new GitFormField("path", "Bundle file path")], "Verify", KodoIcons.ArchiveBox);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a bundle file path."); return; }
        var result = await _repository!.VerifyBundleAsync(path, _lifetime?.Token ?? CancellationToken.None);
        await ShowInfoDialogAsync("Bundle Verification", (result.Success ? result.Output : (result.Error.Trim().Length > 0 ? result.Error : result.Output)).Trim(), 740, 460, KodoIcons.ArchiveBox, $"Exit status: {result.ExitCode}");
    }

    private async Task ListBundleHeadsFromViewAsync()
    {
        var values = await ShowFormDialogAsync("Bundle Heads", "List refs stored in a bundle file.", [new GitFormField("path", "Bundle file path")], "List Heads", KodoIcons.ArchiveBox);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a bundle file path."); return; }
        var result = await _repository!.ListBundleHeadsAsync(path, _lifetime?.Token ?? CancellationToken.None);
        await ShowInfoDialogAsync("Bundle Heads", result.Success ? result.Output : string.Concat(result.Error, result.Output).Trim(), 740, 460, KodoIcons.ArchiveBox, $"Exit status: {result.ExitCode}");
    }

    private async Task FetchBundleFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Fetch From Bundle",
            "Import refs from a bundle file. Set a target branch to store the fetched ref as a local branch.",
            [
                new GitFormField("path", "Bundle file path"),
                new GitFormField("reference", "Ref in the bundle (optional)", string.Empty, "refs/heads/main"),
                new GitFormField("target", "Local branch destination (optional)", string.Empty, "imported-main")
            ],
            "Fetch Bundle",
            KodoIcons.ArchiveBox);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a bundle file path."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.FetchBundleAsync(path, FormValue(values, "reference"), FormValue(values, "target"), ct), "Fetched from bundle.", "Fetch Bundle Error");
    }

    private async Task ShowSearchToolsDialogAsync()
    {
        if (!EnsureRepository()) return;
        await ShowActionListDialogAsync("Git Search and Repository Tools", "Additional Git commands without dedicated screens. Preview commands read state; others modify files.", [
            new GitActionOption("Describe current revision...", "Run git describe --tags --always --dirty.", DescribeFromViewAsync),
            new GitActionOption("Blame a file...", "Show line-by-line commit attribution for a tracked file.", BlameFromViewAsync),
            new GitActionOption("Grep tracked files...", "Search tracked file contents with git grep.", GrepFromViewAsync),
            new GitActionOption("Archive a revision...", "Write a zip, tar, or tar.gz archive of a revision. This is not a release workflow.", ArchiveFromViewAsync),
            new GitActionOption("Clean untracked files...", "Preview git clean output first, then confirm before deleting untracked files.", CleanFromViewAsync),
            new GitActionOption("Sparse checkout...", "Inspect, set, initialize, or disable sparse checkout.", ShowSparseCheckoutMenuAsync)
        ], KodoIcons.Magnifier);
    }

    private string ActiveFilePathRelativeToRepository()
    {
        if (_repository is null) return string.Empty;
        var path = _window?.ActiveEditorTab?.Path;
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            var full = Path.GetFullPath(path);
            var relative = Path.GetRelativePath(_repository.Root, full);
            return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? string.Empty : relative.Replace('\\', '/');
        }
        catch { return string.Empty; }
    }

    private async Task DescribeFromViewAsync()
    {
        var values = await ShowFormDialogAsync("Describe Revision", "Run git describe --tags --always --dirty.", [new GitFormField("revision", "Revision (optional)", "HEAD")], "Describe", KodoIcons.Tag);
        if (values is null) return;
        try
        {
            var text = await _repository!.DescribeAsync(FormValue(values, "revision"), _lifetime?.Token ?? CancellationToken.None);
            await ShowInfoDialogAsync("Git Describe", text, 620, 320, KodoIcons.Tag);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Describe Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task BlameFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Blame File",
            "Show git blame output with short dates.",
            [
                new GitFormField("path", "Repository-relative file path", ActiveFilePathRelativeToRepository(), "src/Program.cs"),
                new GitFormField("revision", "Revision (optional)", string.Empty, "HEAD")
            ],
            "Run Blame",
            KodoIcons.DocumentText);
        if (values is null) return;
        var path = FormValue(values, "path");
        if (path.Length == 0) { SetStatus("Enter a file path."); return; }
        try
        {
            var text = await _repository!.BlameAsync(path, FormValue(values, "revision"), _lifetime?.Token ?? CancellationToken.None);
            await ShowInfoDialogAsync($"Blame {path}", text, 860, 650, KodoIcons.DocumentText);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Blame Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task GrepFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Git Grep",
            "Search tracked file contents with git grep.",
            [
                new GitFormField("pattern", "Search pattern"),
                new GitFormField("path", "Path filter (optional)", ActiveFilePathRelativeToRepository(), "src"),
                new GitFormField("revision", "Revision (optional)", string.Empty, "HEAD or branch"),
                new GitFormField("ignoreCase", "Ignore case", IsCheckBox: true),
                new GitFormField("lineNumbers", "Show line numbers", IsCheckBox: true, IsChecked: true)
            ],
            "Search",
            KodoIcons.Magnifier);
        if (values is null) return;
        var pattern = values.TryGetValue("pattern", out var rawPattern) ? rawPattern : string.Empty;
        if (pattern.Length == 0) { SetStatus("Enter a search pattern."); return; }
        try
        {
            var text = await _repository!.GrepAsync(pattern, FormValue(values, "path"), FormValue(values, "revision"), FormBool(values, "ignoreCase"), FormBool(values, "lineNumbers"), _lifetime?.Token ?? CancellationToken.None);
            await ShowInfoDialogAsync("Git Grep", string.IsNullOrWhiteSpace(text) ? "No matches." : text, 860, 620, KodoIcons.Magnifier);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Grep Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task ArchiveFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Archive Revision",
            "Write an archive of a revision with git archive. This is separate from release and tagging workflows.",
            [
                new GitFormField("revision", "Revision", "HEAD"),
                new GitFormField("format", "Archive format", "zip", "zip, tar, or tar.gz"),
                new GitFormField("path", "Output file path", DefaultExportPath("archive.zip"))
            ],
            "Create Archive",
            KodoIcons.Archive);
        if (values is null) return;
        var format = FormValue(values, "format").ToLowerInvariant();
        var path = FormValue(values, "path");
        if (format is not ("zip" or "tar" or "tar.gz" or "tgz")) { SetStatus("Choose zip, tar, or tar.gz."); return; }
        if (path.Length == 0) { SetStatus("Enter an output path."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.ArchiveAsync(FormValue(values, "revision"), format, path, ct), $"Archive saved to {path}.", "Archive Error");
    }

    private async Task CleanFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Clean Untracked Files",
            "Preview what git clean would remove before deleting anything.",
            [
                new GitFormField("path", "Limit to path (optional)", string.Empty, "Repository-relative path"),
                new GitFormField("ignored", "Include ignored files (-x)", IsCheckBox: true, Help: "Dangerous: removes ignored files such as build output, caches, or local secrets."),
                new GitFormField("directories", "Include untracked directories (-d)", IsCheckBox: true, Help: "Required to remove untracked folders as a whole.")
            ],
            "Preview Clean",
            KodoIcons.Trash,
            danger: true,
            warning: "Clean permanently deletes untracked files. Kodo shows a preview and asks for confirmation before deleting.");
        if (values is null) return;
        var pathText = FormValue(values, "path");
        List<string>? paths = pathText.Length == 0 ? null : [pathText];
        var includeIgnored = FormBool(values, "ignored");
        var includeDirs = FormBool(values, "directories");
        var preview = await _repository!.CleanAsync(paths, includeIgnored, includeDirs, true, _lifetime?.Token ?? CancellationToken.None);
        if (!preview.Success)
        {
            await ShowGitErrorAsync("Clean Preview Error", GitErrorClassifier.Classify(preview));
            return;
        }
        var previewText = preview.Output.Trim();
        if (previewText.Length == 0)
        {
            await ShowInfoDialogAsync("Clean Preview", "Nothing would be removed with these options.", 560, 300, KodoIcons.Trash);
            return;
        }
        var confirmed = await ConfirmAsync(
            "Delete Untracked Files",
            $"Run git clean -f{(includeDirs ? " -d" : string.Empty)}{(includeIgnored ? " -x" : string.Empty)}? The preview lists what will be removed:\n\n{previewText}",
            "Delete Untracked Files",
            danger: true,
            warning: "This permanently deletes untracked files and cannot be undone.");
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.CleanAsync(paths, includeIgnored, includeDirs, false, ct), "Untracked files cleaned.", "Clean Error");
    }

    private async Task ShowSparseCheckoutMenuAsync()
    {
        await ShowActionListDialogAsync("Sparse Checkout", "Sparse checkout limits which files are present in the working tree.", [
            new GitActionOption("List sparse checkout patterns", "Show the current sparse-checkout patterns.", ListSparseFromViewAsync),
            new GitActionOption("Set sparse checkout patterns...", "Replace patterns with directories, then update the working tree.", SetSparseFromViewAsync),
            new GitActionOption("Initialize cone mode", "Run git sparse-checkout init --cone without setting patterns.", () => RunRepositoryOperationAsync(ct => _repository!.SparseCheckoutInitAsync(true, ct), "Sparse checkout initialized in cone mode.", "Sparse Checkout Error")),
            new GitActionOption("Disable sparse checkout", "Remove sparse-checkout restrictions and restore the full working tree.", DisableSparseFromViewAsync, Danger: true)
        ], KodoIcons.Folder);
    }

    private async Task ListSparseFromViewAsync()
    {
        try
        {
            var patterns = await _repository!.GetSparseCheckoutAsync(_lifetime?.Token ?? CancellationToken.None);
            await ShowInfoDialogAsync("Sparse Checkout Patterns", patterns.Count == 0 ? "No sparse-checkout patterns are set." : string.Join(Environment.NewLine, patterns), 640, 400, KodoIcons.Folder);
        }
        catch (GitCommandException ex) { await ShowGitErrorAsync("Sparse Checkout Error", ex.Error); }
        catch (OperationCanceledException) { }
    }

    private async Task SetSparseFromViewAsync()
    {
        var values = await ShowFormDialogAsync(
            "Set Sparse Checkout",
            "Enter directories or patterns, one per line or separated by commas. Git updates the working tree to match.",
            [
                new GitFormField("patterns", "Patterns", string.Empty, "src\nDocs", Multiline: true),
                new GitFormField("cone", "Use cone mode (directory patterns)", IsCheckBox: true, IsChecked: true)
            ],
            "Set Patterns",
            KodoIcons.Folder,
            danger: true,
            warning: "Changing sparse checkout removes tracked files outside the selected patterns from the working tree. They remain in the repository and can be restored by disabling sparse checkout.");
        if (values is null) return;
        var raw = values.TryGetValue("patterns", out var p) ? p : string.Empty;
        var patterns = raw.Split([',', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
        if (patterns.Count == 0) { SetStatus("Enter at least one pattern."); return; }
        await RunRepositoryOperationAsync(ct => _repository!.SparseCheckoutSetAsync(patterns, FormBool(values, "cone"), ct), "Sparse checkout updated.", "Sparse Checkout Error");
    }

    private async Task DisableSparseFromViewAsync()
    {
        var confirmed = await ConfirmAsync("Disable Sparse Checkout", "Disable sparse checkout and restore all tracked files to the working tree?", "Disable Sparse Checkout", danger: true);
        if (!confirmed) return;
        await RunRepositoryOperationAsync(ct => _repository!.SparseCheckoutDisableAsync(ct), "Sparse checkout disabled.", "Sparse Checkout Error");
    }

    private async Task ShowIgnoreEditorAsync()
    {
        if (!EnsureRepository()) return;
        await ShowActionListDialogAsync("Ignore File Editor", "Edit repository ignore rules. Rules in .gitignore are committed; rules in .git/info/exclude stay local.", [
            new GitActionOption("Edit .gitignore", "Edit the repository .gitignore file at the repository root.", () => ShowIgnoreContentEditorAsync(false)),
            new GitActionOption("Edit local exclude file", "Edit .git/info/exclude, which is not committed.", () => ShowIgnoreContentEditorAsync(true))
        ], KodoIcons.DocumentText);
    }

    private async Task ShowIgnoreContentEditorAsync(bool localExclude)
    {
        if (!EnsureRepository() || _repository is null) return;
        string content;
        try
        {
            content = await _repository.GetIgnoreContentAsync(localExclude, _lifetime?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            SetStatus($"Could not read ignore file: {ex.Message}");
            return;
        }
        var path = localExclude ? Path.Combine(".git", "info", "exclude") : ".gitignore";
        var values = await ShowFormDialogAsync(
            localExclude ? "Edit Local Exclude File" : "Edit .gitignore",
            $"Edit {path}.",
            [new GitFormField("content", path, content, Multiline: true)],
            "Save",
            KodoIcons.DocumentText);
        if (values is null) return;
        var updated = values.TryGetValue("content", out var raw) ? raw : string.Empty;
        var result = await _repository.SaveIgnoreContentAsync(localExclude, updated, _lifetime?.Token ?? CancellationToken.None);
        if (!result.Success)
        {
            await ShowGitErrorAsync("Ignore File Error", GitErrorClassifier.Classify(result));
            return;
        }
        SetStatus($"Saved {path}.");
        _forceFullRefresh = true;
        await RefreshRepositoryAsync();
    }

    private async Task RunCommandFromViewAsync()
    {
        if (_commandRunning) return;
        GitCommandPlan plan;
        try
        {
            plan = GitCommandLine.BuildPlan(_commandInput);
        }
        catch (Exception ex)
        {
            _commandStatus = ex.Message;
            if (_commandStatusLabel is not null) _commandStatusLabel.Text = _commandStatus;
            SetStatus(ex.Message);
            return;
        }
        var directory = string.IsNullOrWhiteSpace(_commandDirectory) ? _repositoryRoot ?? GetWorkspaceCandidate() : _commandDirectory.Trim();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            _commandStatus = "Enter an existing working folder.";
            if (_commandStatusLabel is not null) _commandStatusLabel.Text = _commandStatus;
            SetStatus(_commandStatus);
            return;
        }
        if (plan.Risk == GitCommandRisk.Destructive)
        {
            var confirmed = await ConfirmAsync("Run Destructive Git Command", $"Run this command?\n\n{plan.Display}", "Run Command", danger: true, warning: plan.Warning);
            if (!confirmed) return;
        }
        _commandRunning = true;
        _commandOutput = string.Empty;
        _commandStatus = "Running...";
        if (_commandOutputBox is not null) _commandOutputBox.Text = string.Empty;
        if (_commandStatusLabel is not null) _commandStatusLabel.Text = _commandStatus;
        UpdateCommandControls();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime?.Token ?? CancellationToken.None);
        _commandCts = cts;
        try
        {
            var result = await GitProcess.RunAsync(directory, plan.Arguments, TimeSpan.FromMinutes(30), cts.Token);
            var builder = new StringBuilder();
            builder.Append("> ").AppendLine(plan.Display);
            if (!string.IsNullOrWhiteSpace(result.Output)) builder.Append(result.Output);
            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                if (builder.Length > 0 && builder[^1] != '\n') builder.AppendLine();
                builder.Append(result.Error);
            }
            if (!result.Success)
            {
                var info = GitErrorClassifier.Classify(result);
                if (!string.IsNullOrWhiteSpace(info.Guidance))
                {
                    builder.AppendLine().Append("Hint: ").Append(info.Guidance);
                }
            }
            builder.AppendLine().Append($"[exit code {result.ExitCode}]");
            _commandOutput = GitSecrets.RedactOutput(builder.ToString());
            _commandStatus = result.Success ? "Completed." : $"Failed (exit code {result.ExitCode}).";
            if (plan.Risk != GitCommandRisk.ReadOnly)
            {
                _forceFullRefresh = true;
            }
        }
        catch (OperationCanceledException)
        {
            _commandStatus = RegionalSpelling.Cancelled + ".";
            if (string.IsNullOrWhiteSpace(_commandOutput)) _commandOutput = RegionalSpelling.Apply("Command cancelled.");
        }
        catch (Exception ex)
        {
            _commandStatus = $"Command failed: {ex.Message}";
            _commandOutput = GitSecrets.RedactOutput(ex.Message);
        }
        finally
        {
            _commandRunning = false;
            if (ReferenceEquals(_commandCts, cts)) _commandCts = null;
            cts.Dispose();
            if (_commandOutputBox is not null) _commandOutputBox.Text = _commandOutput;
            if (_commandStatusLabel is not null) _commandStatusLabel.Text = _commandStatus;
            UpdateCommandControls();
            SetStatus(_commandStatus);
        }
        if (plan.Risk != GitCommandRisk.ReadOnly)
            await RefreshRepositoryAsync();
    }

    private Task CancelCommandFromViewAsync()
    {
        try { _commandCts?.Cancel(); } catch { }
        _commandStatus = RegionalSpelling.Apply("Cancelling...");
        if (_commandStatusLabel is not null) _commandStatusLabel.Text = _commandStatus;
        return Task.CompletedTask;
    }

    private Task RunCommandInTerminalFromViewAsync()
    {
        if (_window is null) return Task.CompletedTask;
        GitCommandPlan plan;
        try
        {
            plan = GitCommandLine.BuildPlan(_commandInput);
        }
        catch (Exception ex)
        {
            _commandStatus = ex.Message;
            if (_commandStatusLabel is not null) _commandStatusLabel.Text = _commandStatus;
            SetStatus(ex.Message);
            return Task.CompletedTask;
        }
        var directory = string.IsNullOrWhiteSpace(_commandDirectory) ? _repositoryRoot ?? GetWorkspaceCandidate() : _commandDirectory.Trim();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            _commandStatus = "Enter an existing working folder.";
            if (_commandStatusLabel is not null) _commandStatusLabel.Text = _commandStatus;
            return Task.CompletedTask;
        }
        if (_window.RunGitInIntegratedTerminal(plan.Arguments, directory))
        {
            _commandStatus = "Started in the integrated terminal. Complete any prompts there.";
            SetStatus(_commandStatus);
        }
        else
        {
            _commandStatus = "The integrated terminal is not available.";
            SetStatus(_commandStatus);
        }
        if (_commandStatusLabel is not null) _commandStatusLabel.Text = _commandStatus;
        return Task.CompletedTask;
    }
}
