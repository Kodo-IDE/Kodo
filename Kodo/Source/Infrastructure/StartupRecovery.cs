// Licensed under the GNU GPL-v3.0
using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace Kodo;

internal sealed record StartupRecoveryState(int ConsecutiveFailures, bool LastStartWasSafeMode)
{
    public const int MaxTrackedFailures = 10;
}

internal sealed class StartupRecoveryStore
{
    public const int FailureThreshold = 2;

    private readonly object _gate = new();
    private readonly string _statePath;

    public StartupRecoveryStore(string statePath) => _statePath = statePath;

    public StartupRecoveryState Read()
    {
        lock (_gate)
            return ReadCore();
    }

    public bool ShouldOfferSafeMode()
    {
        var state = Read();
        return state.ConsecutiveFailures >= FailureThreshold && !state.LastStartWasSafeMode;
    }

    public StartupRecoveryState RecordStartupAttempt(bool safeMode)
    {
        lock (_gate)
        {
            var state = ReadCore();
            var next = safeMode
                ? new StartupRecoveryState(0, true)
                : new StartupRecoveryState(Math.Min(state.ConsecutiveFailures + 1, StartupRecoveryState.MaxTrackedFailures), false);
            WriteCore(next);
            return next;
        }
    }

    public void ClearAfterOffer()
    {
        lock (_gate)
            WriteCore(new StartupRecoveryState(0, false));
    }

    public void MarkHealthy()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_statePath))
                    File.Delete(_statePath);
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug($"Startup recovery state at '{_statePath}' could not be cleared.", ex);
            }
        }
    }

    private StartupRecoveryState ReadCore()
    {
        try
        {
            if (!File.Exists(_statePath))
                return new StartupRecoveryState(0, false);
            var json = File.ReadAllText(_statePath);
            if (string.IsNullOrWhiteSpace(json))
                return new StartupRecoveryState(0, false);
            var state = JsonSerializer.Deserialize<StartupRecoveryState>(json);
            if (state is null)
                return new StartupRecoveryState(0, false);
            return new StartupRecoveryState(
                Math.Clamp(state.ConsecutiveFailures, 0, StartupRecoveryState.MaxTrackedFailures),
                state.LastStartWasSafeMode);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Startup recovery state at '{_statePath}' could not be read; starting a fresh count.", ex);
            return new StartupRecoveryState(0, false);
        }
    }

    private void WriteCore(StartupRecoveryState state)
    {
        try
        {
            var directory = Path.GetDirectoryName(_statePath);
            if (string.IsNullOrWhiteSpace(directory))
                return;
            if (!Directory.Exists(directory))
                Directory.CreateDirectory(directory);
            var tempPath = _statePath + ".tmp";
            var payload = string.Concat(
                "{\"ConsecutiveFailures\":",
                state.ConsecutiveFailures.ToString(CultureInfo.InvariantCulture),
                ",\"LastStartWasSafeMode\":",
                state.LastStartWasSafeMode ? "true" : "false",
                "}");
            File.WriteAllText(tempPath, payload);
            File.Move(tempPath, _statePath, overwrite: true);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Startup recovery state at '{_statePath}' could not be written.", ex);
            try
            {
                var tempPath = _statePath + ".tmp";
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }
        }
    }
}

internal static class StartupRecovery
{
    private static readonly Lazy<StartupRecoveryStore> LazyStore = new(
        () => new StartupRecoveryStore(Path.Combine(KodoPaths.DataRoot, "startup-recovery.json")));

    public static StartupRecoveryStore Store => LazyStore.Value;

    public static bool SafeModeSuggestionPending { get; private set; }

    private static Task? _pendingAttemptRecord;

    public static bool Begin(bool safeMode, bool allowPrompt)
    {
        if (safeMode)
        {
            Store.RecordStartupAttempt(true);
            KodoDiagnostics.LogDebug("Startup recovery: Safe Mode was requested explicitly; the failed-start count was reset.");
            return true;
        }

        if (!Store.ShouldOfferSafeMode())
        {
            _pendingAttemptRecord = Task.Run(() =>
            {
                try
                {
                    var state = Store.RecordStartupAttempt(false);
                    KodoDiagnostics.LogDebug($"Startup recovery: startup attempt recorded ({state.ConsecutiveFailures} consecutive unsuccessful attempt{(state.ConsecutiveFailures == 1 ? string.Empty : "s")}).");
                }
                catch (Exception ex)
                {
                    KodoDiagnostics.LogDebug("Startup recovery: startup attempt could not be recorded", ex);
                }
            });
            return false;
        }

        KodoDiagnostics.LogDebug($"Startup recovery: offering Safe Mode after {StartupRecoveryStore.FailureThreshold} consecutive unsuccessful startups.");
        var decision = allowPrompt ? StartupRecoveryPrompt.TryConfirmSafeMode() : null;
        if (decision == true)
        {
            SafeModeSession.Activate(
                SafeModeActivationSource.StartupRecovery,
                $"Kodo did not finish starting on {StartupRecoveryStore.FailureThreshold} consecutive attempts.");
            Store.RecordStartupAttempt(true);
            return true;
        }

        Store.RecordStartupAttempt(false);
        Store.ClearAfterOffer();
        KodoDiagnostics.LogDebug("Startup recovery: Safe Mode was not selected; the recovery offer was cleared until two further unsuccessful startups.");
        if (decision is null)
        {
            SafeModeSuggestionPending = true;
            KodoDiagnostics.LogDebug("Startup recovery was due but no native prompt is available; offering Safe Mode inside the application.");
        }
        return false;
    }

    public static void MarkHealthy()
    {
        var pending = _pendingAttemptRecord;
        _pendingAttemptRecord = null;
        if (pending is not null)
        {
            try { pending.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
        Store.MarkHealthy();
    }
}

internal static class StartupRecoveryPrompt
{
    private const uint MessageBoxYesNo = 0x00000004;
    private const uint MessageBoxIconWarning = 0x00000030;
    private const uint MessageBoxSetForeground = 0x00010000;
    private const uint MessageBoxTopmost = 0x00040000;
    private const int MessageBoxYes = 6;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    public static bool? TryConfirmSafeMode()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            var text = RegionalSpelling.Apply(
                "Kodo did not finish starting correctly on two consecutive attempts.\n\n" +
                "Start Kodo in Safe Mode this time?\n\n" +
                "Safe Mode disables language servers, extension plugins, session restore, " +
                "personalization, Insight analysis and automatic updates for this session. " +
                "Your files, settings and extension data are not changed.\n\n" +
                "Choose No to start Kodo normally.");
            var result = MessageBoxW(0, text, "Kodo - Startup Recovery", MessageBoxYesNo | MessageBoxIconWarning | MessageBoxSetForeground | MessageBoxTopmost);
            return result == MessageBoxYes;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("The Safe Mode recovery prompt could not be displayed.", ex);
            return null;
        }
    }
}
