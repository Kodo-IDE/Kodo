// Licensed under the GNU GPL-v3.0
using Kodo;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitSourceControl;

internal sealed record GitResult(int ExitCode, string Output, string Error, bool TimedOut = false, bool Cancelled = false)
{
    public bool Success => ExitCode == 0;
    public bool HasOutput => !string.IsNullOrWhiteSpace(Output);
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
}

internal enum GitErrorKind
{
    None,
    NotARepository,
    NotFound,
    Authentication,
    Network,
    Conflict,
    Rejected,
    Hook,
    Lock,
    MissingIdentity,
    Cancelled,
    Timeout,
    Unknown
}

internal sealed record GitErrorInfo(GitErrorKind Kind, string Message, string Guidance, GitResult Result)
{
    public bool IsRecoverable => Kind is GitErrorKind.Conflict or GitErrorKind.Rejected or GitErrorKind.Lock;
}

internal static class GitErrorClassifier
{
    public static GitErrorInfo Classify(GitResult result)
    {
        if (result.Success) return new GitErrorInfo(GitErrorKind.None, string.Empty, string.Empty, result);
        if (result.Cancelled) return new GitErrorInfo(GitErrorKind.Cancelled, RegionalSpelling.Apply("The Git operation was cancelled."), string.Empty, result);
        if (result.TimedOut) return new GitErrorInfo(GitErrorKind.Timeout, "The Git operation timed out.", "Try again, or run the command in the integrated terminal if it needs interaction.", result);

        var text = string.Concat(result.Error, "\n", result.Output).Trim();
        var lower = text.ToLowerInvariant();
        var message = CleanMessage(text, result.ExitCode);

        if (lower.Contains("not a git repository", StringComparison.Ordinal))
            return new GitErrorInfo(GitErrorKind.NotARepository, message, "Open a folder inside a Git repository or initialize one.", result);
        if (lower.Contains("authentication failed", StringComparison.Ordinal)
            || lower.Contains("could not read username", StringComparison.Ordinal)
            || lower.Contains("could not read password", StringComparison.Ordinal)
            || lower.Contains("permission denied (publickey", StringComparison.Ordinal)
            || lower.Contains("terminal prompts disabled", StringComparison.Ordinal)
            || lower.Contains("askpass", StringComparison.Ordinal))
            return new GitErrorInfo(GitErrorKind.Authentication, message, "Check your credentials or configure a credential helper. Use Run in Terminal for commands that ask for a login.", result);
        if (lower.Contains("could not resolve host", StringComparison.Ordinal)
            || lower.Contains("unable to access", StringComparison.Ordinal)
            || lower.Contains("connection timed out", StringComparison.Ordinal)
            || lower.Contains("failed to connect", StringComparison.Ordinal)
            || lower.Contains("network is unreachable", StringComparison.Ordinal)
            || lower.Contains("operation timed out", StringComparison.Ordinal))
            return new GitErrorInfo(GitErrorKind.Network, message, "Check the network connection and the remote URL, then try again.", result);
        if (lower.Contains("conflict", StringComparison.Ordinal)
            || lower.Contains("needs merge", StringComparison.Ordinal)
            || lower.Contains("unmerged files", StringComparison.Ordinal)
            || lower.Contains("automatic merge failed", StringComparison.Ordinal)
            || lower.Contains("could not apply", StringComparison.Ordinal)
            || lower.Contains("would be overwritten by merge", StringComparison.Ordinal)
            || lower.Contains("please commit your changes or stash them", StringComparison.Ordinal))
            return new GitErrorInfo(GitErrorKind.Conflict, message, "Resolve the conflicted files or local changes, stage what should be kept, then continue the operation or retry. You can also skip or abort a paused operation.", result);
        if (lower.Contains("[rejected]", StringComparison.Ordinal)
            || lower.Contains("non-fast-forward", StringComparison.Ordinal)
            || lower.Contains("fetch first", StringComparison.Ordinal)
            || lower.Contains("failed to push some refs", StringComparison.Ordinal))
            return new GitErrorInfo(GitErrorKind.Rejected, message, "Fetch and integrate the remote changes first. Use force-with-lease only when you intend to replace remote history.", result);
        if (lower.Contains("hook", StringComparison.Ordinal) && (lower.Contains("declined", StringComparison.Ordinal) || lower.Contains("failed", StringComparison.Ordinal)))
            return new GitErrorInfo(GitErrorKind.Hook, message, "A Git hook stopped the operation. Read the hook output and fix the reported problem.", result);
        if (lower.Contains("index.lock", StringComparison.Ordinal)
            || lower.Contains("unable to create", StringComparison.Ordinal) && lower.Contains("lock", StringComparison.Ordinal))
            return new GitErrorInfo(GitErrorKind.Lock, message, "Another Git process may be using this repository. Wait for it to finish, then try again.", result);
        if (lower.Contains("please tell me who you are", StringComparison.Ordinal)
            || lower.Contains("empty ident name", StringComparison.Ordinal)
            || lower.Contains("unable to auto-detect email", StringComparison.Ordinal))
            return new GitErrorInfo(GitErrorKind.MissingIdentity, message, "Set user.name and user.email in your Git configuration before you commit.", result);
        return new GitErrorInfo(GitErrorKind.Unknown, message, "Read the error output and try again.", result);
    }

    private static string CleanMessage(string text, int exitCode)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return $"Git exited with code {exitCode}.";
        return trimmed;
    }
}

internal static class GitProcess
{
    private const int MaxCapturedCharacters = 1_000_000;
    private const int MaxErrorCharacters = 64_000;

    public static Task<GitResult> RunAsync(
        string workingDirectory,
        IEnumerable<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        => RunAsync(workingDirectory, arguments, timeout, cancellationToken, null, null);

    public static async Task<GitResult> RunAsync(
        string workingDirectory,
        IEnumerable<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        string? standardInput,
        IReadOnlyDictionary<string, string?>? environment)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(workingDirectory) || !System.IO.Directory.Exists(workingDirectory))
            return new GitResult(-1, string.Empty, "The Git working directory does not exist.");

        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = standardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        var argumentList = arguments as IReadOnlyList<string> ?? new List<string>(arguments);
        var literalPathspecs = !(argumentList.Count > 0 && argumentList[0] == "stash");
        if (literalPathspecs) startInfo.ArgumentList.Add("--literal-pathspecs");
        foreach (var argument in argumentList)
            startInfo.ArgumentList.Add(argument);

        startInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        startInfo.Environment["GIT_PAGER"] = "cat";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GIT_EDITOR"] = "true";
        startInfo.Environment["GIT_MERGE_AUTOEDIT"] = "no";
        startInfo.Environment.Remove("GIT_SEQUENCE_EDITOR");
        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                if (pair.Value is null) startInfo.Environment.Remove(pair.Key);
                else startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                return new GitResult(-1, string.Empty, "Git could not be started.");

            var outputTask = ReadLimitedAsync(process.StandardOutput, MaxCapturedCharacters);
            var errorTask = ReadLimitedAsync(process.StandardError, MaxErrorCharacters);
            Task? inputTask = null;
            if (standardInput is not null)
            {
                inputTask = WriteInputAsync(process, standardInput);
            }

            using var timeoutSource = new CancellationTokenSource(timeout);
            using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutSource.Token);
            try
            {
                await process.WaitForExitAsync(linkedSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                var timeoutOutput = await SafeReadAsync(outputTask).ConfigureAwait(false);
                var timeoutError = await SafeReadAsync(errorTask).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException(cancellationToken);
                return new GitResult(-1, timeoutOutput, string.IsNullOrWhiteSpace(timeoutError) ? "Git operation timed out." : timeoutError, TimedOut: true);
            }

            if (inputTask is not null)
            {
                try { await inputTask.ConfigureAwait(false); } catch { }
            }
            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            return new GitResult(process.ExitCode, output, error);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new GitResult(-1, string.Empty, "Git was not found. Install Git and make sure it is on PATH.");
        }
        catch (InvalidOperationException ex)
        {
            return new GitResult(-1, string.Empty, ex.Message);
        }
    }

    private static async Task WriteInputAsync(Process process, string text)
    {
        try
        {
            await process.StandardInput.WriteAsync(text.AsMemory()).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch
        {
        }
    }

    private static async Task<string> SafeReadAsync(Task<string> task)
    {
        try { return await task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch { return string.Empty; }
    }

    private static async Task<string> ReadLimitedAsync(System.IO.StreamReader reader, int maximum)
    {
        var builder = new StringBuilder(Math.Min(maximum, 16_384));
        var buffer = new char[8_192];
        var truncated = false;
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (count == 0) break;
            var remaining = maximum - builder.Length;
            if (count > remaining) truncated = true;
            if (remaining > 0)
                builder.Append(buffer, 0, Math.Min(count, remaining));
        }
        if (truncated)
            builder.AppendLine().Append("[Output truncated]");
        return builder.ToString();
    }
}
