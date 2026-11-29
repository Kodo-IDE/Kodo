// Licensed under the GNU GPL-v3.0
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace Kodo;

internal static class KodoPaths
{
    public static string DataRoot => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Kodo")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kodo");

    public static string LegacyDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kodo");

    public static string ExtensionsDir => ResolveMigratedDir(
        Path.Combine(DataRoot, "Extensions"),
        Path.Combine(LegacyDataRoot, "Extensions"));

    public static string PluginCacheDir => ResolveMigratedDir(
        Path.Combine(DataRoot, "PluginCache"),
        Path.Combine(LegacyDataRoot, "PluginCache"));

    public static string ConfigRoot
    {
        get
        {
            if (!OperatingSystem.IsLinux())
                return DataRoot;
            var baseDir = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrWhiteSpace(baseDir))
                baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(baseDir, "Kodo");
        }
    }

    public static string CacheRoot
    {
        get
        {
            if (!OperatingSystem.IsLinux())
                return DataRoot;
            var baseDir = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            if (string.IsNullOrWhiteSpace(baseDir))
                baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            return Path.Combine(baseDir, "Kodo");
        }
    }

    public static string CacheFile(string fileName)
    {
        if (!OperatingSystem.IsLinux())
            return Path.Combine(DataRoot, fileName);
        var preferred = Path.Combine(CacheRoot, fileName);
        var legacy = Path.Combine(DataRoot, fileName);
        if (FileSystemPaths.Equals(preferred, legacy) || File.Exists(preferred))
            return preferred;
        if (File.Exists(legacy))
        {
            try
            {
                Directory.CreateDirectory(CacheRoot);
                File.Copy(legacy, preferred, overwrite: false);
                return preferred;
            }
            catch { return legacy; }
        }
        return preferred;
    }

    public static string CacheDir(string dirName)
    {
        if (!OperatingSystem.IsLinux())
            return Path.Combine(DataRoot, dirName);
        return ResolveMigratedDir(Path.Combine(CacheRoot, dirName), Path.Combine(DataRoot, dirName));
    }

    public static string SettingsFilePath(string fileName = "kodosettings.json")
    {
        if (!OperatingSystem.IsLinux())
            return Path.Combine(DataRoot, fileName);
        var preferred = Path.Combine(ConfigRoot, fileName);
        var legacy = Path.Combine(DataRoot, fileName);
        if (FileSystemPaths.Equals(preferred, legacy) || File.Exists(preferred))
            return preferred;
        return legacy;
    }

    public static string SettingsWritePath(string fileName = "kodosettings.json")
    {
        var path = OperatingSystem.IsLinux()
            ? Path.Combine(ConfigRoot, fileName)
            : Path.Combine(DataRoot, fileName);
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); } catch { }
        return path;
    }

    private static string ResolveMigratedDir(string preferred, string legacy)
    {
        if (!OperatingSystem.IsLinux())
            return Directory.Exists(preferred) || !Directory.Exists(legacy) ? preferred : legacy;
        try
        {
            if (Directory.Exists(preferred)) return preferred;
            if (!Directory.Exists(legacy))
            {
                Directory.CreateDirectory(preferred);
                return preferred;
            }
            CopyDirectoryRecursive(legacy, preferred);
            return Directory.Exists(preferred) ? preferred : legacy;
        }
        catch { return Directory.Exists(legacy) ? legacy : preferred; }
    }

    private const int MaxDirectoryCopyDepth = 64;

    private static void CopyDirectoryRecursive(string source, string dest)
    {
        var visited = new HashSet<string>(FileSystemPaths.Comparer);
        visited.Add(NormalizeDirectoryIdentity(source));
        CopyDirectoryRecursiveCore(source, dest, visited, 0);
    }

    private static void CopyDirectoryRecursiveCore(string source, string dest, HashSet<string> visited, int depth)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: false);
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            if (!TryEnterCopiedDirectory(dir, source, visited, depth)) continue;
            CopyDirectoryRecursiveCore(dir, Path.Combine(dest, Path.GetFileName(dir)), visited, depth + 1);
        }
    }

    private static bool TryEnterCopiedDirectory(string directory, string parentDirectory, HashSet<string> visited, int depth)
    {
        if (depth >= MaxDirectoryCopyDepth)
        {
            KodoDiagnostics.LogDebug($"Stopped copying '{directory}' - the directory tree is deeper than {MaxDirectoryCopyDepth} levels.");
            return false;
        }

        if (IsDirectoryLink(directory))
        {
            KodoDiagnostics.LogDebug($"Skipped linked directory '{directory}' while copying '{parentDirectory}'.");
            return false;
        }

        string identity;
        try
        {
            identity = NormalizeDirectoryIdentity(directory);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"Skipped '{directory}' while copying '{parentDirectory}' - the path could not be resolved.", ex);
            return false;
        }

        if (visited.Add(identity))
            return true;

        KodoDiagnostics.LogDebug($"Skipped '{directory}' while copying '{parentDirectory}' - it was already copied.");
        return false;
    }

    private static bool IsDirectoryLink(string directory)
    {
        try
        {
            return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeDirectoryIdentity(string directory)
    {
        var resolved = new DirectoryInfo(directory).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory;
        return Path.GetFullPath(resolved).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}

internal static class KodoDiagnostics
{
    public static string AppVersion { get; } = ResolveAppVersion();

    public static string OSDescription { get; } = ResolveOSDescription();

    public static bool VerboseLoggingEnabled { get; set; }

    public static long SlowStageThresholdOverrideMs;

    private const int BreadcrumbCapacity = 50;
    private static readonly Queue<string> _breadcrumbs = new();
    private static readonly object _breadcrumbLock = new();

    private static readonly object _sessionInitLock = new();
    private static bool _kodoLogSessionInitialized;
    private static bool _crashLogSessionInitialized;

    private static void EnsureSessionLog(string path, ref bool initialized)
    {
        if (initialized) return;

        lock (_sessionInitLock)
        {
            if (initialized) return;

            if (!VerboseLoggingEnabled)
            {
                try
                {
                    Directory.CreateDirectory(LogDirectoryPath);
                    File.WriteAllText(path, string.Empty);
                }
                catch { }
            }

            initialized = true;
        }
    }

    private static void PushBreadcrumb(string line)
    {
        lock (_breadcrumbLock)
        {
            if (_breadcrumbs.Count >= BreadcrumbCapacity)
                _breadcrumbs.Dequeue();
            _breadcrumbs.Enqueue(line);
        }
    }

    private static IReadOnlyList<string> DrainBreadcrumbs()
    {
        lock (_breadcrumbLock)
        {
            return new List<string>(_breadcrumbs);
        }
    }

    private static string ResolveAppVersion()
    {
        var raw = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "v0.0.0";

        var plusIndex = raw.IndexOf('+');
        return plusIndex >= 0 ? raw[..plusIndex] : raw;
    }

    private static string ResolveOSDescription()
    {
        if (OperatingSystem.IsLinux())
            return TryGetLinuxDistroDescription() ?? RuntimeInformation.OSDescription;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return RuntimeInformation.OSDescription;

        return TryGetWindowsProductName() ?? RuntimeInformation.OSDescription;
    }

    private static string? TryGetLinuxDistroDescription()
    {
        try
        {
            if (!File.Exists("/etc/os-release")) return null;
            string? name = null, version = null;
            foreach (var line in File.ReadLines("/etc/os-release"))
            {
                if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                    return line["PRETTY_NAME=".Length..].Trim().Trim('"');
                if (line.StartsWith("NAME=", StringComparison.Ordinal))
                    name = line["NAME=".Length..].Trim().Trim('"');
                if (line.StartsWith("VERSION=", StringComparison.Ordinal))
                    version = line["VERSION=".Length..].Trim().Trim('"');
            }
            if (!string.IsNullOrWhiteSpace(name))
                return string.IsNullOrWhiteSpace(version) ? name : $"{name} {version}";
            return null;
        }
        catch { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static string? TryGetWindowsProductName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is null) return null;

            var productName = key.GetValue("ProductName") as string ?? string.Empty;
            var buildStr = key.GetValue("CurrentBuildNumber") as string ?? string.Empty;
            var displayVer = key.GetValue("DisplayVersion") as string ?? string.Empty;

            if (!int.TryParse(buildStr, out var build)) return null;

            var edition = productName
                .Replace("Windows 10", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("Windows 11", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Trim();

            var winLabel = build >= 22000 ? "Windows 11" : "Windows 10";
            var fullName = string.IsNullOrWhiteSpace(edition) ? winLabel : $"{winLabel} {edition}";

            return string.IsNullOrWhiteSpace(displayVer)
                ? $"{fullName} (build {build})"
                : $"{fullName} {displayVer} (build {build})";
        }
        catch
        {
            return null;
        }
    }

    public static string LogDirectoryPath =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kodo")
            : KodoPaths.DataRoot;

    public static string MainLogFilePath => Path.Combine(LogDirectoryPath, "kodo.log");

    public static string CrashLogFilePath => Path.Combine(LogDirectoryPath, "crash.log");

    public static string LogFilePath => MainLogFilePath;

    public static DateTime UtcNow() => DateTime.UtcNow;

    public static string BuildDiagnosticPayload(
        string source,
        Exception exception,
        bool isTerminating,
        KodoSeverity severity,
        string? operation = null,
        bool redactPaths = false)
    {
        var timestamp = UtcNow();
        var sb = new StringBuilder();
        sb.Append('[').Append(timestamp.ToString("yyyy-MM-dd HH:mm:ss")).Append(" UTC]")
          .Append(' ').Append(SeverityLabel(severity));

        if (!string.IsNullOrWhiteSpace(operation))
            sb.Append(" (").Append(operation).Append(')');

        sb.AppendLine();
        sb.Append("Source: ").AppendLine(source);
        sb.Append("Terminating: ").AppendLine(isTerminating ? "Yes" : "No");
        sb.Append("Version: ").AppendLine(UpdateService.InstalledVersionDisplay());
        sb.Append("OS: ").AppendLine(OSDescription);
        sb.Append("Runtime: ").AppendLine(RuntimeInformation.FrameworkDescription);
        sb.Append("Architecture: ").Append(RuntimeInformation.ProcessArchitecture)
          .Append(" / ").AppendLine(Environment.Is64BitProcess ? "64-bit" : "32-bit");
        sb.Append("Safe Mode: ").AppendLine(SafeModeSession.IsActive
            ? $"Active ({SafeModeSession.ActivationSource})"
            : "Inactive");
        sb.Append("Log: ").AppendLine(redactPaths ? RedactPath(MainLogFilePath) : MainLogFilePath);
        sb.AppendLine();
        sb.AppendLine(redactPaths ? RedactExceptionText(exception.ToString()) : exception.ToString());
        return sb.ToString();
    }

    public static string BuildDiagnosticSummary(
        string source,
        bool isTerminating,
        string? operation = null,
        bool redactPaths = false)
    {
        var timestamp = UtcNow().ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
        var summary = new StringBuilder();
        summary.Append("Time: ").Append(timestamp)
               .Append("  |  Source: ").Append(source)
               .Append("  |  Version: ").Append(UpdateService.InstalledVersionDisplay());

        if (!string.IsNullOrWhiteSpace(operation))
            summary.Append("  |  Operation: ").Append(operation);

        summary.Append("  |  ").Append(isTerminating ? "Terminating" : "Recoverable");
        return redactPaths ? RedactExceptionText(summary.ToString()) : summary.ToString();
    }

    public static void LogCritical(
        string source,
        Exception exception,
        bool isTerminating,
        string? operation = null)
    {
        WriteToLog(source, exception, isTerminating, KodoSeverity.Critical, operation);
        WriteCrashLog(source, exception, isTerminating, operation);
    }

    public static void LogWarning(
        string source,
        Exception exception,
        string? operation = null) =>
        WriteToLog(source, exception, isTerminating: false, KodoSeverity.Warning, operation);

    public static void ReportSlowStage(string stage, long elapsedMs, long thresholdMs, string? detail = null) =>
        ReportSlowStage(stage, elapsedMs, thresholdMs, () => detail);

    public static void ReportSlowStage(string stage, long elapsedMs, long thresholdMs, Func<string?> detailFactory)
    {
        if (SlowStageThresholdOverrideMs > 0)
            thresholdMs = SlowStageThresholdOverrideMs;
        if (elapsedMs < thresholdMs) return;
        try
        {
            var detailText = detailFactory();
            var line = $"[{UtcNow():yyyy-MM-dd HH:mm:ss} UTC] SLOW  {stage} took {elapsedMs}ms{(string.IsNullOrWhiteSpace(detailText) ? "" : " " + detailText)}";
            EnsureSessionLog(MainLogFilePath, ref _kodoLogSessionInitialized);
            PushBreadcrumb(line);
            WritePayloadToDisk(line, MainLogFilePath);
        }
        catch { }
    }

    public static void ReportRuntimeMetric(string metric, string value, string? detail = null)
    {
        try
        {
            var line = $"[{UtcNow():yyyy-MM-dd HH:mm:ss} UTC] METRIC  {metric}={value}{(string.IsNullOrWhiteSpace(detail) ? string.Empty : " " + detail)}";
            EnsureSessionLog(MainLogFilePath, ref _kodoLogSessionInitialized);
            PushBreadcrumb(line);
            WritePayloadToDisk(line, MainLogFilePath);
        }
        catch { }
    }

    public static void LogDebug(string message, Exception? exception = null)
    {
        try
        {
            Debug.WriteLine(exception is null
                ? $"[Kodo] {message}"
                : $"[Kodo] {message}{Environment.NewLine}{exception}");

            PushBreadcrumb(FormatBreadcrumb(message));

            if (!VerboseLoggingEnabled) return;

            if (exception is not null)
                WriteToLog("KodoDiagnostics.Debug", exception, false, KodoSeverity.Debug, message);
            else
                WriteVerboseTrace(message);
        }
        catch { }
    }

    private static string FormatBreadcrumb(string message)
    {
        const int MaxLength = 300;
        if (string.IsNullOrEmpty(message)) return "[Kodo]";

        if (message.IndexOfAny(['\r', '\n']) < 0)
            return message.Length <= MaxLength
                ? "[Kodo] " + message
                : "[Kodo] " + message[..MaxLength] + "...";

        var single = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= MaxLength ? "[Kodo] " + single : "[Kodo] " + single[..MaxLength] + "...";
    }

    private static void WriteVerboseTrace(string message)
    {
        var timestamp = UtcNow().ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
        var line = $"[{timestamp}] VERBOSE  {message}";
        EnsureSessionLog(MainLogFilePath, ref _kodoLogSessionInitialized);
        PushBreadcrumb(line);
        WritePayloadToDisk(line, MainLogFilePath);
    }

    public static void WriteDiagnosticLog(
        string source,
        Exception exception,
        bool isTerminating,
        string severity,
        string? operation = null) =>
        WriteToLog(source, exception, isTerminating, ParseSeverity(severity), operation);

    private static void WriteToLog(
        string source,
        Exception exception,
        bool isTerminating,
        KodoSeverity severity,
        string? operation)
    {
        var payload = string.Empty;
        try
        {
            payload = BuildDiagnosticPayload(source, exception, isTerminating, severity, operation);
        }
        catch
        {
            payload = $"[Kodo] Log payload build failed. Source={source} " +
                      $"Exception={exception?.GetType()}:{exception?.Message}";
        }

        EnsureSessionLog(MainLogFilePath, ref _kodoLogSessionInitialized);
        PushBreadcrumb(payload);
        WritePayloadToDisk(payload, MainLogFilePath);
    }

    private static void WriteCrashLog(
        string source,
        Exception exception,
        bool isTerminating,
        string? operation)
    {
        try
        {
            EnsureSessionLog(CrashLogFilePath, ref _crashLogSessionInitialized);

            var sb = new StringBuilder();
            sb.Append('[').Append(UtcNow().ToString("yyyy-MM-dd HH:mm:ss")).AppendLine(" UTC] CRASH REPORT");
            sb.AppendLine();

            var crumbs = DrainBreadcrumbs();
            if (crumbs.Count > 0)
            {
                sb.AppendLine("Recent activity:");
                foreach (var crumb in crumbs)
                    sb.AppendLine(crumb);
                sb.AppendLine();
            }

            sb.AppendLine("Crash:");
            sb.AppendLine(BuildDiagnosticPayload(source, exception, isTerminating, KodoSeverity.Critical, operation));

            WritePayloadToDisk(sb.ToString(), CrashLogFilePath);
        }
        catch { }
    }

    private static readonly string CachedAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string CachedLocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string DisplayLogPath =>
        OperatingSystem.IsWindows() ? Path.Combine(KodoPaths.LegacyDataRoot, "kodo.log") : Path.Combine(KodoPaths.DataRoot, "kodo.log");

    private static readonly string CachedRepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));

    private static string RedactExceptionText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        var result = text;
        var appData = CachedAppData;
        var localAppData = CachedLocalAppData;
        var repoRoot = CachedRepoRoot;

        if (!string.IsNullOrWhiteSpace(appData))
            result = result.Replace(appData, @"%AppData%", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(localAppData))
            result = result.Replace(localAppData, @"%LocalAppData%", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(repoRoot))
            result = result.Replace(repoRoot, @"<repo>", StringComparison.OrdinalIgnoreCase);

        result = Regex.Replace(
            result,
            @"(/(?:home|Users)/)[^/\s""']+",
            "$1<redacted>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        return Regex.Replace(
            result,
            @"\b[A-Za-z]:\\[^\r\n\t]+",
            _ => "<path>",
            RegexOptions.Compiled);
    }

    public static string DisplayPath(string path) => RedactPath(path);

    private static string RedactPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        var appData = CachedAppData;
        var localAppData = CachedLocalAppData;
        var repoRoot = CachedRepoRoot;

        if (!string.IsNullOrWhiteSpace(repoRoot) &&
            FileSystemPaths.StartsWith(path, repoRoot))
            return path.Replace(repoRoot, "<repo>", FileSystemPaths.Comparison);

        if (!string.IsNullOrWhiteSpace(appData) &&
            FileSystemPaths.StartsWith(path, appData))
            return path.Replace(appData, "%AppData%", FileSystemPaths.Comparison);
        if (!string.IsNullOrWhiteSpace(localAppData) &&
            FileSystemPaths.StartsWith(path, localAppData))
            return path.Replace(localAppData, "%LocalAppData%", FileSystemPaths.Comparison);

        var home = ResolveHomeDirectory();
        if (!string.IsNullOrWhiteSpace(home) &&
            FileSystemPaths.StartsWith(path, home) &&
            path.Length > home.Length)
        {
            if (!OperatingSystem.IsWindows())
                return "~" + path[home.Length..].Replace(Path.DirectorySeparatorChar, '/');

            return "/home/<redacted>" + path[home.Length..];
        }

        return path;
    }

    private static string? ResolveHomeDirectory()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(home))
            return home;

        var profile = Environment.GetEnvironmentVariable("USERPROFILE");
        if (!string.IsNullOrWhiteSpace(profile))
            return profile;

        var drive = Environment.GetEnvironmentVariable("HOMEDRIVE");
        var relative = Environment.GetEnvironmentVariable("HOMEPATH");
        if (!string.IsNullOrWhiteSpace(drive) && !string.IsNullOrWhiteSpace(relative))
            return drive.TrimEnd('\\', '/') + relative;

        return null;
    }

    private static readonly object _logWriteLock = new();
    private static readonly Dictionary<string, FileStream> _logStreams = new(FileSystemPaths.Comparer);

    private static void WritePayloadToDisk(string payload, string primaryPath)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(payload + Environment.NewLine);
            lock (_logWriteLock)
            {
                if (!_logStreams.TryGetValue(primaryPath, out var stream))
                {
                    Directory.CreateDirectory(LogDirectoryPath);
                    stream = new FileStream(primaryPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    _logStreams[primaryPath] = stream;
                }
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
            return;
        }
        catch { }

        try
        {
            var tempLog = Path.Combine(Path.GetTempPath(), Path.GetFileName(primaryPath));
            File.AppendAllText(tempLog, payload + Environment.NewLine);
            return;
        }
        catch { }

        try
        {
            var desktopLog = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Path.GetFileName(primaryPath));
            File.AppendAllText(desktopLog, payload + Environment.NewLine);
        }
        catch { }
    }

    private static string SeverityLabel(KodoSeverity severity) => severity switch
    {
        KodoSeverity.Critical => "CRITICAL",
        KodoSeverity.Warning => "WARNING",
        KodoSeverity.Debug => "DEBUG",
        _ => "INFO",
    };

    private static KodoSeverity ParseSeverity(string label) => label.ToUpperInvariant() switch
    {
        "CRASH" or "CRITICAL" or "FATAL" => KodoSeverity.Critical,
        "DEBUG" => KodoSeverity.Debug,
        _ => KodoSeverity.Warning,
    };
}
