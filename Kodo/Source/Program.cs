// Licensed under the GNU GPL-v3.0
using Avalonia;
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Kodo;

class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint dwProcessId);

    internal static LaunchParseResult? PreresolvedLaunch { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            try { AttachConsole(0xFFFFFFFF); } catch { }
        }
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        if (InsightWorker.IsWorkerRequest(args))
            return InsightWorker.Run(args);

        var parsed = LaunchRequestParser.Parse(args, Environment.CurrentDirectory);
        PreresolvedLaunch = parsed;
        if (!parsed.Success || parsed.Request is null)
        {
            ReportLaunchFailure(parsed.ErrorCode ?? "invalid-request", parsed.ErrorMessage ?? "The launch arguments are invalid.");
            return 2;
        }

        var primaryAcquired = SingleInstance.TryAcquire(parsed.Options.Relaunch);
        if (!primaryAcquired)
        {
            var startupDecision = LaunchStartupPolicy.Decide(primaryAcquired: false, parsed.Options);
            if (startupDecision.Kind == LaunchStartupDecisionKind.Reject)
            {
                ReportLaunchFailure(startupDecision.ErrorCode ?? "launch-rejected", startupDecision.ErrorMessage ?? "The launch request was rejected.");
                return 1;
            }

            var response = SingleInstance.SendActivationRequest(parsed.Request, SingleInstance.HandoffTimeout);
            if (response.Success) return 0;

            if (!LaunchResponse.IsTransportFailureCode(response.ErrorCode) || !SingleInstance.TryAcquire(waitForPreviousInstance: false))
            {
                ReportLaunchFailure(response.ErrorCode ?? "handoff-failed", response.Message ?? "The launch request could not be handed to the primary Kodo instance.");
                return 1;
            }
            primaryAcquired = true;
        }

        if (LaunchStartupPolicy.ShouldActivateSafeMode(primaryAcquired, parsed.Options))
            SafeModeSession.Activate(SafeModeActivationSource.CommandLine, "started with --safe-mode");

        SingleInstance.StartListening();
        KodoPaths.MigrateLegacyData();
        StartupRecovery.Begin(SafeModeSession.IsActive, allowPrompt: true);

        var app = BuildAvaloniaApp();

        try
        {
            app.StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            Task.Run(async () => await AptabaseClient.FlushAsync()).Wait(TimeSpan.FromSeconds(2));
            SingleInstance.Release();
        }
        return 0;
    }

    private static void ReportLaunchFailure(string code, string message)
    {
        try { Console.Error.WriteLine($"Kodo launch failed ({code}): {message}"); } catch { }
        try { KodoDiagnostics.LogWarning("Kodo launch failed", new InvalidOperationException($"{code}: {message}"), operation: "Launch request"); } catch { }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                UseCompositionSwapChain = string.Equals(Environment.GetEnvironmentVariable("KODO_COMPOSITION_SWAPCHAIN"), "1", StringComparison.Ordinal),
            })
            .WithInterFont()
            .LogToTrace();
}

internal static class SingleInstance
{
    public static readonly TimeSpan HandoffTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RelaunchTimeout = TimeSpan.FromSeconds(20);
    private static readonly string MutexName = OperatingSystem.IsWindows()
        ? $@"Local\Kodo_SingleInstance_Mutex_9F3E2C1A_{VersionSuffix()}"
        : $"Kodo_SingleInstance_Mutex_9F3E2C1A_{VersionSuffix()}";
    private static readonly string PipeName = $"Kodo_SingleInstance_Pipe_9F3E2C1A_{VersionSuffix()}";

    private static SingleInstanceLock? InstanceLock;
    private static SingleInstanceIpcServer? Server;
    private static TaskCompletionSource<Func<LaunchRequest, Task<LaunchResponse>>> HandlerReady = CreateHandlerReady();

    private static TaskCompletionSource<Func<LaunchRequest, Task<LaunchResponse>>> CreateHandlerReady() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string VersionSuffix()
    {
        var informationalVersion = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        var version = string.IsNullOrEmpty(informationalVersion)
            ? "0.0.0"
            : informationalVersion.Split('+', 2)[0];

        return version.Replace('.', '_');
    }

    public static bool TryAcquire(bool waitForPreviousInstance = false)
    {
        var timeout = waitForPreviousInstance ? RelaunchTimeout : TimeSpan.Zero;
        InstanceLock = SingleInstanceLock.TryAcquire(MutexName, timeout);
        return InstanceLock is not null;
    }

    public static void Release()
    {
        try { Server?.Dispose(); } catch { }
        Server = null;
        InstanceLock?.Dispose();
        InstanceLock = null;
    }

    public static void StartListening()
    {
        HandlerReady = CreateHandlerReady();
        Server = new SingleInstanceIpcServer(PipeName, async request =>
        {
            var handler = await HandlerReady.Task.WaitAsync(TimeSpan.FromSeconds(45)).ConfigureAwait(false);
            return await handler(request).ConfigureAwait(false);
        });
        Server.Start();
    }

    public static void SetRequestHandler(Func<LaunchRequest, Task<LaunchResponse>> handler) =>
        HandlerReady.TrySetResult(handler);

    public static LaunchResponse SendActivationRequest(LaunchRequest request, TimeSpan timeout)
    {
        try
        {
            return SingleInstanceIpcClient.SendAsync(PipeName, request, timeout).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Single-instance handoff failed.", ex);
            return LaunchResponse.Fail(request.RequestId, "handoff-failed", ex.Message);
        }
    }
}
