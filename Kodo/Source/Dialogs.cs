// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

public partial class MainWindow
{

    private void NetworkChange_OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) =>
        Dispatcher.UIThread.Post(() => RefreshMarketplaceConnectivityState());

    private static bool HasActiveWirelessConnection() =>
        NetworkInterface.GetAllNetworkInterfaces().Any(networkInterface =>
            networkInterface.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
            networkInterface.OperationalStatus == OperationalStatus.Up &&
            networkInterface.GetIPProperties().UnicastAddresses.Any(address => !System.Net.IPAddress.IsLoopback(address.Address)));

    private static bool HasActiveInternetConnection() =>
        NetworkInterface.GetIsNetworkAvailable() &&
        NetworkInterface.GetAllNetworkInterfaces().Any(networkInterface =>
            networkInterface.OperationalStatus == OperationalStatus.Up &&
            networkInterface.NetworkInterfaceType is not NetworkInterfaceType.Loopback &&
            !IsLoopbackOnlyInterface(networkInterface));

    private static bool IsLoopbackOnlyInterface(NetworkInterface networkInterface)
    {
        try
        {
            return networkInterface.GetIPProperties().UnicastAddresses.Any(address => System.Net.IPAddress.IsLoopback(address.Address));
        }
        catch
        {
            return false;
        }
    }

    private static bool IsGitHubRateLimitException(Exception exception) =>
        exception is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests };

    private static bool IsOfflineException(Exception exception) =>
        IsOfflineExceptionCore(exception, HasActiveInternetConnection());

    private static bool IsOfflineExceptionCore(Exception exception, bool hasConnection)
    {
        if (!hasConnection)
            return true;
        if (exception is AggregateException agg)
        {
            foreach (var inner in agg.InnerExceptions)
                if (IsOfflineExceptionCore(inner, hasConnection))
                    return true;
        }
        var current = exception;
        while (current is not null)
        {
            if (current is System.Net.Sockets.SocketException)
                return true;
            if (current is HttpRequestException hre && hre.InnerException is System.Net.Sockets.SocketException)
                return true;
            if (current is HttpRequestException hre2 && hre2.InnerException is not null && IsOfflineExceptionCore(hre2.InnerException, hasConnection))
                return true;
            if (current.Message.Contains("No such host is known", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("Network is unreachable", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("No internet", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("Unable to resolve", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) && current.Message.Contains("host", StringComparison.OrdinalIgnoreCase))
                return true;
            current = current.InnerException;
        }
        return false;
    }

    private static string DescribeFetchFailure(Exception exception)
    {
        if (IsGitHubRateLimitException(exception))
            return "GitHub's API rate limit was hit. Wait a few minutes, then try again.";
        if (IsOfflineException(exception))
            return "No internet connection. Marketplace is offline - using cached data if available.";
        return exception.Message;
    }

    private async Task<bool> CutEditorSelectionAsync()
    {
        if (EditorTextBox?.TextArea?.Selection is not { IsEmpty: false } sel) return false;
        var text = sel.GetText();
        if (string.IsNullOrEmpty(text)) return false;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
        sel.ReplaceSelectionWithText(string.Empty);
        return true;
    }

    private async Task<UnsavedTabAction> ShowUnsavedTabDialogAsync(EditorTab tab)
    {
        var result = UnsavedTabAction.Cancel;
        Window? dialog = null;
        dialog = new Window
        {
            Width = 440,
            SizeToContent = SizeToContent.Height,
            MinWidth = 400,
            MaxHeight = 320,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = "Unsaved Changes",
            Background = WindowBackgroundBrush,
            Content = CreateDialogSurface(BuildUnsavedTabDialogContent(
                    tab,
                    () => { result = UnsavedTabAction.Save; dialog!.Close(); },
                    () => { result = UnsavedTabAction.Discard; dialog!.Close(); },
                    () => { result = UnsavedTabAction.Cancel; dialog!.Close(); }))
        };

        using (PerformanceBudget.TrackModal())
        {
            await dialog.ShowDialog(this);
        }
        return result;
    }

    private Control BuildUnsavedTabDialogContent(
        EditorTab tab,
        Action saveAction,
        Action discardAction,
        Action cancelAction)
    {
        var headerRow = DialogHeader.Create(AccentBrush, PrimaryTextBrush, AccentForegroundBrush, KodoIcons.Pencil,
            "Save changes before closing?");
        var headerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);

        var divider = DialogHeader.CreateDivider(SurfaceBorderBrush);

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                CreateDialogButton("Cancel", ButtonBrush, SurfaceBorderBrush, PrimaryTextBrush, cancelAction),
                CreateDialogButton("Discard", ButtonHoverBrush, SurfaceBorderBrush, PrimaryTextBrush, discardAction),
                CreateDialogButton("Save", AccentBrush, AccentBrush, AccentForegroundBrush, saveAction)
            }
        };

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                headerRow,
                headerDivider,
                new TextBlock
                {
                    Text = $"{tab.DisplayName} has unsaved changes.",
                    Foreground = PrimaryTextBrush,
                    FontSize = 13,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = "Choose Save to keep them, Discard to close without saving, or Cancel to keep editing.",
                    Foreground = MutedTextBrush,
                    TextWrapping = TextWrapping.Wrap
                },
                divider,
                buttonRow
            }
        };
    }

    private Task ShowTutorialAsync()
    {
        try
        {
            _tutorialOpenedFromSettings = false;
            TutorialStepIndex = 0;
            if (!_hasAcceptedPrivacyPolicy)
                ResetPrivacyPolicyScrollState();
            NavigateTo(AppPage.Tutorial);
        }
        catch
        {
        }

        return Task.CompletedTask;
    }

    private async Task ShowNotFoundDialogAsync(string path, bool isFolder)
    {
        try
        {
            var kind = isFolder ? "Folder" : "File";

            var headerRow = DialogHeader.Create(AccentBrush, PrimaryTextBrush, AccentForegroundBrush, KodoIcons.Magnifier,
                $"{kind} Not Found");
            var headerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);

            var bodyText = new TextBlock
            {
                Text = $"This {kind.ToLowerInvariant()} couldn't be opened because it isn't currently accessible. " +
                       "It may be on a drive that isn't connected, or it may have been moved or deleted.",
                FontSize = 13,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var pathBorder = new Border
            {
                Background = WindowBackgroundBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                Padding = new Thickness(12, 8),
                Child = new SelectableTextBlock
                {
                    Text = path,
                    FontSize = 11,
                    FontFamily = KodoFonts.MonoFamily,
                    Foreground = MutedTextBrush,
                    TextWrapping = TextWrapping.Wrap
                }
            };

            var removeButton = new Button
            {
                Content = "Remove from Recents",
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(16, 8),
                Background = ButtonBrush,
                Foreground = MutedTextBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
            };

            var dismissButton = new Button
            {
                Content = "OK",
                HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(28, 8),
                Background = AccentBrush,
                Foreground = AccentForegroundBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = KodoDesignTokens.ControlRadius,
            };

            var removeDepth = DialogHeader.WithDepth(removeButton);
            var dismissDepth = DialogHeader.WithDepth(dismissButton);

            var buttonRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            buttonRow.Children.Add(removeDepth);
            Grid.SetColumn(dismissDepth, 1);
            buttonRow.Children.Add(dismissDepth);

            var divider = DialogHeader.CreateDivider(SurfaceBorderBrush);

            var content = new StackPanel
            {
                Spacing = 12,
                Children = { headerRow, headerDivider, bodyText, pathBorder, divider, buttonRow },
            };

            var outer = CreateDialogSurface(content);

            Window? dialog = null;
            dialog = new Window
            {
                Title = "Kodo - Not Found",
                Width = 500,
                SizeToContent = SizeToContent.Height,
                MinWidth = 380,
                MaxHeight = 460,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = WindowBackgroundBrush,
                Content = outer,
            };

            removeButton.Click += (_, _) => { RemoveRecentFile(path); dialog!.Close(); };
            dismissButton.Click += (_, _) => dialog!.Close();
            using (PerformanceBudget.TrackModal())
            {
                await dialog.ShowDialog(this);
            }
        }
        catch (Exception dialogEx)
        {
            KodoDiagnostics.LogDebug("ShowNotFoundDialogAsync failed to display.", dialogEx);
        }
    }

    private async Task<bool> ShowConfirmationDialogAsync(
        string title,
        string body,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        bool isDestructive = false)
    {
        var confirmed = await TryShowConfirmationDialogAsync(title, body, confirmLabel, cancelLabel, isDestructive);
        return confirmed == true;
    }

    private async Task<bool?> TryShowConfirmationDialogAsync(
        string title,
        string body,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        bool isDestructive = false)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return await Dispatcher.UIThread.InvokeAsync<bool?>(
                () => TryShowConfirmationDialogAsync(title, body, confirmLabel, cancelLabel, isDestructive));
        try
        {
            var headerRow = DialogHeader.Create(
                isDestructive ? DangerBrush : AccentBrush,
                PrimaryTextBrush,
                isDestructive ? DangerForegroundBrush : AccentForegroundBrush,
                isDestructive ? KodoIcons.ExclamationTriangle : KodoIcons.InformationCircle,
                title);
            var headerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);

            var bodyText = new TextBlock
            {
                Text = body.Replace("\\", "\\\u200B").Replace("/", "/\u200B"),
                FontSize = 13,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            };

            var cancelButton = new Button
            {
                Content = new TextBlock { Text = cancelLabel, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(16, 8),
                Background = ButtonBrush,
                Foreground = MutedTextBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                MaxWidth = 180,
                MinWidth = 80,
            };

            var confirmButton = new Button
            {
                Content = new TextBlock { Text = confirmLabel, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 280 },
                HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(20, 8),
                Background = isDestructive ? DangerBrush : AccentBrush,
                Foreground = isDestructive ? DangerForegroundBrush : AccentForegroundBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = KodoDesignTokens.ControlRadius,
                MaxWidth = 320,
                MinWidth = 100,
            };

            var cancelDepth = DialogHeader.WithDepth(cancelButton);
            var confirmDepth = DialogHeader.WithDepth(confirmButton);

            var buttonRow = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Children =
                {
                    cancelDepth,
                    new Border { Width = 10 },
                    confirmDepth
                }
            };
            Grid.SetColumn(cancelDepth, 0);
            Grid.SetColumn(buttonRow.Children[1], 1);
            Grid.SetColumn(confirmDepth, 2);

            var divider = DialogHeader.CreateDivider(SurfaceBorderBrush);

            var content = new StackPanel
            {
                Spacing = 12,
                MaxWidth = 520,
                Children = { headerRow, headerDivider, bodyText, divider, buttonRow },
            };

            var outer = CreateDialogSurface(content);

            var scrollContent = new ScrollViewer
            {
                Content = outer,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                MaxHeight = 600,
            };

            Window? dialog = null;
            dialog = new Window
            {
                Title = "Kodo",
                Width = 520,
                SizeToContent = SizeToContent.Height,
                MinWidth = 420,
                MaxWidth = 560,
                MaxHeight = 640,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = WindowBackgroundBrush,
                Content = scrollContent,
            };

            var result = false;
            cancelButton.Click += (_, _) => { result = false; dialog!.Close(); };
            confirmButton.Click += (_, _) => { result = true; dialog!.Close(); };
            using (PerformanceBudget.TrackModal())
            {
                await dialog.ShowDialog(this);
            }
            return result;
        }
        catch (Exception dialogEx)
        {
            KodoDiagnostics.LogDebug($"ShowConfirmationDialogAsync failed to display for '{title}'.", dialogEx);
            return null;
        }
    }

    private async Task<bool> ShowProjectReplacePreviewDialogAsync(string summary, string query, string replacement, IReadOnlyList<string> previewLines)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return await Dispatcher.UIThread.InvokeAsync(() => ShowProjectReplacePreviewDialogAsync(summary, query, replacement, previewLines));
        try
        {
            var headerRow = DialogHeader.Create(AccentBrush, PrimaryTextBrush, AccentForegroundBrush, KodoIcons.FindInFile, "Replace in Project?");
            var headerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);
            var summaryText = new TextBlock
            {
                Text = summary,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = PrimaryTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };
            var queryText = new TextBlock
            {
                Text = $"Search: {query}\nReplace with: {(string.IsNullOrEmpty(replacement) ? "(nothing)" : replacement)}",
                FontSize = 12,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };
            var previewBlock = new TextBlock
            {
                Text = previewLines.Count == 0 ? "No preview lines." : string.Join("\n", previewLines),
                FontFamily = new FontFamily("JetBrains Mono,DejaVu Sans Mono,Ubuntu Mono,Noto Sans Mono,Cascadia Code,Consolas,Menlo,monospace"),
                FontSize = 11,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.NoWrap,
            };
            var previewScroll = new ScrollViewer
            {
                Content = previewBlock,
                MaxHeight = 220,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            };
            var previewBorder = new Border
            {
                Background = ButtonBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                Padding = new Thickness(10),
                Child = previewScroll,
            };
            var divider = DialogHeader.CreateDivider(SurfaceBorderBrush);
            Window? dialog = null;
            var result = false;
            var cancelButton = CreateDialogButton("Cancel", ButtonBrush, SurfaceBorderBrush, MutedTextBrush, () => dialog!.Close());
            var confirmButton = CreateDialogButton("Replace All", AccentBrush, AccentBrush, AccentForegroundBrush, () => { result = true; dialog!.Close(); });
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Right,
                Children = { cancelButton, confirmButton },
            };
            var content = new StackPanel
            {
                Spacing = 12,
                MaxWidth = 540,
                Children = { headerRow, headerDivider, summaryText, queryText, previewBorder, divider, buttons },
            };
            var outer = CreateDialogSurface(content);
            dialog = new Window
            {
                Title = "Kodo",
                Width = 580,
                SizeToContent = SizeToContent.Height,
                MinWidth = 460,
                MaxWidth = 640,
                MaxHeight = 640,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = WindowBackgroundBrush,
                Content = outer,
            };
            using (PerformanceBudget.TrackModal())
            {
                await dialog.ShowDialog(this);
            }
            return result;
        }
        catch (Exception dialogEx)
        {
            KodoDiagnostics.LogDebug("ShowProjectReplacePreviewDialogAsync failed to display.", dialogEx);
            return false;
        }
    }

    private async Task ShowRefreshOpenEditorsSummaryDialogAsync(
        IReadOnlyList<string> skipped,
        IReadOnlyList<string> failures)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
                await ShowRefreshOpenEditorsSummaryDialogAsync(skipped, failures));
            return;
        }

        var headerRow = DialogHeader.Create(
            failures.Count > 0 ? DangerBrush : AccentBrush,
            PrimaryTextBrush,
            failures.Count > 0 ? DangerForegroundBrush : AccentForegroundBrush,
            failures.Count > 0 ? KodoIcons.ExclamationTriangle : KodoIcons.InformationCircle,
            "Refresh Open Editors");
        var headerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);
        var body = new StackPanel { Spacing = 10 };

        if (skipped.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "These files were skipped because they have unsaved changes or changed while the refresh was running. Save them, then refresh again.",
                FontSize = 13,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = string.Join(Environment.NewLine, skipped.Select(name => $"• {name}")),
                FontSize = 13,
                Foreground = PrimaryTextBrush,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (failures.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "Kodo could not refresh these files:",
                FontSize = 13,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = string.Join(Environment.NewLine, failures.Select(message => $"• {message}")),
                FontSize = 13,
                Foreground = PrimaryTextBrush,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var footerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);
        var closeButtonBrush = failures.Count > 0 ? DangerBrush : AccentBrush;
        var closeButtonForeground = failures.Count > 0 ? DangerForegroundBrush : AccentForegroundBrush;
        var closeButton = new Button
        {
            Content = new TextBlock { Text = "Close", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(20, 8),
            Background = closeButtonBrush,
            Foreground = closeButtonForeground,
            BorderThickness = new Thickness(0),
            CornerRadius = KodoDesignTokens.ControlRadius,
            MaxWidth = 320,
            MinWidth = 100,
        };
        var closeDepth = DialogHeader.WithDepth(closeButton);

        var buttonRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { new Border(), new Border { Width = 10 }, closeDepth }
        };
        Grid.SetColumn(buttonRow.Children[1], 1);
        Grid.SetColumn(closeDepth, 2);

        var content = new StackPanel
        {
            Spacing = 12,
            MaxWidth = 520,
            Children = { headerRow, headerDivider, body, footerDivider, buttonRow },
        };
        var outer = CreateDialogSurface(content);
        var scrollContent = new ScrollViewer
        {
            Content = outer,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            MaxHeight = 600,
        };

        var dialog = new Window
        {
            Title = "Kodo",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            MinWidth = 420,
            MaxWidth = 560,
            MaxHeight = 640,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = WindowBackgroundBrush,
            Content = scrollContent,
        };
        closeButton.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private async Task ShowWarningDialogAsync(string context, Exception exception, bool isCritical = false)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(async () => await ShowWarningDialogAsync(context, exception, isCritical));
            return;
        }

        isCritical = isCritical
            || context.StartsWith("File save", StringComparison.OrdinalIgnoreCase)
            || context.StartsWith("Auto-save", StringComparison.OrdinalIgnoreCase);

        var source = isCritical ? "MainWindow.Warning.Critical" : "MainWindow.Warning";
        KodoDiagnostics.LogWarning(source, exception, operation: context);

        if (!isCritical && IsOfflineException(exception) &&
            (context.Contains("Marketplace", StringComparison.OrdinalIgnoreCase) ||
             context.Contains("Plugins", StringComparison.OrdinalIgnoreCase) ||
             context.Contains("Compiler", StringComparison.OrdinalIgnoreCase) ||
             context.Contains("News", StringComparison.OrdinalIgnoreCase) ||
             context.Contains("Announcements", StringComparison.OrdinalIgnoreCase) ||
             context.Contains("Latest release", StringComparison.OrdinalIgnoreCase) ||
             context.Contains("Icon fetch", StringComparison.OrdinalIgnoreCase)))
        {
            KodoDiagnostics.LogDebug($"Suppressed offline warning dialog for '{context}' - using banner/cached data.", exception);
            return;
        }

        if (ShouldSuppressWarningDialog(context, exception))
        {
            KodoDiagnostics.LogDebug($"Suppressed duplicate warning dialog for '{context}'.", exception);
            return;
        }

        try
        {
            var titleLabel = isCritical ? "Action required" : "Something went wrong";
            var subtitleMessage = isCritical
                ? "Kodo could not complete this file operation. Your in-editor content is still intact - try saving again or use Save As to choose a different location."
                : "Kodo ran into a problem with this operation. No data was lost - you can try again.";
            var windowTitle = isCritical ? "Kodo - Warning" : "Kodo - Notice";
            var logPath = KodoDiagnostics.MainLogFilePath;

            var headerRow = DialogHeader.Create(
                isCritical ? DangerBrush : AccentBrush,
                PrimaryTextBrush,
                isCritical ? DangerForegroundBrush : AccentForegroundBrush,
                isCritical ? KodoIcons.ExclamationTriangle : KodoIcons.InformationCircle,
                titleLabel);

            var subtitleText = new TextBlock
            {
                Text = subtitleMessage,
                FontSize = 13,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            };

            var headerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);

            var criticalBanner = new Border
            {
                IsVisible = isCritical,
                Background = WarningSurfaceBrush,
                BorderBrush = WarningBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.CompactRadius,
                Padding = new Thickness(10, 6),
                Child = new TextBlock
                {
                    Text = "⚠ This operation affects file data. Check the log if the problem persists.",
                    FontSize = 12,
                    Foreground = WarningBrush,
                    TextWrapping = TextWrapping.Wrap,
                },
            };

            var contextBadge = new Border
            {
                Background = ButtonBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.CompactRadius,
                Padding = new Thickness(10, 5),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = new TextBlock
                {
                    Text = context.Replace("\\", "\\\u200B").Replace("/", "/\u200B"),
                    FontSize = 12,
                    FontFamily = KodoFonts.MonoFamily,
                    Foreground = MutedTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 500,
                },
            };

            var metadataText = new SelectableTextBlock
            {
                Text = KodoDiagnostics.BuildDiagnosticSummary(source, false, context),
                FontSize = 11,
                FontFamily = KodoFonts.MonoFamily,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var errorMessageText = new TextBlock
            {
                Text = (string.IsNullOrWhiteSpace(exception.Message)
                                   ? "An unexpected error occurred."
                                   : DescribeFetchFailure(exception)).Replace("\\", "\\\u200B").Replace("/", "/\u200B"),
                FontSize = 13,
                Foreground = PrimaryTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var exceptionText = new SelectableTextBlock
            {
                Text = KodoDiagnostics.BuildDiagnosticPayload(source, exception, false, KodoSeverity.Warning, context, redactPaths: true),
                FontSize = 12,
                FontFamily = KodoFonts.MonoFamily,
                Foreground = PrimaryTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var exceptionScroll = new ScrollViewer
            {
                Content = exceptionText,
                MaxHeight = 200,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };

            var exceptionBorder = new Border
            {
                Background = WindowBackgroundBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                Padding = new Thickness(12),
                Child = exceptionScroll,
            };

            var logPathText = new TextBlock
            {
                Text = $"Logged to: {KodoDiagnostics.DisplayLogPath}",
                FontSize = 11,
                Foreground = MutedTextBrush,
                TextWrapping = TextWrapping.Wrap,
            };

            var copyButton = new Button
            {
                Content = "Copy to Clipboard",
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(16, 8),
                Background = ButtonBrush,
                Foreground = MutedTextBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
            };

            var dismissButton = new Button
            {
                Content = "Dismiss",
                HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(20, 8),
                Background = isCritical ? DangerBrush : AccentBrush,
                Foreground = isCritical ? DangerForegroundBrush : AccentForegroundBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = KodoDesignTokens.ControlRadius,
            };

            var reportButton = new Button
            {
                Content = "Report on GitHub",
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(16, 8),
                Background = ButtonBrush,
                Foreground = MutedTextBrush,
                BorderBrush = SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = KodoDesignTokens.ControlRadius,
                Margin = new Thickness(8, 0, 0, 0),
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

            var footerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);

            var body = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    headerRow,
                    subtitleText,
                    headerDivider,
                    criticalBanner,
                    contextBadge,
                    metadataText,
                    errorMessageText,
                    exceptionBorder,
                    logPathText,
                },
            };
            var bodyScroll = new ScrollViewer
            {
                Content = body,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };
            var content = new DockPanel
            {
                LastChildFill = true,
                Children =
                {
                    buttonRow,
                    footerDivider,
                    bodyScroll,
                },
            };
            DockPanel.SetDock(buttonRow, Dock.Bottom);
            DockPanel.SetDock(footerDivider, Dock.Bottom);

            var outer = CreateDialogSurface(content);

            Window? dialog = null;
            dialog = new Window
            {
                Title = windowTitle,
                Width = 560,
                SizeToContent = SizeToContent.Height,
                MinWidth = 400,
                MinHeight = 200,
                MaxHeight = 700,
                CanResize = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = WindowBackgroundBrush,
                Content = outer,
            };

            copyButton.Click += async (_, _) =>
            {
                try
                {
                    var clip = TopLevel.GetTopLevel(dialog)?.Clipboard;
                    if (clip is not null)
                    {
                        var text = KodoDiagnostics.BuildDiagnosticPayload(source, exception, false, KodoSeverity.Warning, context, redactPaths: true);
                        await clip.SetTextAsync(text);
                        copyButton.Content = "Copied!";
                        copyButton.Foreground = PrimaryTextBrush;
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
                    var title = Uri.EscapeDataString($"[Warning] {context}: {exception.Message}"
                        .Replace("\r", "").Replace("\n", " ").Trim());
                    var body = Uri.EscapeDataString(KodoDiagnostics.BuildDiagnosticPayload(source, exception, false, KodoSeverity.Warning, context, redactPaths: true));
                    var url = $"https://github.com/Kodo-IDE/Kodo/issues/new?title={title}&body={body}&labels=bug&template=bug_report.md";
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch
                {
                }
            };

            dismissButton.Click += (_, _) => dialog!.Close();
            using (PerformanceBudget.TrackModal())
            {
                await dialog.ShowDialog(this);
            }
        }
        catch (Exception dialogEx)
        {
            KodoDiagnostics.LogWarning(source, dialogEx, operation: $"Warning dialog failed to display for context '{context}'");
            KodoDiagnostics.LogDebug($"ShowWarningDialogAsync failed to display for context '{context}'.", dialogEx);
        }
    }

    private async Task<T> RunWithGitHubTimeoutAsync<T>(
        string operationName,
        Func<CancellationToken, Task<T>> factory)
    {
        using var cts = new CancellationTokenSource(GitHubOperationTimeout);
        try
        {
            return await factory(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"GitHub operation '{operationName}' did not complete within " +
                $"{GitHubOperationTimeout.TotalSeconds:0} seconds and was {CancelledSpelling}.");
        }
    }

    private async Task RunWithGitHubTimeoutAsync(
        string operationName,
        Func<CancellationToken, Task> factory)
    {
        await RunWithGitHubTimeoutAsync<bool>(
            operationName,
            async ct => { await factory(ct).ConfigureAwait(false); return true; })
            .ConfigureAwait(false);
    }

    private bool ShouldSuppressWarningDialog(string context, Exception exception)
    {
        var key = $"{context}|{exception.GetType().FullName}|{exception.Message}";
        var now = DateTime.UtcNow;
        if (_warningDialogCooldowns.TryGetValue(key, out var lastShownUtc) &&
            now - lastShownUtc < WarningDialogCooldown)
        {
            return true;
        }

        _warningDialogCooldowns[key] = now;
        return false;
    }

}
