// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

public partial class App : Application
{
    private static int IsCrashDialogOpen;

    private static readonly System.Collections.Generic.Dictionary<string, DateTime> RecentCrashDialogs = new(StringComparer.Ordinal);
    private static readonly TimeSpan CrashDialogDedupeWindow = TimeSpan.FromSeconds(60);

    private static bool ShouldSuppressDuplicateCrashDialog(Exception exception)
    {
        var inner = exception is System.Reflection.TargetInvocationException tie ? tie.InnerException : null;
        var effective = inner ?? exception;
        var key = $"{effective.GetType().FullName}|{effective.Message}";

        lock (RecentCrashDialogs)
        {
            var now = DateTime.UtcNow;
            if (RecentCrashDialogs.Count > 32)
            {
                foreach (var stale in RecentCrashDialogs.Where(kv => now - kv.Value >= CrashDialogDedupeWindow).Select(kv => kv.Key).ToList())
                    RecentCrashDialogs.Remove(stale);
            }

            if (RecentCrashDialogs.TryGetValue(key, out var last) && now - last < CrashDialogDedupeWindow)
            {
                RecentCrashDialogs[key] = now;
                return true;
            }

            RecentCrashDialogs[key] = now;
            return false;
        }
    }


    public override void Initialize()
    {
        StartupTrace.Mark("app initialize begin");
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_OnUnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_OnUnobservedTaskException;
        Dispatcher.UIThread.UnhandledException += DispatcherUiThread_OnUnhandledException;
        AvaloniaXamlLoader.Load(this);
        ThemeManager.Apply();
        StartupTrace.Mark("app initialize end");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        StartupTrace.Mark("framework init begin");
        AptabaseClient.Initialize();
        StartupTrace.Mark("telemetry initialized");

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var launchParse = LaunchRequestParser.Parse(desktop.Args, Environment.CurrentDirectory);
            var resetRequested = launchParse.Success && launchParse.Options.ResetKodo;
            if (resetRequested)
                DeleteKodoDataBeforeStartup();
            if (!launchParse.Success)
                KodoDiagnostics.LogWarning("Kodo startup arguments could not be parsed", new InvalidOperationException($"{launchParse.ErrorCode}: {launchParse.ErrorMessage}"), operation: "Launch request");

            var startupRequest = resetRequested || !launchParse.Success
                ? new LaunchRequest()
                : launchParse.Request!;
            var mainWindow = new MainWindow(startupRequest);
            StartupTrace.Mark("main window constructed");
            desktop.MainWindow = mainWindow;
            var launchRouter = new LaunchWindowRouter(
                () => new LaunchWindowTarget
                {
                    FolderPathProvider = () => mainWindow.CurrentFolderPath,
                    ApplyAsync = request => mainWindow.ApplyLaunchRequestAsync(request),
                },
                () => new WindowOpenSettings(mainWindow.OpenFilesInNewWindow, mainWindow.OpenFoldersInNewWindow));
            SingleInstance.SetRequestHandler(request => RunLaunchRequestOnUiThreadAsync(launchRouter, request));

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(15));
                    StartupRecovery.MarkHealthy();
                    KodoDiagnostics.LogDebug("Startup recovery: startup completed successfully; the failure count was cleared.");
                }
                catch { }
            });

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    AptabaseClient.TrackEvent("app_launched");
                }
                catch { }
            });
            desktop.Exit += async (_, _) => await AptabaseClient.FlushAsync();
        }

#if !DEBUG
        if (SafeModeSession.Policy.AllowFileAssociationRegistration)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                DeferFileAssociationsRegistration();
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                DeferDesktopEntryRegistration();
            }
        }
        else
        {
            SafeModeSession.LogSkipped("file associations", "Safe Mode does not change file associations or desktop entries.");
        }
#endif
        if (SafeModeSession.Policy.AllowStartupNetwork &&
            (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)))
        {
            DeferUpdateChecks();
        }

        DeferHotfixConfirmation();

        base.OnFrameworkInitializationCompleted();
        StartupTrace.Mark("framework init end");
    }

    private static void DeferHotfixConfirmation()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await HotfixRecovery.ConfirmStartupAsync().ConfigureAwait(false);
                await WaitForMainWindowAsync().ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(result.NeedsRollbackTxPath))
                {
                    KodoDiagnostics.LogDebug("Hotfix files do not match manifest after startup; handing off to updater for rollback.");
                    UpdateService.LaunchUpdaterForRollback(result.NeedsRollbackTxPath!);
                }
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug("Deferred hotfix confirmation failed", ex);
            }
        });
    }

    private static Task<LaunchResponse> RunLaunchRequestOnUiThreadAsync(LaunchWindowRouter router, LaunchRequest request)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return router.RouteAsync(request);

        var completion = new TaskCompletionSource<LaunchResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                completion.TrySetResult(await router.RouteAsync(request));
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogWarning("Launch request handling failed on the UI thread.", ex);
                completion.TrySetResult(LaunchResponse.Fail(request.RequestId, "routing-error", ex.Message));
            }
        });
        return completion.Task;
    }

    private static async Task WaitForMainWindowAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            var ready = await Dispatcher.UIThread.InvokeAsync(() =>
                Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.MainWindow is { IsVisible: true, IsLoaded: true });
            if (ready) return;
            await Task.Delay(250).ConfigureAwait(false);
        }
    }

    private static void DeleteKodoDataBeforeStartup()
    {
        var directories = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kodo"),
            KodoDiagnostics.LogDirectoryPath,
        }.Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var directory in directories)
        {
            for (var attempt = 0; attempt < 12 && Directory.Exists(directory); attempt++)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch when (attempt < 11)
                {
                    Thread.Sleep(250);
                }
            }
        }
    }

    private static void CheckForUpdatesInBackground()
    {
        if (UpdateService.IsDevelopmentBuild || !SafeModeSession.Policy.AllowAutomaticAppUpdates) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4));

                var autoUpdatesEnabled = UpdateService.IsAutoUpdateEnabledInSettings();
                var bg = UpdateService.IsAutoUpdateInBackgroundEnabledInSettings();
                if (autoUpdatesEnabled)
                {
                    var fullUpdate = await UpdateService.CheckAndHandleUpdateAsync(installInBackground: bg);
                    if (fullUpdate is not null) return;
                }

                await UpdateService.CheckAndHandleHotfixAsync();
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug("Background update check failed", ex);
            }
        });
    }

    [SupportedOSPlatform("windows")]
    private static void DeferFileAssociationsRegistration()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                RegisterFileAssociations();
            }
            catch { }
        });
    }

    private static void DeferDesktopEntryRegistration()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                RegisterDesktopEntry();
            }
            catch { }
        });
    }

    private static void RegisterDesktopEntry()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return;

            var applicationsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "share", "applications");
            Directory.CreateDirectory(applicationsDir);

            var desktopFile = Path.Combine(applicationsDir, "kodo.desktop");
            var contents = string.Join('\n',
            [
                "[Desktop Entry]",
                "Type=Application",
                "Name=Kodo",
                "GenericName=Text Editor",
                "Comment=Open files and folders in Kodo",
                $"Exec=\"{exe}\" %f",
                "Terminal=false",
                "Categories=Development;IDE;TextEditor;",
                "MimeType=inode/directory;text/plain;text/x-c;text/x-csharp;text/x-java;text/x-python;text/x-makefile;text/x-shellscript;application/json;application/xml;application/x-sh;application/javascript;",
                "NoDisplay=false",
                "",
            ]);

            File.WriteAllText(desktopFile, contents);

            try
            {
                using var update = Process.Start(new ProcessStartInfo("update-desktop-database", applicationsDir)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                update?.WaitForExit(5000);
            }
            catch { }
        }
        catch
        {
        }
    }

    private static void DeferUpdateChecks()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                UpdateService.CleanupStaleArtifacts();
                await Task.Delay(TimeSpan.FromSeconds(3));
                CheckForUpdatesInBackground();
            }
            catch { }
        });
    }

    [SupportedOSPlatform("windows")]
    private static void RegisterFileAssociations()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return;

            var command = $"\"{exe}\" \"%1\"";

            using (var appKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\Kodo.exe"))
            {
                appKey.SetValue("FriendlyAppName", "Kodo");
                using var openKey = appKey.CreateSubKey(@"shell\open\command");
                openKey.SetValue("", command);
            }

            string[] extensions =
            [
                ".txt", ".md", ".cs", ".fs", ".vb",
                ".js", ".ts", ".jsx", ".tsx",
                ".html", ".htm", ".css", ".scss", ".sass",
                ".json", ".xml", ".yaml", ".yml", ".toml", ".jsonc", ".jsonl",
                ".py", ".rb", ".go", ".rs", ".cpp", ".c", ".h",
                ".sh", ".bat", ".ps1",
                ".sln", ".csproj", ".fsproj",
                ".gitignore", ".env", ".ini", ".cfg", ".config",
                ".log",
            ];

            foreach (var ext in extensions)
            {
                using var extKey = Registry.CurrentUser.CreateSubKey(
                    $@"Software\Classes\{ext}\OpenWithList\Kodo.exe");
                extKey?.SetValue("", "");
            }

            using (var directoryKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Directory\shell\Kodo"))
            {
                directoryKey.SetValue("", "Open with Kodo");
                directoryKey.SetValue("Icon", $"\"{exe}\",0");
                using var directoryCommandKey = directoryKey.CreateSubKey("command");
                directoryCommandKey.SetValue("", command);
            }

            NotifyShellAssociationsChanged();
        }
        catch
        {
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern void SHChangeNotify(uint eventId, uint flags, nint item1, nint item2);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    private const uint MessageBoxIconError = 0x10;
    private const uint MessageBoxOk = 0x0;

    private const uint ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x00001000;

    [SupportedOSPlatform("windows")]
    private static void NotifyShellAssociationsChanged()
    {
        try
        {
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, 0, 0);
        }
        catch
        {
        }
    }

    private static void CurrentDomain_OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is not Exception exception) return;

        AptabaseClient.TrackEvent("app_crash", exception.Message);

        KodoDiagnostics.LogCritical("AppDomain.UnhandledException", exception, e.IsTerminating);
        ShowCrashDialog("AppDomain.UnhandledException", exception, isTerminating: e.IsTerminating);
    }

    private static void TaskScheduler_OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        KodoDiagnostics.LogWarning("TaskScheduler.UnobservedTaskException", e.Exception, operation: "Background task");
        e.SetObserved();
        ShowCrashDialog("TaskScheduler.UnobservedTaskException", e.Exception, isTerminating: false);
    }

    private static void DispatcherUiThread_OnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var ex = e.Exception;
        var inner = ex is System.Reflection.TargetInvocationException tie ? tie.InnerException : null;
        var msg = inner?.Message ?? ex.Message;
        if (msg != null && msg.Contains("Cannot dispose visual line because it is in construction", StringComparison.OrdinalIgnoreCase))
        {
            KodoDiagnostics.LogDebug("Dispatcher: Ignored AvaloniaEdit visual line construction race (non-critical)", ex);
            e.Handled = true;
            return;
        }
        if (inner is ArgumentException ae && ae.Message.Contains("visual line", StringComparison.OrdinalIgnoreCase) && ae.Message.Contains("construction", StringComparison.OrdinalIgnoreCase))
        {
            KodoDiagnostics.LogDebug("Dispatcher: Ignored visual line dispose race", ex);
            e.Handled = true;
            return;
        }

        KodoDiagnostics.LogCritical("Dispatcher.UIThread.UnhandledException", e.Exception, isTerminating: false);
        if (!ShouldSuppressDuplicateCrashDialog(e.Exception))
            ShowCrashDialog("Dispatcher.UIThread.UnhandledException", e.Exception, isTerminating: false);
        e.Handled = true;
    }

    private static bool CanUseAvaloniaCrashDialog()
    {
        try
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.MainWindow is { IsLoaded: true, IsVisible: true })
                return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void ShowNativeCrashMessageBox(string source, Exception exception, string logPath, bool isTerminating)
    {
        try
        {
            var header = isTerminating
                ? "Kodo crashed and will now close."
                : "Kodo ran into a problem, but may still be running.";
            var text = $"{header}\n\n{exception.GetType().Name}: {exception.Message}\n\nDetails were saved to:\n{logPath}";
            if (OperatingSystem.IsWindows())
            {
                MessageBoxW(0, text, "Kodo crashed", MessageBoxIconError | MessageBoxOk);
                return;
            }
            KodoDiagnostics.LogDebug($"Crash dialog unavailable; details remain in {logPath}", exception);
        }
        catch
        {
        }
    }

    private static void ShowCrashDialog(string source, Exception exception, bool isTerminating)
    {
        if (Interlocked.CompareExchange(ref IsCrashDialogOpen, 1, 0) != 0)
            return;

        try
        {
            var logPath = KodoDiagnostics.MainLogFilePath;

            if (isTerminating || !CanUseAvaloniaCrashDialog())
            {
                ShowNativeCrashMessageBox(source, exception, logPath, isTerminating);
                return;
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                _ = ShowCrashDialogOnUiThreadAsync(source, exception, logPath, isTerminating: false);
                return;
            }
            Dispatcher.UIThread.Post(
                () => _ = ShowCrashDialogOnUiThreadAsync(source, exception, logPath, isTerminating: false),
                DispatcherPriority.MaxValue);
        }
        catch
        {
            try { ShowNativeCrashMessageBox(source, exception, KodoDiagnostics.MainLogFilePath, isTerminating); } catch { }
        }
    }

    private static async Task ShowCrashDialogOnUiThreadAsync(string source, Exception exception, string logPath, bool isTerminating)
    {
        Interlocked.Exchange(ref IsCrashDialogOpen, 1);
        try
        {
            Window? owner = null;
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var main = desktop.MainWindow;
                if (main is { IsVisible: true })
                    owner = main;
            }

            var dialog = BuildCrashDialog(source, exception, logPath, isTerminating, owner);

            if (owner is not null)
            {
                using (PerformanceBudget.TrackModal())
                {
                    await dialog.ShowDialog(owner);
                }
            }
            else
            {
                var tcs = new TaskCompletionSource<bool>();
                dialog.Closed += (_, _) => tcs.TrySetResult(true);
                dialog.Show();
                await tcs.Task;
            }
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref IsCrashDialogOpen, 0);
        }
    }

    private static Window BuildCrashDialog(
        string source,
        Exception exception,
        string logPath,
        bool isTerminating,
        Window? owner)
    {
        var palette = ThemeResolver.GetCurrentPalette();

        var headerRow = DialogHeader.Create(
            new SolidColorBrush(KodoDesignTokens.DangerColor),
            new SolidColorBrush(palette.Text),
            Brushes.White,
            KodoIcons.ExclamationTriangle,
            "Kodo crashed");

        var subtitleText = new TextBlock
        {
            Text = isTerminating
                ? "An unrecoverable error occurred and Kodo will now close. The crash details have been saved."
                : "An unexpected error occurred, but Kodo may still be running. The crash details have been saved.",
            FontSize = 13,
            Foreground = new SolidColorBrush(palette.TextMuted),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };

        var headerDivider = DialogHeader.CreateDivider(new SolidColorBrush(palette.Border), new Thickness(0, 6));

        var terminatingBanner = new Border
        {
            IsVisible = isTerminating,
            Background = new SolidColorBrush(KodoDesignTokens.WarningSurfaceColor),
            BorderBrush = new SolidColorBrush(KodoDesignTokens.WarningBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = KodoDesignTokens.CompactRadius,
            Padding = new Thickness(10, 6),
            Child = new TextBlock
            {
                Text = "⚠ The application will close after you dismiss this dialog.",
                FontSize = 12,
                Foreground = new SolidColorBrush(KodoDesignTokens.WarningColor),
                TextWrapping = TextWrapping.Wrap,
            },
        };

        var sourceBadge = new Border
        {
            Background = new SolidColorBrush(palette.BadgeBg),
            BorderBrush = new SolidColorBrush(palette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = KodoDesignTokens.CompactRadius,
            Padding = new Thickness(10, 5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = source,
                FontSize = 12,
                FontFamily = KodoFonts.MonoFamily,
                Foreground = new SolidColorBrush(Color.Parse(KodoDesignTokens.DialogTokenBlue)),
            },
        };

        var metadataText = new SelectableTextBlock
        {
            Text = KodoDiagnostics.BuildDiagnosticSummary(source, isTerminating),
            FontSize = 11,
            FontFamily = KodoFonts.MonoFamily,
            Foreground = new SolidColorBrush(palette.TextMuted),
            TextWrapping = TextWrapping.Wrap,
        };

        var exceptionText = new SelectableTextBlock
        {
            Text = KodoDiagnostics.BuildDiagnosticPayload(source, exception, isTerminating, KodoSeverity.Critical, redactPaths: true),
            FontSize = 12,
            FontFamily = KodoFonts.MonoFamily,
            Foreground = new SolidColorBrush(Color.Parse(KodoDesignTokens.DialogTokenOrange)),
            TextWrapping = TextWrapping.Wrap,
        };

        var exceptionScroll = new ScrollViewer
        {
            Content = exceptionText,
            MaxHeight = 260,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        var exceptionBorder = new Border
        {
            Background = new SolidColorBrush(palette.SurfaceDeep),
            BorderBrush = new SolidColorBrush(palette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Padding = new Thickness(12),
            Child = exceptionScroll,
        };

        var logPathText = new TextBlock
        {
            Text = $"Full details in: {KodoDiagnostics.DisplayLogPath}",
            FontSize = 11,
            Foreground = new SolidColorBrush(palette.TextDim),
            TextWrapping = TextWrapping.Wrap,
        };

        var copyButton = new Button
        {
            Content = "Copy to Clipboard",
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 8),
            Background = new SolidColorBrush(palette.BadgeBg),
            Foreground = new SolidColorBrush(palette.TextMuted),
            BorderBrush = new SolidColorBrush(palette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = KodoDesignTokens.ControlRadius,
        };

        var reportButton = new Button
        {
            Content = "Report on GitHub",
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 8),
            Background = new SolidColorBrush(palette.BadgeBg),
            Foreground = new SolidColorBrush(palette.TextMuted),
            BorderBrush = new SolidColorBrush(palette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = KodoDesignTokens.ControlRadius,
            Margin = new Thickness(8, 0, 0, 0),
        };

        var dismissButton = new Button
        {
            Content = isTerminating ? "Close" : "Dismiss",
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(20, 8),
            Background = new SolidColorBrush(KodoDesignTokens.DangerColor),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            CornerRadius = KodoDesignTokens.ControlRadius,
        };

        var leftButtons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Children = { DialogHeader.WithDepth(copyButton), DialogHeader.WithDepth(reportButton) },
        };

        var dismissDepth = DialogHeader.WithDepth(dismissButton);

        var buttonRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        buttonRow.Children.Add(leftButtons);
        Grid.SetColumn(dismissDepth, 1);
        buttonRow.Children.Add(dismissDepth);

        var footerDivider = DialogHeader.CreateDivider(new SolidColorBrush(palette.Border));

        var content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                headerRow,
                subtitleText,
                headerDivider,
                terminatingBanner,
                sourceBadge,
                metadataText,
                exceptionBorder,
                logPathText,
                footerDivider,
                buttonRow,
            },
        };

        var outer = new Border
        {
            Background = new SolidColorBrush(palette.SurfaceDeep),
            BorderBrush = new SolidColorBrush(palette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = KodoDesignTokens.CardRadius,
            Padding = new Thickness(20),
            Margin = new Thickness(16),
            Child = content
        };

        var dialog = new Window
        {
            Title = "Kodo - Crash Report",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            MinWidth = 400,
            MinHeight = 200,
            MaxHeight = 740,
            CanResize = true,
            WindowStartupLocation = owner is not null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen,
            Background = new SolidColorBrush(palette.Background),
            Content = outer,
        };

        copyButton.Click += async (_, _) =>
        {
            try
            {
                var clip = TopLevel.GetTopLevel(dialog)?.Clipboard;
                if (clip is not null)
                {
                    var text = KodoDiagnostics.BuildDiagnosticPayload(source, exception, isTerminating, KodoSeverity.Critical, redactPaths: true);
                    await clip.SetTextAsync(text);
                    copyButton.Content = "Copied!";
                    copyButton.Foreground = Brushes.White;
                }
            }
            catch
            {
            }
        };

        reportButton.Click += (_, _) =>
        {
            try
            {
                var title = Uri.EscapeDataString($"[Crash] {exception.GetType().Name}: {exception.Message}"
                    .Replace("\r", "").Replace("\n", " ").Trim());
                var url = "https://github.com/Kodo-IDE/Kodo/issues/new?title=" +
                          Uri.EscapeDataString($"[Crash] {exception.GetType().Name}: {exception.Message}"
                              .Replace("\r", "").Replace("\n", " ").Trim()) +
                          "&body=" + Uri.EscapeDataString(
                    KodoDiagnostics.BuildDiagnosticPayload(source, exception, isTerminating, KodoSeverity.Critical, redactPaths: true)) +
                    "&labels=bug&template=bug_report.md";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        };

        dismissButton.Click += (_, _) => dialog.Close();

        return dialog;
    }

}
