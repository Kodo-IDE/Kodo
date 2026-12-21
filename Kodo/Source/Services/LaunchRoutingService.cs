// Licensed under the GNU GPL-v3.0
using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

internal static class WindowOpenModes
{
    public const string Default = "default";
    public const string On = "on";
    public const string Off = "off";

    public static string Normalize(string? value)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (string.Equals(normalized, On, StringComparison.OrdinalIgnoreCase)) return On;
        if (string.Equals(normalized, Off, StringComparison.OrdinalIgnoreCase)) return Off;
        return Default;
    }
}

internal sealed record WindowOpenSettings(string OpenFilesInNewWindow, string OpenFoldersInNewWindow);

internal enum LaunchRouteKind
{
    OpenInExistingWindow,
    OpenInNewWindow,
    Reject,
}

internal sealed record LaunchRouteDecision(LaunchRouteKind Kind, string? ErrorCode = null, string? Message = null);

internal static class LaunchRoutingPolicy
{
    public const string NewWindowUnsupportedCode = "new-window-unsupported";
    public const string NewWindowUnsupportedMessage = "New window support is not available yet. Use --reuse-window to open in the existing window.";

    public static LaunchRouteDecision Decide(
        LaunchRequest request,
        WindowOpenSettings settings,
        bool hasExistingWindow,
        string? existingFolderPath = null)
    {
        if (request.FolderPaths.Count > 1)
            return new LaunchRouteDecision(
                LaunchRouteKind.Reject,
                "multiple-folders-unsupported",
                "Opening multiple folders at once is not supported.");

        if (request.WindowIntent == LaunchWindowIntent.NewWindow)
            return new LaunchRouteDecision(LaunchRouteKind.OpenInNewWindow);

        if (request.WindowIntent == LaunchWindowIntent.ReuseWindow)
            return hasExistingWindow
                ? new LaunchRouteDecision(LaunchRouteKind.OpenInExistingWindow)
                : new LaunchRouteDecision(LaunchRouteKind.OpenInNewWindow);

        if (!hasExistingWindow)
            return new LaunchRouteDecision(LaunchRouteKind.OpenInNewWindow);

        if (request.FolderPaths.Count == 0 && request.FilePaths.Count == 0)
            return new LaunchRouteDecision(LaunchRouteKind.OpenInExistingWindow);

        var hasFolder = request.FolderPaths.Count > 0;
        var mode = WindowOpenModes.Normalize(hasFolder ? settings.OpenFoldersInNewWindow : settings.OpenFilesInNewWindow);
        if (mode == WindowOpenModes.On)
            return new LaunchRouteDecision(LaunchRouteKind.OpenInNewWindow);
        if (mode == WindowOpenModes.Off)
            return new LaunchRouteDecision(LaunchRouteKind.OpenInExistingWindow);

        if (hasFolder && !string.IsNullOrWhiteSpace(existingFolderPath) &&
            !FileSystemPaths.Equals(existingFolderPath, request.FolderPaths[0]))
            return new LaunchRouteDecision(LaunchRouteKind.OpenInNewWindow);

        return new LaunchRouteDecision(LaunchRouteKind.OpenInExistingWindow);
    }
}

internal sealed class LaunchResponse
{
    public string RequestId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? ErrorCode { get; set; }
    public string? Message { get; set; }
    public string Route { get; set; } = string.Empty;

    public static LaunchResponse Ok(string requestId, string route, string? message = null) => new()
    {
        RequestId = requestId,
        Success = true,
        Route = route,
        Message = message,
    };

    public static LaunchResponse Fail(string requestId, string errorCode, string message) => new()
    {
        RequestId = requestId,
        Success = false,
        ErrorCode = errorCode,
        Message = message,
    };

    public static bool IsTransportFailureCode(string? code) =>
        code is "handoff-failed" or "handoff-timeout" or "invalid-response";

    public static LaunchResponse Deserialize(string? payload, string requestId)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return Fail(requestId, "invalid-response", "The primary instance returned an empty response.");
        try
        {
            var response = JsonSerializer.Deserialize<LaunchResponse>(payload, LaunchRequestJson.Options);
            if (response is null)
                return Fail(requestId, "invalid-response", "The primary instance returned an invalid response.");
            if (string.IsNullOrWhiteSpace(response.RequestId))
                response.RequestId = requestId;
            return response;
        }
        catch (JsonException)
        {
            return Fail(requestId, "invalid-response", "The primary instance returned an invalid response.");
        }
    }
}

internal sealed class LaunchWindowTarget
{
    public Func<string?> FolderPathProvider { get; init; } = static () => null;
    public required Func<LaunchRequest, Task<LaunchResponse>> ApplyAsync { get; init; }
}

internal sealed class LaunchWindowRouter
{
    private readonly Func<LaunchWindowTarget?> _targetProvider;
    private readonly Func<WindowOpenSettings> _settingsProvider;
    private readonly bool _supportsMultipleWindows;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LaunchWindowRouter(
        Func<LaunchWindowTarget?> targetProvider,
        Func<WindowOpenSettings> settingsProvider,
        bool supportsMultipleWindows = false)
    {
        _targetProvider = targetProvider;
        _settingsProvider = settingsProvider;
        _supportsMultipleWindows = supportsMultipleWindows;
    }

    public async Task<LaunchResponse> RouteAsync(LaunchRequest request)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var target = _targetProvider();
            var decision = LaunchRoutingPolicy.Decide(
                request,
                _settingsProvider(),
                target is not null,
                target?.FolderPathProvider());

            if (decision.Kind == LaunchRouteKind.Reject)
                return LaunchResponse.Fail(request.RequestId, decision.ErrorCode ?? "rejected", decision.Message ?? "The launch request was rejected.");

            if (decision.Kind == LaunchRouteKind.OpenInNewWindow)
            {
                if (_supportsMultipleWindows)
                    return LaunchResponse.Fail(request.RequestId, "new-window-unavailable", "No new window host is configured.");
                if (target is not null)
                    return LaunchResponse.Fail(request.RequestId, LaunchRoutingPolicy.NewWindowUnsupportedCode, LaunchRoutingPolicy.NewWindowUnsupportedMessage);
                return LaunchResponse.Fail(request.RequestId, "no-window", "No Kodo window is ready.");
            }

            if (target is null)
                return LaunchResponse.Fail(request.RequestId, "no-window", "No Kodo window is ready.");

            var result = await target.ApplyAsync(request).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(result.RequestId))
                result.RequestId = request.RequestId;
            if (string.IsNullOrWhiteSpace(result.Route))
                result.Route = request.FilePaths.Count == 0 && request.FolderPaths.Count == 0 ? "focused" : "reused";
            return result;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("Launch request routing failed.", ex);
            return LaunchResponse.Fail(request.RequestId, "routing-error", ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }
}
