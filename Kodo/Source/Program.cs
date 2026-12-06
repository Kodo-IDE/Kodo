// Licensed under the GNU GPL-v3.0
using Avalonia;
using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint dwProcessId);

    [STAThread]
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            try { AttachConsole(0xFFFFFFFF); } catch { }
        }
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var startupRequest = SafeModeRequest.Parse(args);
        if (startupRequest.Explicit)
            SafeModeSession.Activate(SafeModeActivationSource.CommandLine, "started with --safe-mode");

        if (InsightWorker.IsWorkerRequest(args))
            return InsightWorker.Run(args);

        var relaunch = args.Any(arg => string.Equals(arg, "--relaunch", StringComparison.OrdinalIgnoreCase));
        if (!SingleInstance.TryAcquire(relaunch))
        {
            var handoffPath = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
            SingleInstance.SendActivationRequest(handoffPath);
            return 0;
        }

        StartupRecovery.Begin(SafeModeSession.IsActive, allowPrompt: true);
        AptabaseClient.Initialize();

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
    private static readonly string MutexName = OperatingSystem.IsWindows()
        ? $@"Local\Kodo_SingleInstance_Mutex_9F3E2C1A_{VersionSuffix()}"
        : $"Kodo_SingleInstance_Mutex_9F3E2C1A_{VersionSuffix()}";
    private static readonly string PipeName = $"Kodo_SingleInstance_Pipe_9F3E2C1A_{VersionSuffix()}";

    private static Mutex? SingleInstanceMutex;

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
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            SingleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            if (createdNew) return true;

            SingleInstanceMutex.Dispose();
            SingleInstanceMutex = null;

            if (!waitForPreviousInstance || DateTime.UtcNow >= deadline)
                return false;

            Thread.Sleep(100);
        }
    }

    public static void Release()
    {
        try
        {
            SingleInstanceMutex?.ReleaseMutex();
            SingleInstanceMutex?.Dispose();
        }
        catch { }
    }

    public static void StartListening(Action<string?> onActivationRequested)
    {
        _ = Task.Run(async () =>
        {
            RemoveStaleUnixPipeSocket();
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync();

                    using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                    var payload = await reader.ReadToEndAsync();

                    onActivationRequested(string.IsNullOrWhiteSpace(payload) ? null : payload);
                }
                catch (Exception ex)
                {
                    KodoDiagnostics.LogDebug($"Single-instance pipe listener for '{PipeName}' failed; retrying in 500ms.", ex);
                    await Task.Delay(500);
                }
            }
        });
    }

    private static void RemoveStaleUnixPipeSocket()
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            var socketPath = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + PipeName);
            if (!File.Exists(socketPath)) return;
            File.Delete(socketPath);
            KodoDiagnostics.LogDebug($"Removed stale single-instance pipe socket '{socketPath}'.");
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Could not remove stale single-instance pipe socket.", ex);
        }
    }

    public static void SendActivationRequest(string? filePath)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeout: 2000);

            using var writer = new StreamWriter(client, Encoding.UTF8);
            writer.Write(filePath ?? string.Empty);
            writer.Flush();
        }
        catch
        {

        }
    }
}
