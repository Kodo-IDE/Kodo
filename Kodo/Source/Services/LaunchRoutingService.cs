// Licensed under the GNU GPL-v3.0
using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

internal enum LaunchRouteKind
{
    OpenInExistingWindow,
    Reject,
}

internal sealed record LaunchRouteDecision(LaunchRouteKind Kind, string? ErrorCode = null, string? Message = null);

internal static class LaunchRoutingPolicy
{
    public static LaunchRouteDecision Decide(LaunchRequest request)
    {
        if (request.FolderPaths.Count > 1)
            return new LaunchRouteDecision(
                LaunchRouteKind.Reject,
                "multiple-folders-unsupported",
                "Opening multiple folders at once is not supported.");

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
    public required Func<LaunchRequest, Task<LaunchResponse>> ApplyAsync { get; init; }
}

internal sealed class LaunchWindowRouter
{
    private readonly Func<LaunchWindowTarget?> _targetProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LaunchWindowRouter(Func<LaunchWindowTarget?> targetProvider)
    {
        _targetProvider = targetProvider;
    }

    public async Task<LaunchResponse> RouteAsync(LaunchRequest request)
    {
        await _gate.WaitAsync();
        try
        {
            var decision = LaunchRoutingPolicy.Decide(request);
            if (decision.Kind == LaunchRouteKind.Reject)
                return LaunchResponse.Fail(request.RequestId, decision.ErrorCode ?? "rejected", decision.Message ?? "The launch request was rejected.");

            var target = _targetProvider();
            if (target is null)
                return LaunchResponse.Fail(request.RequestId, "no-window", "No Kodo window is ready.");

            var result = await target.ApplyAsync(request);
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
