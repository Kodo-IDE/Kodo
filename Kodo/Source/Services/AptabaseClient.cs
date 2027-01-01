// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

internal static class AptabaseClient
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static string? AppKey;
    private static string? SessionIdentifier;
    private static readonly ConcurrentQueue<(string eventName, string? message)> EventQueue = new();
    private static readonly SemaphoreSlim FlushGate = new(1, 1);
    private static Timer? FlushTimer;
    private const int BatchSize = 50;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(30);

    private static AptabaseSystemProps? SystemPropsCache;

    private static bool AnalyticsEnabled;

    private static bool DevBuildFlag;

    private static bool IsInitialized;

    public static bool IsEnabled => AnalyticsEnabled;
    public static bool IsDevBuild => DevBuildFlag;

    public static void SetEnabled(bool enabled)
    {
        if (enabled && (DevBuildFlag || string.IsNullOrWhiteSpace(AppKey)))
        {
            AnalyticsEnabled = false;
            return;
        }

        if (AnalyticsEnabled == enabled) return;

        AnalyticsEnabled = enabled;

        Console.WriteLine(
            $"[Aptabase] Data tracking {(enabled ? "enabled" : "disabled")}");

        if (!enabled)
        {
            while (EventQueue.TryDequeue(out _)) { }
            FlushTimer?.Dispose();
            FlushTimer = null;
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                await TestConnectivityAsync();
            }
            catch { }
        });
    }

    private static string? SanitizeMessage(string? message)
    {
        if (string.IsNullOrEmpty(message)) return message;

        var sanitized = message;

        sanitized = Regex.Replace(
            sanitized,
            @"([A-Za-z]:\\Users\\)[^\\]+",
            "$1<redacted>",
            RegexOptions.IgnoreCase);

        sanitized = Regex.Replace(
            sanitized,
            @"(\\\\[^\\]+\\Users\\)[^\\]+",
            "$1<redacted>",
            RegexOptions.IgnoreCase);

        sanitized = Regex.Replace(
            sanitized,
            @"(/(?:home|Users)/)[^/\s]+",
            "$1<redacted>",
            RegexOptions.IgnoreCase);

        sanitized = Regex.Replace(
            sanitized,
            @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}",
            "<redacted-email>");

        return sanitized;
    }

    private static string GetWindowsVersion()
    {
        var ver = Environment.OSVersion.Version;
        if (OperatingSystem.IsWindows())
        {
            if (ver.Build >= 22000) return $"Windows 11 (Build {ver.Build})";
            if (ver.Build >= 10240) return $"Windows 10 (Build {ver.Build})";
        }
        if (OperatingSystem.IsLinux())
        {
            try
            {
                if (File.Exists("/etc/os-release"))
                {
                    foreach (var line in File.ReadLines("/etc/os-release"))
                    {
                        if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                            return line["PRETTY_NAME=".Length..].Trim().Trim('"');
                    }
                }
            }
            catch { }
        }
        return System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    }

    public static void Initialize()
    {
        if (IsInitialized) return;
        IsInitialized = true;

        var informationalVersion = System.Reflection.Assembly
            .GetExecutingAssembly()
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        var appVersion = !string.IsNullOrEmpty(informationalVersion)
            ? informationalVersion
            : System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";

        var readableVersion = appVersion.Split('+', 2)[0];

        DevBuildFlag = readableVersion.EndsWith("-DEV", StringComparison.OrdinalIgnoreCase);

        SessionIdentifier = Guid.NewGuid().ToString();
        SystemPropsCache = new AptabaseSystemProps(
            IsDebug: System.Diagnostics.Debugger.IsAttached,
            AppVersion: readableVersion,
            SdkVersion: "kodo-aptabase@1.0.0",
            OsName: GetWindowsVersion());

        if (DevBuildFlag)
        {
            Console.WriteLine($"[Aptabase] Dev build detected ({appVersion})");
            return;
        }

        AppKey = GetAptabaseKey();

        Console.WriteLine($"[Aptabase] Initialized with session: {SessionIdentifier}");
        Console.WriteLine("[Aptabase] Initialized.");

    }

    private static string? GetAptabaseKey()
    {
        var key = KEYS.AptabaseKey;

        if (string.IsNullOrWhiteSpace(key))
        {
            Console.WriteLine("[Aptabase] WARNING: No key found, check if the file is there or if the key is set correctly.");
            KodoDiagnostics.LogWarning(
                "AptabaseClient.GetAptabaseKey",
                new InvalidOperationException("KEYS.AptabaseKey was null/empty at startup"),
                "resolving app key");
            return null;
        }

        if (key == "PLACEHOLDER")
        {
            Console.WriteLine("[Aptabase] Placeholder Key found.");
            return null;
        }

        return key;
    }

    private static async Task TestConnectivityAsync()
    {
        try
        {
            Console.WriteLine("[Aptabase] Testing connectivity to us.aptabase.com...");
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
            var response = await Client.GetAsync("https://us.aptabase.com", cts.Token);
            Console.WriteLine($"[Aptabase] ✓ Connectivity test response: {response.StatusCode}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Aptabase] CONNECTIVITY TEST FAILED: {ex.GetType().Name}: {ex.Message}");
            KodoDiagnostics.LogWarning("AptabaseClient.TestConnectivityAsync", ex, "Aptabase connectivity check");
        }
    }

    public static void TrackEvent(string eventName, string? message = null)
    {
        try
        {
            if (!AnalyticsEnabled)
            {
                Console.WriteLine($"[Aptabase] Data tracking disabled, skipping event: {eventName}");
                return;
            }

            if (string.IsNullOrEmpty(SessionIdentifier))
            {
                Console.WriteLine($"[Aptabase] Session not initialized, skipping event: {eventName}");
                return;
            }

            EventQueue.Enqueue((eventName, SanitizeMessage(message)));
            Console.WriteLine($"[Aptabase] Queued event: {eventName}");

            if (EventQueue.Count >= BatchSize)
            {
                _ = FlushAsync();
            }
            else
            {
                FlushTimer ??= new Timer(_ => _ = FlushAsync(), null, FlushInterval, FlushInterval);
                FlushTimer.Change(FlushInterval, FlushInterval);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Aptabase] Error in TrackEvent: {ex.Message}");
            KodoDiagnostics.LogWarning("AptabaseClient.TrackEvent", ex, $"event={eventName}");
        }
    }

    public static async Task FlushAsync()
    {
        if (!await FlushGate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            if (!AnalyticsEnabled)
            {
                while (EventQueue.TryDequeue(out _)) { }
                return;
            }

            if (EventQueue.Count == 0) return;

            Console.WriteLine($"[Aptabase] Flushing {EventQueue.Count} queued event(s)");

            var batch = new List<AptabaseEvent>();
            while (EventQueue.TryDequeue(out var item) && batch.Count < BatchSize)
            {
                batch.Add(new AptabaseEvent(
                    Timestamp: DateTime.UtcNow.ToString("O"),
                    SessionId: SessionIdentifier!,
                    EventName: item.eventName,
                    SystemProps: SystemPropsCache!,
                    Props: string.IsNullOrEmpty(item.message)
                                     ? null
                                     : new Dictionary<string, string> { ["message"] = item.message }
                ));
            }

            await SendBatchAsync(batch).ConfigureAwait(false);
            if (!EventQueue.IsEmpty)
                _ = Task.Delay(200).ContinueWith(_ => _ = FlushAsync());
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Aptabase] Error in FlushAsync: {ex.Message}");
            KodoDiagnostics.LogWarning("AptabaseClient.FlushAsync", ex, "flushing queued events");
        }
        finally { FlushGate.Release(); }
    }

    private static async Task SendBatchAsync(List<AptabaseEvent> events)
    {
        try
        {
            if (string.IsNullOrEmpty(SessionIdentifier) || events.Count == 0)
                return;

            var json = JsonSerializer.Serialize(events);
            Console.WriteLine($"[Aptabase] Sending {events.Count} event(s).");

            var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            var url = "https://us.aptabase.com/api/v0/events";

            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
            request.Headers.Add("App-Key", AppKey);

            var response = await Client.SendAsync(request, cts.Token);
            Console.WriteLine($"[Aptabase] ✓ Response status: {response.StatusCode}");

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                Console.WriteLine($"[Aptabase] Response body: {body}");
                KodoDiagnostics.LogWarning(
                    "AptabaseClient.SendBatchAsync",
                    new InvalidOperationException($"Aptabase returned {(int)response.StatusCode} {response.StatusCode}: {body}"),
                    $"eventCount={events.Count}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Aptabase] Error: {ex.GetType().Name}: {ex.Message}");
            KodoDiagnostics.LogWarning("AptabaseClient.SendBatchAsync", ex, $"eventCount={events.Count}");
        }
    }
}

internal sealed record AptabaseSystemProps(
    [property: JsonPropertyName("isDebug")] bool IsDebug,
    [property: JsonPropertyName("appVersion")] string AppVersion,
    [property: JsonPropertyName("sdkVersion")] string SdkVersion,
    [property: JsonPropertyName("osName")] string OsName);

internal sealed record AptabaseEvent(
    [property: JsonPropertyName("timestamp")] string Timestamp,
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("eventName")] string EventName,
    [property: JsonPropertyName("systemProps")] AptabaseSystemProps SystemProps,
    [property: JsonPropertyName("props")] Dictionary<string, string>? Props);
