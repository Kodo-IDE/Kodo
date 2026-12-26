// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{
    private SafeModeSettingsBaseline? _safeModeBaseline;
    private bool _safeModeSuggestionDismissed;

    public bool IsSafeModeActive => SafeModeSession.IsActive;

    public bool IsSafeModeInactive => !SafeModeSession.IsActive;

    public bool IsSafeModeSuggestionVisible =>
        !SafeModeSession.IsActive && StartupRecovery.SafeModeSuggestionPending && !_safeModeSuggestionDismissed;

    public string SafeModeBannerText =>
        RegionalSpelling.Apply("Language servers, extension plugins, session restore, personalization, Insight and automatic updates are off for this session.");

    public string SafeModeSuggestionText =>
        "Kodo did not finish starting correctly the last two times. Start in Safe Mode to recover without losing your settings.";

    public string SafeModeExplanation =>
        RegionalSpelling.Apply("Safe Mode starts Kodo with optional features disabled so you can recover from a crash, a broken extension, a bad update or an unreadable setting. " +
        "Your files, settings, extensions and personalization data are not changed. These restrictions are temporary: restarting Kodo normally restores the full editor.");

    public string SafeModeLogPathText => $"Diagnostic log: {KodoDiagnostics.MainLogFilePath}";

    public bool IsSettingsRecoveryWarningVisible => SettingsStore.HasUnreadableSettings;

    public string SettingsRecoveryWarningText => SettingsStore.SettingsRecoveryCopyPath is { } copyPath
        ? $"Kodo could not read your settings file. The original was preserved at {copyPath}. Restore a settings backup or import a known-good file from Developer Options."
        : "Kodo could not read your settings file and could not preserve a copy, so settings are not being saved this session. Restore a backup or import a known-good file from Developer Options.";

    public string SafeModeRestrictionsText => SafeModeSession.IsActive
        ? string.Join(Environment.NewLine, SafeModeSession.Policy.Restrictions.Select(restriction => $"• {restriction.Feature} - {restriction.Impact}"))
        : string.Empty;

    private async void SafeModeDetailsButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await ShowSafeModeDetailsDialogAsync();

    private async void RestartNormallyButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!await ConfirmRestartAsync(safeMode: false))
            return;
        RestartApplication(safeMode: false);
    }

    private async void StartSafeModeButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!await ConfirmRestartAsync(safeMode: true))
            return;
        RestartApplication(safeMode: true);
    }

    private void DismissSafeModeSuggestionButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _safeModeSuggestionDismissed = true;
        OnPropertyChanged(nameof(IsSafeModeSuggestionVisible));
    }

    private void SafeModeOpenSettingsFolderButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        OpenDataFolderButton_OnClick(sender, e);

    private async void SafeModeCopyDiagnosticsButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            await (TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(BuildDiagnosticReport()) ?? Task.CompletedTask);
            ShowStatusBarMessage("Safe Mode diagnostics copied to the clipboard.");
        }
        catch (Exception ex)
        {
            ShowStatusBarMessage($"Could not copy diagnostics: {ex.Message}");
        }
    }

    private async Task<bool> ConfirmRestartAsync(bool safeMode)
    {
        var hasUnsavedChanges = OpenTabs.Any(tab => tab.IsDirty);
        var body = new System.Text.StringBuilder();
        body.Append(safeMode
            ? "Kodo will restart in Safe Mode. Optional features stay disabled until you restart normally."
            : "Kodo will restart normally and the Safe Mode restrictions will be removed.");
        if (hasUnsavedChanges)
            body.Append(" Unsaved changes in open tabs will be lost.");
        return await ShowConfirmationDialogAsync(
            safeMode ? "Restart in Safe Mode?" : "Restart Kodo normally?",
            body.ToString(),
            confirmLabel: "Restart",
            cancelLabel: "Cancel",
            isDestructive: hasUnsavedChanges);
    }

    private bool RestartApplication(bool safeMode)
    {
        try
        {
            SaveSettings(immediate: true, synchronous: true);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Settings could not be saved before restarting Kodo.", ex);
        }

        try
        {
            BookmarkService.Flush();
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Bookmarks could not be flushed before restarting Kodo.", ex);
        }

        var flags = safeMode ? "--relaunch --safe-mode" : "--relaunch";
        var exeFileName = OperatingSystem.IsWindows() ? "Kodo.exe" : "Kodo";
        var exePath = Environment.ProcessPath;
        var arguments = flags;
        if (!string.IsNullOrEmpty(exePath) &&
            string.Equals(Path.GetFileNameWithoutExtension(exePath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var assemblyPath = Assembly.GetEntryAssembly()?.Location;
            if (!string.IsNullOrWhiteSpace(assemblyPath) && File.Exists(assemblyPath))
                arguments = $"\"{assemblyPath}\" {flags}";
        }
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            exePath = Path.Combine(AppContext.BaseDirectory, exeFileName);
        if (!File.Exists(exePath))
        {
            ShowStatusBarMessage("Kodo could not locate its executable to restart. Close and reopen Kodo manually.");
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                UseShellExecute = true,
            });
            _isConfirmedClose = true;
            _appUpdateScheduler.Stop();
            Environment.Exit(0);
            return true;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("MainWindow.RestartApplication", ex, safeMode ? "Restart in Safe Mode failed" : "Restart failed");
            ShowStatusBarMessage($"Kodo could not restart: {ex.Message}");
            return false;
        }
    }

    private async Task ShowSafeModeDetailsDialogAsync()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(ShowSafeModeDetailsDialogAsync);
            return;
        }

        try
        {
            var palette = ThemeResolver.GetCurrentPalette();
            var headerRow = DialogHeader.Create(
                AccentBrush,
                PrimaryTextBrush,
                AccentForegroundBrush,
                KodoIcons.InformationCircle,
                "Safe Mode");
            var headerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);
            var headerText = new TextBlock
            {
                Text = SafeModeSession.IsActive
                    ? "Kodo is running with optional features disabled. This is a temporary recovery session."
                    : "Safe Mode is not active.",
                FontSize = 13,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var explanationText = new TextBlock
            {
                Text = SafeModeExplanation,
                FontSize = 12,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var restrictions = new StackPanel { Spacing = 8 };
            var restrictionList = SafeModeSession.Policy.Restrictions;
            if (restrictionList.Count == 0)
            {
                restrictions.Children.Add(new TextBlock
                {
                    Text = "No features are currently disabled.",
                    FontSize = 12,
                    Foreground = MutedTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            else
            {
                foreach (var restriction in restrictionList)
                {
                    var item = new StackPanel { Spacing = 2 };
                    item.Children.Add(new TextBlock
                    {
                        Text = restriction.Feature,
                        FontSize = 12,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = PrimaryTextBrush,
                        TextWrapping = TextWrapping.Wrap,
                    });
                    item.Children.Add(new TextBlock
                    {
                        Text = restriction.Impact,
                        FontSize = 12,
                        Foreground = MutedTextBrush,
                        TextWrapping = TextWrapping.Wrap,
                    });
                    restrictions.Children.Add(item);
                }
            }

            var restrictionsBorder = new Border
            {
                Background = ButtonBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                Padding = new Thickness(12),
                Child = new ScrollViewer
                {
                    Content = restrictions,
                    MaxHeight = 260,
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                },
            };

            var safetyText = new TextBlock
            {
                Text = RegionalSpelling.Apply("Your files, settings, extensions and personalization data are unchanged. Settings that Safe Mode cannot use are preserved and return at the next normal start. " +
                       "Safe Mode does not save any of these restrictions as your preferences."),
                FontSize = 12,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var logText = new TextBlock
            {
                Text = $"Diagnostic log: {KodoDiagnostics.MainLogFilePath}",
                FontSize = 11,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var closeButton = new Button
            {
                Content = "Close",
                Padding = new Thickness(16, 8),
                Background = ButtonBrush,
                Foreground = MutedTextBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
            };

            var settingsFolderButton = new Button
            {
                Content = "Open Settings Folder",
                Padding = new Thickness(16, 8),
                Background = ButtonBrush,
                Foreground = MutedTextBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                Margin = new Thickness(8, 0, 0, 0),
            };

            var copyButton = new Button
            {
                Content = "Copy Diagnostics",
                Padding = new Thickness(16, 8),
                Background = ButtonBrush,
                Foreground = MutedTextBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                Margin = new Thickness(8, 0, 0, 0),
            };

            var restartButton = new Button
            {
                Content = "Restart Kodo Normally",
                Padding = new Thickness(20, 8),
                Background = AccentBrush,
                Foreground = AccentForegroundBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = KodoDesignTokens.ControlRadius,
            };

            var leftButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    DialogHeader.WithDepth(closeButton),
                    DialogHeader.WithDepth(settingsFolderButton),
                    DialogHeader.WithDepth(copyButton),
                },
            };
            var restartDepth = DialogHeader.WithDepth(restartButton);

            var buttonRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            buttonRow.Children.Add(leftButtons);
            Grid.SetColumn(restartDepth, 1);
            buttonRow.Children.Add(restartDepth);

            var content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    headerRow,
                    headerText,
                    headerDivider,
                    explanationText,
                    new TextBlock
                    {
                        Text = SettingsRecoveryWarningText,
                        IsVisible = IsSettingsRecoveryWarningVisible,
                        FontSize = 12,
                        Foreground = new SolidColorBrush(KodoDesignTokens.WarningColor),
                        TextWrapping = TextWrapping.Wrap,
                    },
                    restrictionsBorder,
                    safetyText,
                    logText,
                    DialogHeader.CreateDivider(SurfaceBorderBrush),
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
                Child = content,
            };

            var dialog = new Window
            {
                Title = "Kodo - Safe Mode",
                Width = 780,
                SizeToContent = SizeToContent.Height,
                MinWidth = 720,
                MaxWidth = 920,
                MinHeight = 220,
                MaxHeight = 780,
                CanResize = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush(palette.Background),
                Content = outer,
            };

            closeButton.Click += (_, _) => dialog.Close();
            settingsFolderButton.Click += (_, _) => OpenDataFolderButton_OnClick(settingsFolderButton, new Avalonia.Interactivity.RoutedEventArgs());
            copyButton.Click += async (_, _) =>
            {
                try
                {
                    var clipboard = TopLevel.GetTopLevel(dialog)?.Clipboard;
                    if (clipboard is not null)
                        await clipboard.SetTextAsync(BuildDiagnosticReport());
                    copyButton.Content = "Copied!";
                }
                catch
                {
                }
            };
            restartButton.Click += async (_, _) =>
            {
                dialog.Close();
                if (!await ConfirmRestartAsync(safeMode: false))
                    return;
                RestartApplication(safeMode: false);
            };

            using (PerformanceBudget.TrackModal())
            {
                await dialog.ShowDialog(this);
            }
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Safe Mode details dialog could not be displayed.", ex);
        }
    }
}
