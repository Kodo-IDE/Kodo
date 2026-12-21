// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kodo;

internal enum LaunchWindowIntent
{
    Default,
    NewWindow,
    ReuseWindow,
}

internal sealed class LaunchGoToTarget
{
    public string FilePath { get; set; } = string.Empty;
    public int Line { get; set; } = 1;
    public int Column { get; set; } = 1;
}

internal sealed class LaunchRequest
{
    public const string ProtocolName = "kodo-launch";
    public const int CurrentVersion = 1;
    public const int MaximumPathCount = 1024;

    public string Protocol { get; set; } = ProtocolName;
    public int Version { get; set; } = CurrentVersion;
    public string RequestId { get; set; } = Guid.NewGuid().ToString("N");
    public List<string> FilePaths { get; set; } = [];
    public List<string> FolderPaths { get; set; } = [];
    public LaunchWindowIntent WindowIntent { get; set; }
    public LaunchGoToTarget? GoTo { get; set; }
    public string? WorkingDirectory { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

internal sealed class LaunchCommandOptions
{
    public bool Relaunch { get; set; }
    public bool ResetKodo { get; set; }
    public bool SafeMode { get; set; }
    public bool Worker { get; set; }
}

internal sealed class LaunchParseResult
{
    public LaunchRequest? Request { get; init; }
    public LaunchCommandOptions Options { get; init; } = new();
    public string? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }
    public bool Success => ErrorCode is null && Request is not null;
}

internal enum LaunchStartupDecisionKind
{
    StartPrimary,
    Handoff,
    Reject,
}

internal sealed record LaunchStartupDecision(
    LaunchStartupDecisionKind Kind,
    string? ErrorCode = null,
    string? ErrorMessage = null);

internal static class LaunchStartupPolicy
{
    public const string StartupOptionRequiresRestartCode = "startup-option-requires-restart";
    public const string RelaunchTimeoutCode = "relaunch-timeout";
    public const string RelaunchTimeoutMessage = "Kodo is still running and did not close in time to relaunch. Close Kodo and try again.";

    public static LaunchStartupDecision Decide(bool primaryAcquired, LaunchCommandOptions options)
    {
        if (primaryAcquired)
            return new LaunchStartupDecision(LaunchStartupDecisionKind.StartPrimary);

        if (options.Relaunch)
            return new LaunchStartupDecision(LaunchStartupDecisionKind.Reject, RelaunchTimeoutCode, RelaunchTimeoutMessage);

        if (options.SafeMode || options.ResetKodo)
            return new LaunchStartupDecision(
                LaunchStartupDecisionKind.Reject,
                StartupOptionRequiresRestartCode,
                BuildStartupOptionMessage(options));

        return new LaunchStartupDecision(LaunchStartupDecisionKind.Handoff);
    }

    public static bool ShouldActivateSafeMode(bool primaryAcquired, LaunchCommandOptions options) =>
        primaryAcquired && options.SafeMode;

    private static string BuildStartupOptionMessage(LaunchCommandOptions options)
    {
        var flags = new List<string>();
        if (options.SafeMode) flags.Add("--safe-mode");
        if (options.ResetKodo) flags.Add("--reset-kodo");
        return $"Kodo is already running. These options only apply when Kodo starts: {string.Join(" and ", flags)}. Close Kodo first, or start Kodo with --relaunch and the option.";
    }
}

internal static class LaunchRequestJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        MaxDepth = 16,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };
}

internal static class LaunchRequestSerializer
{
    public static string Serialize(LaunchRequest request) =>
        JsonSerializer.Serialize(request, LaunchRequestJson.Options);

    public static LaunchParseResult Deserialize(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return Invalid("empty-request", "The launch request is empty.");

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !HasProperty(document.RootElement, "protocol") ||
                !HasProperty(document.RootElement, "version") ||
                !HasProperty(document.RootElement, "requestId"))
                return Invalid("malformed-json", "The launch request is missing required fields.");
        }
        catch (JsonException)
        {
            return Invalid("malformed-json", "The launch request is not valid JSON or has invalid fields.");
        }

        LaunchRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<LaunchRequest>(payload, LaunchRequestJson.Options);
        }
        catch (JsonException)
        {
            return Invalid("malformed-json", "The launch request is not valid JSON or has invalid fields.");
        }
        catch (NotSupportedException)
        {
            return Invalid("malformed-json", "The launch request contains an unsupported value.");
        }

        if (request is null)
            return Invalid("malformed-json", "The launch request is missing.");

        if (!string.Equals(request.Protocol, LaunchRequest.ProtocolName, StringComparison.Ordinal))
            return Invalid("unsupported-protocol", "The launch request protocol is not supported.");

        if (request.Version != LaunchRequest.CurrentVersion)
            return Invalid("unsupported-version", $"The launch request version {request.Version} is not supported.");

        if (!Enum.IsDefined(typeof(LaunchWindowIntent), request.WindowIntent))
            return Invalid("invalid-window-intent", "The launch window intent is not valid.");

        if (string.IsNullOrWhiteSpace(request.RequestId) || request.RequestId.Length > 128)
            return Invalid("invalid-request-id", "The launch request id is missing or too long.");

        var files = request.FilePaths ?? [];
        var folders = request.FolderPaths ?? [];
        if (files.Count + folders.Count > LaunchRequest.MaximumPathCount)
            return Invalid("too-many-paths", "The launch request contains too many paths.");

        foreach (var path in files.Concat(folders))
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                return Invalid("invalid-path", "Every launch path must be a non-empty absolute path.");
        }

        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory) && !Path.IsPathFullyQualified(request.WorkingDirectory))
            return Invalid("invalid-working-directory", "The launch working directory must be absolute.");

        if (request.GoTo is { } goTo)
        {
            if (string.IsNullOrWhiteSpace(goTo.FilePath) || !Path.IsPathFullyQualified(goTo.FilePath))
                return Invalid("invalid-goto-target", "The goto file path must be absolute.");
            if (goTo.Line < 1 || goTo.Column < 1)
                return Invalid("invalid-goto-target", "The goto line and column must be positive.");
        }

        request.FilePaths = files
            .Distinct(FileSystemPaths.Comparer)
            .ToList();
        request.FolderPaths = folders
            .Distinct(FileSystemPaths.Comparer)
            .ToList();

        if (request.GoTo is { } target && !request.FilePaths.Contains(target.FilePath, FileSystemPaths.Comparer))
            request.FilePaths.Add(target.FilePath);

        return new LaunchParseResult { Request = request };
    }

    private static bool HasProperty(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static LaunchParseResult Invalid(string code, string message) =>
        new() { ErrorCode = code, ErrorMessage = message };
}

internal static class LaunchRequestParser
{
    public static LaunchRequest CreatePathRequest(string? path, string? workingDirectory = null)
    {
        var request = new LaunchRequest();
        if (string.IsNullOrWhiteSpace(path)) return request;

        var directory = ResolveWorkingDirectory(workingDirectory);
        if (TryResolvePath(path, directory, out var resolved, out _))
        {
            if (Directory.Exists(resolved))
                request.FolderPaths.Add(resolved);
            else
                request.FilePaths.Add(resolved);
            request.WorkingDirectory = directory;
        }
        return request;
    }

    public static LaunchParseResult Parse(string[]? args, string? workingDirectory = null)
    {
        var options = new LaunchCommandOptions();
        var request = new LaunchRequest();
        if (args is not { Length: > 0 }) return new LaunchParseResult { Request = request, Options = options };

        var directory = ResolveWorkingDirectory(workingDirectory);
        request.WorkingDirectory = directory;
        var endOfOptions = false;
        var sawGoTo = false;

        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index] ?? string.Empty;

            if (!endOfOptions)
            {
                if (argument == "--")
                {
                    endOfOptions = true;
                    continue;
                }

                if (Is(argument, "--relaunch"))
                {
                    options.Relaunch = true;
                    continue;
                }

                if (Is(argument, "--reset-kodo"))
                {
                    options.ResetKodo = true;
                    continue;
                }

                if (Is(argument, "--safe-mode"))
                {
                    options.SafeMode = true;
                    continue;
                }

                if (Is(argument, "--insight-worker"))
                {
                    options.Worker = true;
                    continue;
                }

                if (Is(argument, "--new-window") || argument == "-n")
                {
                    if (!TrySetIntent(request, LaunchWindowIntent.NewWindow, out var conflict))
                        return conflict;
                    continue;
                }

                if (Is(argument, "--reuse-window") || argument == "-r")
                {
                    if (!TrySetIntent(request, LaunchWindowIntent.ReuseWindow, out var conflict))
                        return conflict;
                    continue;
                }

                if (Is(argument, "--goto") || argument == "-g")
                {
                    if (sawGoTo)
                        return Invalid("duplicate-goto", "Use --goto only once.");
                    if (++index >= args.Length)
                        return Invalid("missing-goto-value", "The --goto option requires a file:line[:column] value.");
                    if (!TryAddGoTo(request, args[index] ?? string.Empty, directory, out var gotoError))
                        return gotoError;
                    sawGoTo = true;
                    continue;
                }

                if (argument.StartsWith("--goto=", StringComparison.OrdinalIgnoreCase))
                {
                    if (sawGoTo)
                        return Invalid("duplicate-goto", "Use --goto only once.");
                    if (!TryAddGoTo(request, argument["--goto=".Length..], directory, out var gotoError))
                        return gotoError;
                    sawGoTo = true;
                    continue;
                }

                if (argument.StartsWith("-", StringComparison.Ordinal))
                    return Invalid("unsupported-option", $"Unsupported option '{argument}'. Use -- before paths that begin with a dash.");
            }

            if (argument.Length == 0)
                return Invalid("invalid-path", "A path argument is empty.");
            if (!TryAddPath(request, argument, directory, out var pathError))
                return pathError;
        }

        request.FilePaths = request.FilePaths.Distinct(FileSystemPaths.Comparer).ToList();
        request.FolderPaths = request.FolderPaths.Distinct(FileSystemPaths.Comparer).ToList();
        return new LaunchParseResult { Request = request, Options = options };
    }

    private static bool TrySetIntent(LaunchRequest request, LaunchWindowIntent intent, out LaunchParseResult failure)
    {
        failure = null!;
        if (request.WindowIntent != LaunchWindowIntent.Default && request.WindowIntent != intent)
        {
            failure = Invalid("conflicting-window-intent", "Use either --new-window or --reuse-window, not both.");
            return false;
        }
        request.WindowIntent = intent;
        return true;
    }

    private static bool TryAddGoTo(LaunchRequest request, string value, string directory, out LaunchParseResult failure)
    {
        failure = null!;
        if (!TryParseGoToTarget(value, directory, out var target, out var code, out var message))
        {
            failure = Invalid(code!, message!);
            return false;
        }

        request.GoTo = target;
        if (!request.FilePaths.Contains(target!.FilePath, FileSystemPaths.Comparer))
            request.FilePaths.Add(target.FilePath);
        return true;
    }

    private static bool TryParseGoToTarget(
        string value, string directory, out LaunchGoToTarget? target, out string? errorCode, out string? errorMessage)
    {
        target = null;
        errorCode = null;
        errorMessage = null;
        var trimmed = value.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            errorCode = "invalid-goto-target";
            errorMessage = "The --goto value is empty.";
            return false;
        }

        var lastColon = trimmed.LastIndexOf(':');
        if (lastColon <= 0 || lastColon == trimmed.Length - 1 ||
            !int.TryParse(trimmed[(lastColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var lastNumber) ||
            lastNumber < 1)
        {
            errorCode = "invalid-goto-target";
            errorMessage = "The --goto value must use file:line or file:line:column.";
            return false;
        }

        var head = trimmed[..lastColon];
        var filePart = head;
        var line = lastNumber;
        var column = 1;
        var previousColon = head.LastIndexOf(':');
        if (previousColon > 0 &&
            int.TryParse(head[(previousColon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var lineNumber) &&
            lineNumber >= 1)
        {
            filePart = head[..previousColon];
            line = lineNumber;
            column = lastNumber;
        }

        if (string.IsNullOrWhiteSpace(filePart) || !TryResolvePath(filePart, directory, out var filePath, out errorCode))
        {
            errorCode ??= "invalid-goto-target";
            errorMessage ??= "The --goto file path is not valid.";
            return false;
        }

        target = new LaunchGoToTarget { FilePath = filePath, Line = line, Column = column };
        return true;
    }

    private static bool TryAddPath(LaunchRequest request, string raw, string directory, out LaunchParseResult failure)
    {
        failure = null!;
        if (!TryResolvePath(raw, directory, out var resolved, out var code))
        {
            failure = Invalid(code!, $"The path '{raw}' is not valid.");
            return false;
        }

        if (Directory.Exists(resolved))
            request.FolderPaths.Add(resolved);
        else
            request.FilePaths.Add(resolved);
        return true;
    }

    private static bool TryResolvePath(string raw, string directory, out string resolved, out string? errorCode)
    {
        resolved = string.Empty;
        errorCode = null;
        var trimmed = raw.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            errorCode = "invalid-path";
            return false;
        }

        try
        {
            resolved = Path.GetFullPath(trimmed, directory);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errorCode = "invalid-path";
            return false;
        }
    }

    private static string ResolveWorkingDirectory(string? workingDirectory)
    {
        var directory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory!;
        try { return Path.GetFullPath(directory); }
        catch { return Environment.CurrentDirectory; }
    }

    private static bool Is(string value, string expected) =>
        string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

    private static LaunchParseResult Invalid(string code, string message) =>
        new() { ErrorCode = code, ErrorMessage = message };
}
