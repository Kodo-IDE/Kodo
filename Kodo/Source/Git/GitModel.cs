// Licensed under the GNU GPL-v3.0
using Avalonia.Media;
using Kodo;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GitSourceControl;

internal sealed record GitChange(string Path, char IndexStatus, char WorktreeStatus, string? OriginalPath = null, string? SubmoduleState = null)
{
    public bool IsUntracked => IndexStatus == '?' && WorktreeStatus == '?';

    public bool IsConflicted => IndexStatus == 'U' || WorktreeStatus == 'U'
                                || (IndexStatus == 'A' && WorktreeStatus == 'A')
                                || (IndexStatus == 'D' && WorktreeStatus == 'D');

    public bool IsStaged => !IsUntracked && !IsConflicted && IndexStatus is not ' ' and not '?' and not '!';
    public bool IsUnstaged => !IsConflicted && (IsUntracked || WorktreeStatus is not ' ' and not '?' and not '!');
    public bool IsRenameOrCopy => IndexStatus is 'R' or 'C' || WorktreeStatus is 'R' or 'C';

    public bool IsDeletedInWorktree => WorktreeStatus == 'D' || (IndexStatus == 'D' && WorktreeStatus == ' ');

    public bool IsSubmodule => SubmoduleState is not null && SubmoduleState.Length > 0 && SubmoduleState[0] == 'S';
    public bool SubmoduleHasNewCommits => SubmoduleState is not null && SubmoduleState.Length > 1 && SubmoduleState[1] == 'C';
    public bool SubmoduleHasModifiedContent => SubmoduleState is not null && SubmoduleState.Length > 2 && SubmoduleState[2] == 'M';
    public bool SubmoduleHasUntrackedContent => SubmoduleState is not null && SubmoduleState.Length > 3 && SubmoduleState[3] == 'U';

    public string ConflictCode => IsConflicted ? new string([IndexStatus, WorktreeStatus]) : string.Empty;

    public string ConflictDescription => ConflictCode switch
    {
        "DD" => "Deleted by both sides",
        "AU" => "Added by us",
        "UD" => "Deleted by them",
        "UA" => "Added by them",
        "DU" => "Deleted by us",
        "AA" => "Added by both sides",
        "UU" => "Modified by both sides",
        _ => IsConflicted ? "Conflicting change" : string.Empty
    };

    public char DisplayStatus(bool staged) => IsConflicted ? 'U' : staged ? IndexStatus : IsUntracked ? '?' : WorktreeStatus;

    public IReadOnlyList<string> Pathspecs
        => IsRenameOrCopy && !string.IsNullOrEmpty(OriginalPath) ? [OriginalPath, Path] : [Path];
}

internal sealed record GitFileDecoration(char Badge, string Description, IBrush Brush, int Priority);

internal static class GitFileDecorations
{
    public static GitFileDecoration ForChange(GitChange change)
    {
        if (change.IsConflicted)
            return new('!', "Merge conflict", KodoDesignTokens.DangerBrush, 5);
        if (change.IsUntracked)
            return new('U', "Untracked", KodoDesignTokens.SuccessBrush, 1);
        if (change.IsDeletedInWorktree)
            return new('D', "Deleted", KodoDesignTokens.DangerBrush, 4);
        if (change.IndexStatus is 'R' or 'C' || change.WorktreeStatus is 'R' or 'C')
            return new(change.IndexStatus == 'C' || change.WorktreeStatus == 'C' ? 'C' : 'R',
                change.IndexStatus == 'C' || change.WorktreeStatus == 'C' ? "Copied" : "Renamed",
                KodoDesignTokens.WarningBrush, 3);
        if (change.IndexStatus == 'A' || change.WorktreeStatus == 'A')
            return new('A', "Added", KodoDesignTokens.SuccessBrush, 2);
        return new('M', "Modified", KodoDesignTokens.WarningBrush, 3);
    }
}

internal sealed record GitBranch(
    string Name,
    bool IsRemote,
    bool IsCurrent,
    string? Upstream,
    string? FullName = null,
    string? ObjectId = null,
    string? Subject = null,
    string? RelativeDate = null,
    int Ahead = 0,
    int Behind = 0,
    bool IsDetached = false,
    string? UpstreamTrack = null)
{
    public bool IsRemoteTracking => IsRemote;
    public bool UpstreamGone => UpstreamTrack is not null && UpstreamTrack.Contains("gone", StringComparison.OrdinalIgnoreCase);
}

internal sealed record GitCommit(
    string Hash,
    string ShortHash,
    string Author,
    string RelativeDate,
    string Subject,
    string AuthorEmail = "",
    string AuthorDate = "",
    string Refs = "",
    IReadOnlyList<string>? Parents = null,
    string Body = "")
{
    public bool IsMerge => Parents is { Count: > 1 };
    public IReadOnlyList<string> ParentHashes => Parents ?? [];
    public bool HasBody => !string.IsNullOrWhiteSpace(Body);
}

internal sealed record GitStatusSnapshot(
    string? Branch,
    bool IsDetached,
    string? Oid,
    string? Upstream,
    int Ahead,
    int Behind,
    bool UpstreamGone,
    IReadOnlyList<GitChange> Changes,
    string? HeadName = null)
{
    public bool HasCommits => !string.IsNullOrEmpty(Oid);
    public bool HasUpstream => !string.IsNullOrEmpty(Upstream) && !UpstreamGone;

    public string BranchDisplay => IsDetached
        ? (HasCommits ? $"Detached @ {Oid![..Math.Min(7, Oid!.Length)]}" : "Detached HEAD")
        : Branch ?? "Select branch";

    public string UpstreamSummary
    {
        get
        {
            if (string.IsNullOrEmpty(Upstream)) return string.Empty;
            if (UpstreamGone) return $"Upstream missing · {Upstream}";
            if (Ahead == 0 && Behind == 0) return $"Up to date · {Upstream}";
            var parts = new List<string>(2);
            if (Ahead > 0) parts.Add($"↑{Ahead} to push");
            if (Behind > 0) parts.Add($"↓{Behind} to pull");
            return $"{string.Join("  ", parts)} · {Upstream}";
        }
    }
}

internal enum GitOperationKind { None, Merge, Rebase, CherryPick, Revert, Bisect }

internal sealed record GitOperationState(GitOperationKind Kind, bool CanContinue, bool CanSkip, bool CanAbort, string Detail)
{
    public static readonly GitOperationState Idle = new(GitOperationKind.None, false, false, false, string.Empty);
    public bool IsActive => Kind != GitOperationKind.None;

    public string Title => Kind switch
    {
        GitOperationKind.Merge => "Merge in progress",
        GitOperationKind.Rebase => "Rebase in progress",
        GitOperationKind.CherryPick => "Cherry-pick in progress",
        GitOperationKind.Revert => "Revert in progress",
        GitOperationKind.Bisect => "Bisect in progress",
        _ => string.Empty
    };

    public static GitOperationState Detect(string gitDirectory)
    {
        if (string.IsNullOrWhiteSpace(gitDirectory) || !Directory.Exists(gitDirectory))
            return Idle;
        try
        {
            if (File.Exists(Path.Combine(gitDirectory, "rebase-merge")) || Directory.Exists(Path.Combine(gitDirectory, "rebase-merge"))
                || Directory.Exists(Path.Combine(gitDirectory, "rebase-apply")))
            {
                var detail = ReadHeader(Path.Combine(gitDirectory, "rebase-merge", "head-name"));
                if (string.IsNullOrWhiteSpace(detail)) detail = ReadHeader(Path.Combine(gitDirectory, "rebase-apply", "head-name"));
                detail = detail.Replace("refs/heads/", string.Empty, StringComparison.Ordinal);
                var interactive = File.Exists(Path.Combine(gitDirectory, "rebase-merge", "interactive"));
                return new GitOperationState(GitOperationKind.Rebase, true, true, true, string.IsNullOrWhiteSpace(detail) ? (interactive ? "Interactive rebase" : "Rebase") : detail);
            }
            if (File.Exists(Path.Combine(gitDirectory, "MERGE_HEAD")))
            {
                var detail = ReadHeader(Path.Combine(gitDirectory, "MERGE_MSG"));
                return new GitOperationState(GitOperationKind.Merge, true, false, true, detail);
            }
            if (File.Exists(Path.Combine(gitDirectory, "CHERRY_PICK_HEAD")))
                return new GitOperationState(GitOperationKind.CherryPick, true, true, true, "Cherry-pick");
            if (File.Exists(Path.Combine(gitDirectory, "REVERT_HEAD")))
                return new GitOperationState(GitOperationKind.Revert, true, true, true, "Revert");
            if (File.Exists(Path.Combine(gitDirectory, "BISECT_LOG")))
                return new GitOperationState(GitOperationKind.Bisect, false, false, true, "Bisect");
        }
        catch
        {
        }
        return Idle;
    }

    private static string ReadHeader(string path)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            using var reader = new StreamReader(path);
            return reader.ReadLine()?.Trim() ?? string.Empty;
        }
        catch { return string.Empty; }
    }
}

internal sealed record GitStash(string Ref, string Index, string Message, string Branch, string Date, string Oid, bool HasUntracked, int ParentCount);

internal sealed record GitRemote(string Name, string FetchUrl, string PushUrl)
{
    public string DisplayUrl => GitSecrets.RedactUrl(FetchUrl);
    public bool HasSeparatePushUrl => !string.Equals(FetchUrl, PushUrl, StringComparison.Ordinal);
}

internal sealed record GitTag(string Name, bool IsAnnotated, string ObjectId, string? CommitOid, string? Message, string? Tagger, string? Date)
{
    public string Target => string.IsNullOrEmpty(CommitOid) ? ObjectId : CommitOid!;
}

internal sealed record GitWorktree(string Path, string Head, string Branch, bool IsBare, bool IsDetached, bool Locked, bool Prunable, string? LockReason, string? PrunableReason)
{
    public string BranchDisplay => IsDetached ? $"Detached @ {Short(Head)}" : string.IsNullOrEmpty(Branch) ? "(detached)" : Branch;
    public string ShortHead => Short(Head);
    private static string Short(string oid) => oid.Length > 7 ? oid[..7] : oid;
}

internal sealed record GitSubmodule(string Path, string Oid, char Status, string Describe)
{
    public bool IsInitialized => Status != '-';
    public bool HasNewCommits => Status == '+';
    public bool HasConflicts => Status == 'U';
    public string StatusText => Status switch
    {
        '-' => "Not initialized",
        '+' => "Different commit checked out",
        'U' => "Merge conflicts",
        _ => "Up to date"
    };
}

internal sealed record GitReflogEntry(string Selector, string Hash, string ShortHash, string Action, string Date, string Author);

internal sealed record GitConfigEntry(string Scope, string Origin, string Key, string Value)
{
    public string DisplayValue => GitSecrets.RedactConfigValue(Key, Value);
}

internal sealed record GitHookInfo(string Name, string Path, bool IsExecutable, string Scope);

internal sealed record GitChangedFile(string Status, string Path, string? OriginalPath = null)
{
    public char Code => Status.Length > 0 ? Status[0] : 'M';
    public bool IsRenameOrCopy => Code is 'R' or 'C';
}

internal sealed record GitHunk(string Header, string Content);

internal sealed record GitFilePatch(string Header, string Path, string? OldPath, IReadOnlyList<GitHunk> Hunks, bool IsBinary)
{
    public string BuildPatch(IEnumerable<GitHunk> hunks)
    {
        var builder = new StringBuilder();
        builder.Append(Header);
        if (!Header.EndsWith('\n')) builder.Append('\n');
        foreach (var hunk in hunks)
        {
            builder.Append(hunk.Header);
            if (!hunk.Header.EndsWith('\n')) builder.Append('\n');
            builder.Append(hunk.Content);
            if (hunk.Content.Length > 0 && !hunk.Content.EndsWith('\n')) builder.Append('\n');
        }
        return builder.ToString();
    }
}

internal sealed record GitHistoryQuery(
    int Skip = 0,
    int Limit = 50,
    string? SearchText = null,
    string? Author = null,
    string? Path = null,
    string? Revision = null,
    string? Since = null,
    string? Until = null,
    bool Follow = false,
    bool AllReferences = false);

internal sealed record GitCommitOptions(
    bool Amend = false,
    bool AmendMessageOnly = false,
    bool AllowEmpty = false,
    bool Sign = false,
    string? Fixup = null,
    string? Squash = null);

internal sealed record GitStashOptions(
    string? Message = null,
    bool IncludeUntracked = false,
    bool IncludeIgnored = false,
    bool KeepIndex = false,
    bool StagedOnly = false);

internal enum GitResetMode { Soft, Mixed, Hard }

internal sealed record GitPushOptions(
    string? Remote = null,
    string? Branch = null,
    bool SetUpstream = false,
    bool Tags = false,
    bool AllTags = false,
    bool ForceWithLease = false,
    bool Force = false,
    bool Delete = false);

internal sealed record GitPullOptions(string? Remote = null, string? Branch = null, bool Rebase = false, bool FastForwardOnly = false);

internal sealed record GitRebasePlanItem(char Action, string Hash, string? NewMessage = null)
{
    public string ActionName => Action switch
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

internal enum GitCommandRisk { ReadOnly, Modifying, Destructive }

internal sealed record GitCommandPlan(IReadOnlyList<string> Arguments, GitCommandRisk Risk, string Warning)
{
    public string Display => "git " + string.Join(' ', Arguments.Select(GitCommandLine.QuoteForDisplay));
}

internal static class GitCommandLine
{
    public static List<string> Parse(string commandLine)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var hasToken = false;
        var quote = '\0';
        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                    continue;
                }
                if (c == '\\' && quote == '"' && i + 1 < commandLine.Length)
                {
                    var next = commandLine[i + 1];
                    if (next is '"' or '\\' or '$' or '`')
                    {
                        current.Append(next);
                        i++;
                        continue;
                    }
                }
                current.Append(c);
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
                hasToken = true;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            if (c == '\\' && i + 1 < commandLine.Length)
            {
                current.Append(commandLine[i + 1]);
                hasToken = true;
                i++;
                continue;
            }
            current.Append(c);
            hasToken = true;
        }
        if (quote != '\0') throw new FormatException("The command has an unclosed quote.");
        if (hasToken) tokens.Add(current.ToString());
        if (tokens.Count > 0 && string.Equals(tokens[0], "git", StringComparison.OrdinalIgnoreCase))
            tokens.RemoveAt(0);
        return tokens;
    }

    public static string QuoteForDisplay(string value)
    {
        if (value.Length == 0) return "\"\"";
        if (value.All(c => !char.IsWhiteSpace(c) && c is not '"' and not '\'' and not '\\' and not ';' and not '&' and not '|' and not '<' and not '>'))
            return value;
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    public static string QuoteForShell(string value, string shellId)
    {
        var shell = shellId.ToLowerInvariant();
        if (shell.Contains("powershell", StringComparison.Ordinal))
            return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
        if (shell is "cmd" or "command prompt")
            return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        return "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    public static GitCommandPlan BuildPlan(string commandLine)
    {
        var args = Parse(commandLine);
        if (args.Count == 0) throw new FormatException("Enter a Git command.");
        var risk = ClassifyRisk(args, out var warning);
        return new GitCommandPlan(args, risk, warning);
    }

    public static GitCommandRisk ClassifyRisk(IReadOnlyList<string> arguments, out string warning)
    {
        warning = string.Empty;
        if (arguments.Count == 0) return GitCommandRisk.ReadOnly;
        var index = 0;
        while (index < arguments.Count && arguments[index].StartsWith('-'))
        {
            var option = arguments[index];
            if (option is "-C" or "-c" or "--git-dir" or "--work-tree" or "--namespace" or "--config-env")
            {
                index += 2;
                continue;
            }
            index++;
        }
        if (index >= arguments.Count) return GitCommandRisk.ReadOnly;
        var command = arguments[index].ToLowerInvariant();
        var rest = arguments.Skip(index + 1).ToList();
        var restLower = rest.Select(a => a.ToLowerInvariant()).ToList();

        bool Has(params string[] values) => restLower.Any(a => values.Contains(a));
        bool HasPrefix(string value) => restLower.Any(a => a.StartsWith(value, StringComparison.Ordinal));

        if (command == "status" || command == "log" || command == "diff" || command == "show" || command == "rev-parse"
            || command == "rev-list" || command == "ls-files" || command == "ls-tree" || command == "ls-remote"
            || command == "blame" || command == "grep" || command == "describe" || command == "shortlog"
            || command == "cat-file" || command == "fsck" || command == "verify-commit" || command == "verify-tag"
            || command == "check-ignore" || command == "check-attr" || command == "name-rev" || command == "merge-base"
            || command == "for-each-ref" || command == "show-ref" || command == "var" || command == "version"
            || command == "help" || command == "count-objects" || command == "diff-tree" || command == "diff-index"
            || command == "diff-files" || command == "range-diff" || command == "whatchanged" || command == "symbolic-ref" && rest.Count == 1
            || command == "checkout-index" && Has("--stage=all"))
            return GitCommandRisk.ReadOnly;

        if (command == "branch")
        {
            if (rest.Any(a => string.Equals(a, "-D", StringComparison.Ordinal) || string.Equals(a, "--delete-force", StringComparison.OrdinalIgnoreCase)))
            {
                warning = "Force deleting a branch can discard unmerged commits.";
                return GitCommandRisk.Destructive;
            }
            if (rest.Count == 0 || Has("--list", "-l", "-a", "--all", "-r", "--remotes", "--show-current", "-v", "-vv", "--verbose", "--contains", "--merged", "--no-merged", "--format", "--sort") && !Has("-d", "-D", "--delete", "-m", "-M", "--move", "-c", "-C", "--copy", "--set-upstream-to", "-u", "--unset-upstream", "--edit-description"))
            {
                if (!Has("-d", "-D", "--delete", "-m", "-M", "--move", "-c", "-C", "--copy", "-u", "--set-upstream-to", "--unset-upstream", "--edit-description"))
                    return GitCommandRisk.ReadOnly;
            }
            return GitCommandRisk.Modifying;
        }
        if (command == "tag")
        {
            if (rest.Count == 0 || Has("-l", "--list", "-v", "--verify", "--contains", "--merged", "--no-merged", "--sort", "--format") && !Has("-d", "--delete", "-a", "-s", "-u", "--annotate", "--sign", "--file", "-F", "-m"))
                return GitCommandRisk.ReadOnly;
            return GitCommandRisk.Modifying;
        }
        if (command == "remote")
        {
            if (rest.Count == 0 || Has("-v", "--verbose", "show", "get-url"))
                return GitCommandRisk.ReadOnly;
            return GitCommandRisk.Modifying;
        }
        if (command == "stash")
        {
            var action = restLower.FirstOrDefault(a => !a.StartsWith('-')) ?? "push";
            if (action is "list" or "show") return GitCommandRisk.ReadOnly;
            if (action is "drop" or "clear")
            {
                warning = "This removes stashed changes and cannot be undone.";
                return GitCommandRisk.Destructive;
            }
            return GitCommandRisk.Modifying;
        }
        if (command == "worktree")
        {
            var action = restLower.FirstOrDefault(a => !a.StartsWith('-')) ?? "list";
            if (action == "list") return GitCommandRisk.ReadOnly;
            if (action == "remove" && Has("--force", "-f"))
            {
                warning = "Force removing a worktree can discard uncommitted files.";
                return GitCommandRisk.Destructive;
            }
            return GitCommandRisk.Modifying;
        }
        if (command == "submodule")
        {
            var action = restLower.FirstOrDefault(a => !a.StartsWith('-')) ?? "status";
            if (action == "status" || action == "summary") return GitCommandRisk.ReadOnly;
            return GitCommandRisk.Modifying;
        }
        if (command == "config")
        {
            if (Has("--get", "--get-all", "--get-regexp", "--list", "-l", "get", "list") || HasPrefix("--get") && !Has("--unset", "--unset-all", "--add", "--replace-all"))
                return GitCommandRisk.ReadOnly;
            var positional = rest.Where(a => !a.StartsWith('-')).ToList();
            var writes = Has("set", "unset", "rename-section", "remove-section", "--unset", "--unset-all", "--add", "--replace-all") || positional.Count >= 2;
            if (!writes) return GitCommandRisk.ReadOnly;
            if (Has("--global", "--system"))
            {
                warning = "This changes configuration outside this repository.";
                return GitCommandRisk.Destructive;
            }
            return GitCommandRisk.Modifying;
        }
        if (command == "bundle")
        {
            var action = restLower.FirstOrDefault(a => !a.StartsWith('-')) ?? "create";
            return action is "verify" or "list-heads" ? GitCommandRisk.ReadOnly : GitCommandRisk.Modifying;
        }
        if (command == "format-patch" && !Has("-o", "--output-directory"))
            return GitCommandRisk.ReadOnly;
        if (command == "reflog")
        {
            if (Has("expire", "delete"))
            {
                warning = "This removes reflog entries that may be needed for recovery.";
                return GitCommandRisk.Destructive;
            }
            return GitCommandRisk.ReadOnly;
        }
        if (command == "clean")
        {
            if (Has("-n", "--dry-run")) return GitCommandRisk.ReadOnly;
            warning = "This permanently deletes untracked files or folders.";
            return GitCommandRisk.Destructive;
        }
        if (command is "filter-branch" or "filter-repo" or "replace")
        {
            warning = "This rewrites repository history or objects.";
            return GitCommandRisk.Destructive;
        }
        if (command == "reset")
        {
            if (Has("--hard", "--merge", "--keep"))
            {
                warning = "This can discard uncommitted changes or move the branch.";
                return GitCommandRisk.Destructive;
            }
            if (Has("--soft", "--mixed", "--quiet")) return GitCommandRisk.Modifying;
            return GitCommandRisk.Modifying;
        }
        if (command == "restore" || command == "checkout" || command == "switch")
        {
            if (Has("--discard-changes", "-f", "--force"))
            {
                warning = "This can discard uncommitted changes in the working tree.";
                return GitCommandRisk.Destructive;
            }
            if (command == "restore" && Has("--staged") && !Has("--worktree", "-W"))
                return GitCommandRisk.Modifying;
            return GitCommandRisk.Modifying;
        }
        if (command == "push")
        {
            if (Has("--force", "-f") || HasPrefix("--force-with-lease"))
            {
                warning = "Force pushing replaces remote history and may overwrite other people's work.";
                return GitCommandRisk.Destructive;
            }
            if (Has("--delete", "-d") || rest.Any(a => a.StartsWith(':') || a.Contains(":refs/", StringComparison.Ordinal)) && rest.Any(a => a.StartsWith('+')))
            {
                warning = "This deletes or replaces references on the remote.";
                return GitCommandRisk.Destructive;
            }
            return GitCommandRisk.Modifying;
        }
        if (command is "rebase" or "am")
        {
            if (command == "rebase")
            {
                warning = "Rebasing rewrites commit history. Only rebase commits that have not been shared.";
                return GitCommandRisk.Destructive;
            }
            return GitCommandRisk.Modifying;
        }
        if (command == "commit" && Has("--amend"))
        {
            warning = "Amending replaces the previous commit.";
            return GitCommandRisk.Destructive;
        }
        if (command == "branch" && Has("-D", "--delete-force"))
        {
            warning = "Force deleting a branch can discard unmerged commits.";
            return GitCommandRisk.Destructive;
        }
        if (command == "update-ref" && Has("-d"))
        {
            warning = "This removes a reference.";
            return GitCommandRisk.Destructive;
        }
        if (command == "prune" || command == "gc" || command == "repack")
        {
            if (command == "gc" || command == "prune")
                return GitCommandRisk.Modifying;
            return GitCommandRisk.Modifying;
        }
        return GitCommandRisk.Modifying;
    }
}

internal static class GitSecrets
{
    private static readonly string[] SecretKeyParts =
    [
        "token", "password", "passwd", "secret", "credential", "auth", "apikey", "api_key", "private-key", "privatekey", "extraheader", "authorization"
    ];

    public static string RedactUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        var scheme = url.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            var authorityStart = scheme + 3;
            var slash = url.IndexOf('/', authorityStart);
            var authorityEnd = slash < 0 ? url.Length : slash;
            var at = url.LastIndexOf('@', authorityEnd - 1, authorityEnd - authorityStart);
            if (at >= authorityStart)
            {
                var userInfo = url[authorityStart..at];
                var colon = userInfo.IndexOf(':');
                var masked = colon >= 0 ? userInfo[..colon] + ":***" : "***";
                return url[..authorityStart] + masked + url[at..];
            }
            return url;
        }
        var scpColon = url.IndexOf(':');
        if (scpColon > 0 && url[..scpColon].Contains('@'))
            return url;
        return url;
    }

    public static bool IsSecretKey(string key)
        => SecretKeyParts.Any(part => key.Contains(part, StringComparison.OrdinalIgnoreCase));

    public static string RedactConfigValue(string key, string value)
    {
        if (!IsSecretKey(key)) return RedactUrlIfUrl(value);
        if (key.Contains("helper", StringComparison.OrdinalIgnoreCase)) return value;
        if (string.IsNullOrEmpty(value)) return value;
        return "***";
    }

    private static string RedactUrlIfUrl(string value)
        => value.Contains("://", StringComparison.Ordinal) ? RedactUrl(value) : value;

    private static readonly Regex UrlCredentialPattern = new(@"(://)([^/\s:@]+):([^/\s@]+)@", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex KeyValueSecretPattern = new(@"(?i)\b(token|password|passwd|secret|apikey|api_key)\s*=\s*[^\s&]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string RedactOutput(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var redacted = UrlCredentialPattern.Replace(text, "$1***:***@");
        return KeyValueSecretPattern.Replace(redacted, "$1=***");
    }
}

internal static class GitStatusParser
{
    public static GitStatusSnapshot Parse(string output)
    {
        string? branch = null, oid = null, upstream = null;
        var detached = false;
        int ahead = 0, behind = 0;
        var hasAb = false;
        var changes = new List<GitChange>();

        var records = output.Split('\0');
        for (var i = 0; i < records.Length; i++)
        {
            var r = records[i];
            if (r.Length < 2) continue;

            if (r[0] == '#')
            {
                if (r.StartsWith("# branch.oid ", StringComparison.Ordinal))
                {
                    var v = r[13..];
                    oid = v == "(initial)" ? null : v;
                }
                else if (r.StartsWith("# branch.head ", StringComparison.Ordinal))
                {
                    var v = r[14..];
                    if (v == "(detached)") detached = true;
                    else branch = v;
                }
                else if (r.StartsWith("# branch.upstream ", StringComparison.Ordinal))
                {
                    upstream = r[18..];
                }
                else if (r.StartsWith("# branch.ab ", StringComparison.Ordinal))
                {
                    var parts = r[12..].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && TryCount(parts[0], '+', out var a) && TryCount(parts[1], '-', out var b))
                    {
                        ahead = a;
                        behind = b;
                        hasAb = true;
                    }
                }
                continue;
            }

            switch (r[0])
            {
                case '1':
                    {
                        var f = Fields(r, 9);
                        if (f.Length == 9 && f[1].Length == 2)
                            changes.Add(new GitChange(f[8], Norm(f[1][0]), Norm(f[1][1]), SubmoduleState: Submodule(f[2])));
                        break;
                    }
                case '2':
                    {
                        var f = Fields(r, 10);
                        var orig = i + 1 < records.Length ? records[i + 1] : null;
                        if (orig is not null)
                            i++;
                        if (f.Length == 10 && f[1].Length == 2)
                            changes.Add(new GitChange(f[9], Norm(f[1][0]), Norm(f[1][1]), string.IsNullOrEmpty(orig) ? null : orig, Submodule(f[2])));
                        break;
                    }
                case 'u':
                    {
                        var f = Fields(r, 11);
                        if (f.Length == 11 && f[1].Length == 2)
                            changes.Add(new GitChange(f[10], Norm(f[1][0]), Norm(f[1][1]), SubmoduleState: Submodule(f[2])));
                        break;
                    }
                case '?':
                    if (r.Length > 2) changes.Add(new GitChange(r[2..], '?', '?'));
                    break;
            }
        }

        var gone = !string.IsNullOrEmpty(upstream) && !hasAb;
        return new GitStatusSnapshot(branch, detached, oid, upstream, ahead, behind, gone, changes);

        static char Norm(char c) => c == '.' ? ' ' : c;

        static string? Submodule(string value)
            => value.Length >= 1 && value[0] == 'S' ? value : null;

        static string[] Fields(string text, int max)
        {
            var result = new List<string>(max);
            var start = 0;
            while (result.Count < max - 1)
            {
                var idx = text.IndexOf(' ', start);
                if (idx < 0) break;
                result.Add(text.Substring(start, idx - start));
                start = idx + 1;
            }
            result.Add(text.Substring(start));
            return result.ToArray();
        }

        static bool TryCount(string token, char sign, out int value)
        {
            value = 0;
            return token.Length > 1 && token[0] == sign && int.TryParse(token.Substring(1), out value);
        }
    }
}

internal static class GitCommands
{
    public static readonly string[] StatusArgs = ["status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all"];

    public static IReadOnlyList<string> Stage(GitChange change) => ["add", "--", .. change.Pathspecs];

    public static IReadOnlyList<string> StageAll() => ["add", "--all"];

    public static IReadOnlyList<string> Unstage(GitChange change, bool hasHead) => hasHead
        ? ["restore", "--staged", "--", .. change.Pathspecs]
        : ["rm", "--cached", "--force", "--ignore-unmatch", "--", .. change.Pathspecs];

    public static IReadOnlyList<string> UnstageAll(bool hasHead) => hasHead
        ? ["restore", "--staged", "--", "."]
        : ["rm", "--cached", "--force", "--ignore-unmatch", "-r", "--", "."];

    public static IReadOnlyList<string> DiscardTracked(GitChange change) => ["restore", "--worktree", "--", .. change.Pathspecs];

    public static IReadOnlyList<string> DeleteUntracked(IEnumerable<string> paths) => ["clean", "-f", "--", .. paths];

    public static IReadOnlyList<string> Push(GitStatusSnapshot? snapshot, IReadOnlyList<string> remotes)
    {
        if (snapshot is null || snapshot.HasUpstream || snapshot.IsDetached || string.IsNullOrEmpty(snapshot.Branch) || remotes.Count == 0)
            return ["push"];
        var remote = remotes.FirstOrDefault(r => string.Equals(r, "origin", StringComparison.Ordinal)) ?? remotes[0];
        return ["push", "--set-upstream", remote, snapshot.Branch!];
    }

    public static IReadOnlyList<string> Commit(string message, bool amend)
    {
        if (!amend) return ["commit", "-F", "-"];
        return string.IsNullOrWhiteSpace(message) ? ["commit", "--amend", "--no-edit"] : ["commit", "--amend", "-F", "-"];
    }

    public static readonly string[] StashPush = ["stash", "push", "--include-untracked"];
    public static readonly string[] StashPop = ["stash", "pop"];
    public static readonly string[] StashList = ["stash", "list", "--format=%gd%x1f%H%x1f%gs%x1f%ci%x1f%P"];
    public static readonly string[] UndoLastCommit = ["reset", "--soft", "HEAD~1"];
    public static readonly string[] LastCommitMessage = ["log", "-1", "--format=%B"];
    public static readonly string[] Remotes = ["remote"];

    public static IReadOnlyList<string> Log(int count) => Log(count, 0);

    public static IReadOnlyList<string> Log(int count, int skip) =>
        ["log", "-n", count.ToString(CultureInfo.InvariantCulture), "--skip=" + skip.ToString(CultureInfo.InvariantCulture), "--no-color", "--format=" + LogFormat];

    public const string LogFormat = "%H%x1f%h%x1f%an%x1f%ar%x1f%s%x1f%ae%x1f%aI%x1f%D%x1f%P%x1f%b%x1e";

    public static IReadOnlyList<string> ShowCommit(string hash) => ["show", "--no-color", "--no-ext-diff", "--stat", "--patch", "--format=fuller", hash];

    public static readonly string[] BranchList =
        ["for-each-ref", "--format=%(refname)%09%(refname:short)%09%(HEAD)%09%(upstream:short)%09%(upstream:track)%09%(objectname)%09%(subject)%09%(committerdate:relative)", "refs/heads", "refs/remotes"];

    public static IReadOnlyList<string> SwitchTo(GitBranch branch) =>
        branch.IsRemote ? ["switch", "--track", branch.Name] : ["switch", branch.Name];

    public static IReadOnlyList<string> DeleteBranch(string name, bool force) => ["branch", force ? "-D" : "-d", "--", name];

    public static IReadOnlyList<string> DiffArgs(GitChange change, bool staged, string nullDevice)
    {
        if (change.IsUntracked && !staged)
            return ["diff", "--no-index", "--no-ext-diff", "--no-color", "--", nullDevice, change.Path];
        return staged
            ? ["diff", "--cached", "--no-ext-diff", "--no-color", "--", .. change.Pathspecs]
            : ["diff", "--no-ext-diff", "--no-color", "--", .. change.Pathspecs];
    }

    public static List<GitBranch> ParseBranches(string output)
    {
        var result = new List<GitBranch>();
        foreach (var line in output.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split('\t');
            if (f.Length < 3) continue;
            var refName = f[0];
            var shortName = f[1];
            if (refName.EndsWith("/HEAD", StringComparison.Ordinal)) continue;
            var isRemote = refName.StartsWith("refs/remotes/", StringComparison.Ordinal);
            var upstream = f.Length > 3 && f[3].Length > 0 ? f[3] : null;
            var track = f.Length > 4 && f[4].Length > 0 ? f[4] : null;
            ParseTrack(track, out var ahead, out var behind);
            var oid = f.Length > 5 && f[5].Length > 0 ? f[5] : null;
            var subject = f.Length > 6 && f[6].Length > 0 ? f[6] : null;
            var relative = f.Length > 7 && f[7].Length > 0 ? f[7] : null;
            if (shortName.Length > 0) result.Add(new GitBranch(shortName, isRemote, f[2].Trim() == "*", upstream, refName, oid, subject, relative, ahead, behind, false, track));
        }
        return result;
    }

    private static void ParseTrack(string? track, out int ahead, out int behind)
    {
        ahead = 0;
        behind = 0;
        if (string.IsNullOrWhiteSpace(track)) return;
        var digits = track.Trim('[', ']').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in digits)
        {
            var tokens = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2 && int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                if (string.Equals(tokens[0], "ahead", StringComparison.OrdinalIgnoreCase)) ahead = value;
                else if (string.Equals(tokens[0], "behind", StringComparison.OrdinalIgnoreCase)) behind = value;
            }
        }
    }

    public static List<GitCommit> ParseLog(string output)
    {
        var result = new List<GitCommit>();
        foreach (var record in output.Split(new[] { '\u001e' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var f = record.Trim('\r', '\n').Split('\u001f');
            if (f.Length >= 5) result.Add(ParseCommitFields(f));
        }
        return result;
    }

    public static GitCommit ParseCommitFields(string[] f)
    {
        var hash = f.Length > 0 ? f[0] : string.Empty;
        var shortHash = f.Length > 1 ? f[1] : hash[..Math.Min(7, hash.Length)];
        var author = f.Length > 2 ? f[2] : string.Empty;
        var relativeDate = f.Length > 3 ? f[3] : string.Empty;
        var subject = f.Length > 4 ? f[4] : string.Empty;
        var email = f.Length > 5 ? f[5] : string.Empty;
        var date = f.Length > 6 ? f[6] : string.Empty;
        var refs = f.Length > 7 ? f[7] : string.Empty;
        var parents = f.Length > 8 && f[8].Length > 0 ? f[8].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        var body = f.Length > 9 ? f[9].TrimEnd('\r', '\n') : string.Empty;
        return new GitCommit(hash, shortHash, author, relativeDate, subject, email, date, refs, parents, body);
    }

    public static List<GitStash> ParseStashes(string output)
    {
        var result = new List<GitStash>();
        var index = 0;
        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split('\u001f');
            if (f.Length < 4) continue;
            var parents = f.Length > 4 && f[4].Length > 0 ? f[4].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            var message = f[2];
            var branch = string.Empty;
            var branchStart = message.StartsWith("On ", StringComparison.OrdinalIgnoreCase) ? 3 : -1;
            if (branchStart < 0)
            {
                var on = message.IndexOf(" on ", StringComparison.OrdinalIgnoreCase);
                if (on >= 0) branchStart = on + 4;
            }
            var colon = message.IndexOf(':', StringComparison.Ordinal);
            if (branchStart >= 0 && colon > branchStart) branch = message[branchStart..colon];
            var current = f[0];
            var digits = current.IndexOf('{');
            if (digits >= 0 && current.EndsWith('}'))
            {
                var inside = current[(digits + 1)..^1];
                if (int.TryParse(inside, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) index = parsed;
            }
            result.Add(new GitStash(current, index.ToString(CultureInfo.InvariantCulture), message, branch, f[3], f[1], parents.Length >= 3, parents.Length));
        }
        return result;
    }

    public static List<GitRemote> ParseRemotesVerbose(string output)
    {
        var map = new Dictionary<string, (string Fetch, string Push)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0) continue;
            var name = line[..tab];
            var rest = line[(tab + 1)..].TrimEnd();
            var kind = rest.EndsWith(" (fetch)", StringComparison.Ordinal) ? "fetch"
                : rest.EndsWith(" (push)", StringComparison.Ordinal) ? "push" : string.Empty;
            if (kind.Length == 0) continue;
            var url = rest[..^(kind.Length + 3)];
            if (!map.TryGetValue(name, out var entry))
            {
                entry = (string.Empty, string.Empty);
                order.Add(name);
            }
            if (kind == "fetch") entry.Fetch = url;
            else entry.Push = url;
            map[name] = entry;
        }
        return order.Select(name =>
        {
            var e = map[name];
            return new GitRemote(name, e.Fetch, string.IsNullOrEmpty(e.Push) ? e.Fetch : e.Push);
        }).ToList();
    }

    public static List<string> ParseRemotes(string output) =>
        output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    public static List<GitTag> ParseTags(string output)
    {
        var result = new List<GitTag>();
        var records = output.Contains('\u001e', StringComparison.Ordinal)
            ? output.Split('\u001e', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim('\r', '\n').Split('\u001f'))
            : output.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(r => r.TrimEnd('\r').Split('\t'));
        foreach (var f in records)
        {
            if (f.Length < 4) continue;
            var name = f[0];
            var type = f[1];
            var oid = f[2];
            var commitOid = f.Length > 3 && f[3].Length > 0 ? f[3] : null;
            var message = f.Length > 4 && f[4].Length > 0 ? f[4] : null;
            var tagger = f.Length > 5 && f[5].Length > 0 ? f[5] : null;
            var date = f.Length > 6 && f[6].Length > 0 ? f[6] : null;
            result.Add(new GitTag(name, type == "tag", oid, commitOid, message, tagger, date));
        }
        return result;
    }

    public static List<GitWorktree> ParseWorktrees(string output)
    {
        var result = new List<GitWorktree>();
        string? path = null, head = null, branch = null, lockReason = null, prunableReason = null;
        bool bare = false, detached = false, locked = false, prunable = false;
        void Flush()
        {
            if (path is not null)
                result.Add(new GitWorktree(path, head ?? string.Empty, branch ?? string.Empty, bare, detached, locked, prunable, lockReason, prunableReason));
            path = null; head = null; branch = null; lockReason = null; prunableReason = null;
            bare = detached = locked = prunable = false;
        }
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                Flush();
                continue;
            }
            if (line.StartsWith("worktree ", StringComparison.Ordinal)) { Flush(); path = line[9..]; }
            else if (line.StartsWith("HEAD ", StringComparison.Ordinal)) head = line[5..];
            else if (line.StartsWith("branch ", StringComparison.Ordinal)) branch = line[7..].Replace("refs/heads/", string.Empty, StringComparison.Ordinal);
            else if (line == "bare") bare = true;
            else if (line == "detached") detached = true;
            else if (line == "locked") locked = true;
            else if (line.StartsWith("locked ", StringComparison.Ordinal)) { locked = true; lockReason = line[7..]; }
            else if (line == "prunable") prunable = true;
            else if (line.StartsWith("prunable ", StringComparison.Ordinal)) { prunable = true; prunableReason = line[9..]; }
        }
        Flush();
        return result;
    }

    public static List<GitSubmodule> ParseSubmodules(string output)
    {
        var result = new List<GitSubmodule>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 43) continue;
            var status = line[0];
            var rest = line[1..].Trim();
            var space = rest.IndexOf(' ');
            if (space <= 0) continue;
            var oid = rest[..space];
            var remainder = rest[(space + 1)..].Trim();
            var describe = string.Empty;
            var open = remainder.LastIndexOf(" (", StringComparison.Ordinal);
            var path = remainder;
            if (open > 0 && remainder.EndsWith(')'))
            {
                path = remainder[..open];
                describe = remainder[(open + 2)..^1];
            }
            result.Add(new GitSubmodule(path, oid, status, describe));
        }
        return result;
    }

    public static List<GitReflogEntry> ParseReflog(string output)
    {
        var result = new List<GitReflogEntry>();
        foreach (var record in output.Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = record.Trim('\r', '\n').Split('\u001f');
            if (f.Length < 6) continue;
            result.Add(new GitReflogEntry(f[0], f[1], f[2], f[3], f[4], f[5]));
        }
        return result;
    }

    public static List<GitChangedFile> ParseChangedFiles(string output)
    {
        var result = new List<GitChangedFile>();
        var tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tokens.Length; i++)
        {
            var status = tokens[i].Trim();
            if (status.Length == 0) continue;
            if (status.Contains('\t'))
            {
                var parts = status.Split('\t');
                var code = parts[0];
                if (parts.Length >= 3 && code[0] is 'R' or 'C') result.Add(new GitChangedFile(code, parts[2], parts[1]));
                else if (parts.Length >= 2) result.Add(new GitChangedFile(code, parts[1]));
                continue;
            }
            if (i + 1 >= tokens.Length) break;
            var path = tokens[++i];
            if (status.Length > 0 && status[0] is 'R' or 'C')
            {
                if (i + 1 >= tokens.Length) break;
                var newPath = tokens[++i];
                result.Add(new GitChangedFile(status, newPath, path));
                continue;
            }
            if (status[0] is 'A' or 'M' or 'D' or 'T' or 'U' or 'X' && status.Length <= 4)
                result.Add(new GitChangedFile(status, path));
        }
        return result;
    }

    public static List<GitConfigEntry> ParseConfig(string output)
    {
        var result = new List<GitConfigEntry>();
        var records = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < records.Length; i++)
        {
            var scope = records[i].Trim();
            if (i + 2 >= records.Length) break;
            var origin = records[++i];
            var keyValue = records[++i];
            var newline = keyValue.IndexOf('\n');
            if (newline >= 0)
                result.Add(new GitConfigEntry(scope, origin, keyValue[..newline], keyValue[(newline + 1)..]));
            else
                result.Add(new GitConfigEntry(scope, origin, keyValue, string.Empty));
        }
        return result;
    }

    public static GitFilePatch? ParseFilePatch(string diff)
    {
        var lines = diff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
        var headerBuilder = new StringBuilder();
        var hunks = new List<GitHunk>();
        string? currentHeader = null;
        var content = new StringBuilder();
        string? path = null, oldPath = null;
        var isBinary = false;
        var inHunk = false;
        void FlushHunk()
        {
            if (currentHeader is not null)
                hunks.Add(new GitHunk(currentHeader, content.ToString()));
            currentHeader = null;
            content.Clear();
        }
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                FlushHunk();
                inHunk = true;
                currentHeader = line + "\n";
                continue;
            }
            if (!inHunk)
            {
                if (line.StartsWith("diff --git ", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 4)
                    {
                        oldPath = StripPrefix(parts[2]);
                        path = StripPrefix(parts[3]);
                    }
                }
                else if (line.StartsWith("+++ ", StringComparison.Ordinal))
                {
                    var p = line[4..];
                    if (p != "/dev/null") path = StripPrefix(p.Trim('"'));
                }
                else if (line.StartsWith("--- ", StringComparison.Ordinal))
                {
                    var p = line[4..];
                    if (p != "/dev/null") oldPath = StripPrefix(p.Trim('"'));
                }
                else if (line.StartsWith("Binary files ", StringComparison.Ordinal) || line.StartsWith("GIT binary patch", StringComparison.Ordinal))
                {
                    isBinary = true;
                }
                headerBuilder.Append(raw).Append('\n');
            }
            else
            {
                if (line.Length > 0 && line[0] == '\\')
                {
                    content.Append(line).Append('\n');
                    continue;
                }
                content.Append(raw).Append('\n');
            }
        }
        FlushHunk();
        if (headerBuilder.Length == 0 && hunks.Count == 0) return null;
        return new GitFilePatch(headerBuilder.ToString(), path ?? oldPath ?? string.Empty, oldPath, hunks, isBinary);

        static string StripPrefix(string value)
        {
            if (value.Length > 2 && value[0] == 'a' && value[1] == '/') return value[2..];
            if (value.Length > 2 && value[0] == 'b' && value[1] == '/') return value[2..];
            return value;
        }
    }

    public static int CountLines(string output) => output.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;

    public static (string Name, string Directory) SplitPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        return slash < 0 ? (normalized, string.Empty) : (normalized[(slash + 1)..], normalized[..slash]);
    }

    public static IEnumerable<string[]> Chunk(IReadOnlyList<string> items, int size)
    {
        for (var i = 0; i < items.Count; i += size)
            yield return items.Skip(i).Take(size).ToArray();
    }
}

internal enum DiffLineKind { None, Added, Removed, FileHeader, Hunk, Meta }

internal static class GitDiffClassifier
{
    public static DiffLineKind ClassifyWithoutNeighbours(string line)
    {
        if (line.StartsWith("--- a/", StringComparison.Ordinal) || line.StartsWith("--- /dev/null", StringComparison.Ordinal)
            || line.StartsWith("+++ b/", StringComparison.Ordinal) || line.StartsWith("+++ /dev/null", StringComparison.Ordinal)
            || line.StartsWith("--- \"a/", StringComparison.Ordinal) || line.StartsWith("+++ \"b/", StringComparison.Ordinal))
            return DiffLineKind.FileHeader;
        return Classify(line, null, null);
    }

    public static DiffLineKind Classify(string line, string? previous, string? next)
    {
        if (line.Length == 0) return DiffLineKind.None;
        if (line.StartsWith("@@", StringComparison.Ordinal)) return DiffLineKind.Hunk;
        if (line.StartsWith("diff --git ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal)
            || line.StartsWith("new file mode", StringComparison.Ordinal) || line.StartsWith("deleted file mode", StringComparison.Ordinal)
            || line.StartsWith("old mode ", StringComparison.Ordinal) || line.StartsWith("new mode ", StringComparison.Ordinal)
            || line.StartsWith("similarity index ", StringComparison.Ordinal) || line.StartsWith("rename from ", StringComparison.Ordinal)
            || line.StartsWith("rename to ", StringComparison.Ordinal) || line.StartsWith("Binary files ", StringComparison.Ordinal))
            return DiffLineKind.Meta;

        if (line.StartsWith("--- ", StringComparison.Ordinal))
            return next is not null && next.StartsWith("+++ ", StringComparison.Ordinal) ? DiffLineKind.FileHeader : DiffLineKind.Removed;
        if (line.StartsWith("+++ ", StringComparison.Ordinal))
            return previous is not null && previous.StartsWith("--- ", StringComparison.Ordinal)
                   && (next is null || next.StartsWith("@@", StringComparison.Ordinal))
                ? DiffLineKind.FileHeader
                : DiffLineKind.Added;
        if (line[0] == '+') return DiffLineKind.Added;
        if (line[0] == '-') return DiffLineKind.Removed;
        return DiffLineKind.None;
    }
}
