// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Kodo;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitSourceControl;

internal sealed partial class GitSourceControlIntegration
{
    private sealed record GitFormField(string Key, string Label, string Value = "", string? Placeholder = null, bool Multiline = false, bool IsCheckBox = false, bool IsChecked = false, string? Help = null);

    private sealed record GitActionOption(string Label, string Description, Func<Task> Action, bool Danger = false);

    private async Task<Dictionary<string, string>?> ShowFormDialogAsync(
        string title,
        string description,
        IReadOnlyList<GitFormField> fields,
        string submitText,
        string? icon = null,
        bool danger = false,
        string? warning = null,
        double width = 540)
    {
        if (_window is null) return null;
        var syncs = new List<IDisposable>();
        var dialog = CreateDialogWindow(title, width);
        dialog.MinWidth = Math.Min(width, 420);
        dialog.MaxWidth = 780;
        dialog.MaxHeight = 720;
        dialog.CanResize = false;
        TrackTheme(dialog, Window.BackgroundProperty, "WindowBackgroundBrush", syncs);
        var accent = GetWindowBrush("AccentBrush") ?? Brushes.Purple;
        var accentForeground = GetWindowBrush("AccentForegroundBrush") ?? Brushes.White;
        var badgeBrush = danger ? GetWindowBrush("DangerBrush") ?? Brushes.Firebrick : accent;
        var badgeForeground = danger ? GetWindowBrush("DangerForegroundBrush") ?? Brushes.White : accentForeground;
        var header = DialogHeader.Create(badgeBrush, GetWindowBrush("PrimaryTextBrush") ?? Brushes.White, badgeForeground, icon ?? KodoIcons.CommandLine, title);
        var headerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(headerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);
        body.Children.Add(headerDivider);
        if (!string.IsNullOrWhiteSpace(description))
        {
            var desc = new TextBlock { Text = description, FontSize = 13, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            TrackTheme(desc, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
            body.Children.Add(desc);
        }
        if (!string.IsNullOrWhiteSpace(warning))
        {
            var warningText = new TextBlock { Text = warning, FontSize = 12, Foreground = GetWindowBrush("WarningBrush"), TextWrapping = TextWrapping.Wrap };
            TrackTheme(warningText, TextBlock.ForegroundProperty, "WarningBrush", syncs);
            var warningBorder = new Border
            {
                Padding = new Thickness(10, 6),
                CornerRadius = KodoDesignTokens.CompactRadius,
                Background = GetWindowBrush("WarningSurfaceBrush"),
                BorderBrush = GetWindowBrush("WarningBorderBrush"),
                BorderThickness = new Thickness(1),
                Child = warningText
            };
            body.Children.Add(warningBorder);
        }

        var controls = new Dictionary<string, Control>(StringComparer.Ordinal);
        TextBox? firstText = null;
        if (fields.Count > 0)
        {
            var fieldPanel = new StackPanel { Spacing = 10 };
            foreach (var field in fields)
            {
                if (field.IsCheckBox)
                {
                    var check = new CheckBox { Content = field.Label, IsChecked = field.IsChecked, FontSize = 13, Foreground = GetWindowBrush("PrimaryTextBrush") };
                    TrackTheme(check, CheckBox.ForegroundProperty, "PrimaryTextBrush", syncs);
                    if (!string.IsNullOrWhiteSpace(field.Help)) ToolTip.SetTip(check, field.Help);
                    controls[field.Key] = check;
                    fieldPanel.Children.Add(check);
                    continue;
                }
                var group = new StackPanel { Spacing = 4 };
                var label = new TextBlock { Text = field.Label, FontSize = 12, Foreground = GetWindowBrush("MutedTextBrush") };
                TrackTheme(label, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
                group.Children.Add(label);
                var box = new TextBox
                {
                    Text = field.Value,
                    PlaceholderText = field.Placeholder,
                    AcceptsReturn = field.Multiline,
                    TextWrapping = field.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    MinHeight = field.Multiline ? 88 : 36,
                    MaxHeight = field.Multiline ? 180 : 40,
                    Padding = new Thickness(8, 6),
                    CornerRadius = KodoDesignTokens.ControlRadius,
                    FontSize = 14
                };
                TrackTheme(box, TextBox.BackgroundProperty, "ButtonBrush", syncs);
                TrackTheme(box, TextBox.ForegroundProperty, "PrimaryTextBrush", syncs);
                TrackTheme(box, TextBox.BorderBrushProperty, "SurfaceBorderBrush", syncs);
                TrackTheme(box, TextBox.CaretBrushProperty, "PrimaryTextBrush", syncs);
                controls[field.Key] = box;
                firstText ??= box;
                group.Children.Add(box);
                if (!string.IsNullOrWhiteSpace(field.Help))
                {
                    var help = new TextBlock { Text = field.Help, FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap };
                    TrackTheme(help, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
                    group.Children.Add(help);
                }
                fieldPanel.Children.Add(group);
            }
            body.Children.Add(fieldPanel);
        }

        var bodyScroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var footerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(footerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(CreateDialogButton("Cancel", "Close without applying changes", async () =>
        {
            dialog.Close(null);
            await Task.CompletedTask;
        }, syncs));
        buttons.Children.Add(CreateDialogButton(submitText, submitText, async () =>
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in controls)
            {
                if (pair.Value is CheckBox check) values[pair.Key] = check.IsChecked == true ? "true" : "false";
                else if (pair.Value is TextBox box) values[pair.Key] = box.Text ?? string.Empty;
            }
            dialog.Close(values);
            await Task.CompletedTask;
        }, syncs, danger ? "DangerBrush" : "AccentBrush", danger ? "DangerForegroundBrush" : "AccentForegroundBrush", danger ? "DangerBrush" : "AccentBrush", fields.All(f => !f.Multiline)));

        var content = new DockPanel { LastChildFill = true };
        content.Children.Add(buttons);
        DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(footerDivider);
        DockPanel.SetDock(footerDivider, Dock.Bottom);
        content.Children.Add(bodyScroll);
        dialog.Content = CreateDialogSurface(content, syncs);
        if (firstText is not null)
        {
            dialog.Opened += (_, _) =>
            {
                try { firstText.Focus(); firstText.SelectAll(); } catch { }
            };
        }
        try
        {
            using (PerformanceBudget.TrackModal())
            {
                return await dialog.ShowDialog<Dictionary<string, string>?>(_window);
            }
        }
        finally
        {
            DisposeThemeSyncs(syncs);
        }
    }

    private async Task ShowInfoDialogAsync(string title, string content, double width = 800, double height = 660, string? icon = null, string? note = null)
    {
        if (_window is null) return;
        var syncs = new List<IDisposable>();
        var dialog = CreateDialogWindow(title, width);
        dialog.MinWidth = Math.Min(width, 420);
        dialog.MaxWidth = 780;
        dialog.MaxHeight = 720;
        dialog.CanResize = true;
        TrackTheme(dialog, Window.BackgroundProperty, "WindowBackgroundBrush", syncs);
        var header = DialogHeader.Create(
            GetWindowBrush("AccentBrush") ?? Brushes.Purple,
            GetWindowBrush("PrimaryTextBrush") ?? Brushes.White,
            GetWindowBrush("AccentForegroundBrush") ?? Brushes.White,
            icon ?? KodoIcons.DocumentText,
            title);
        var headerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(headerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);
        body.Children.Add(headerDivider);
        if (!string.IsNullOrWhiteSpace(note))
        {
            var noteLabel = new TextBlock { Text = note, FontSize = 13, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            TrackTheme(noteLabel, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
            body.Children.Add(noteLabel);
        }
        var output = new TextBox
        {
            Text = GitSecrets.RedactOutput(content),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = KodoFonts.MonoFamily,
            FontSize = 12,
            Padding = new Thickness(10),
            CornerRadius = KodoDesignTokens.ControlRadius,
            MinHeight = 160,
            MaxHeight = Math.Max(200, height - 190),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        TrackTheme(output, TextBox.BackgroundProperty, "ButtonBrush", syncs);
        TrackTheme(output, TextBox.ForegroundProperty, "PrimaryTextBrush", syncs);
        TrackTheme(output, TextBox.BorderBrushProperty, "SurfaceBorderBrush", syncs);
        body.Children.Add(output);

        var bodyScroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var footerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(footerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(CreateDialogButton("Copy", "Copy this text to the clipboard", async () =>
        {
            try { await TopLevel.GetTopLevel(_window)!.Clipboard!.SetTextAsync(output.Text ?? string.Empty); } catch { }
        }, syncs));
        buttons.Children.Add(CreateDialogButton("Close", "Close this dialog", async () =>
        {
            dialog.Close();
            await Task.CompletedTask;
        }, syncs, "AccentBrush", "AccentForegroundBrush", "AccentBrush"));

        var contentPanel = new DockPanel { LastChildFill = true };
        contentPanel.Children.Add(buttons);
        DockPanel.SetDock(buttons, Dock.Bottom);
        contentPanel.Children.Add(footerDivider);
        DockPanel.SetDock(footerDivider, Dock.Bottom);
        contentPanel.Children.Add(bodyScroll);
        dialog.Content = CreateDialogSurface(contentPanel, syncs);
        try
        {
            using (PerformanceBudget.TrackModal())
            {
                await dialog.ShowDialog(_window);
            }
        }
        finally
        {
            DisposeThemeSyncs(syncs);
        }
    }

    private async Task ShowActionListDialogAsync(string title, string description, IReadOnlyList<GitActionOption> options, string? icon = null)
    {
        if (_window is null) return;
        var syncs = new List<IDisposable>();
        var dialog = CreateDialogWindow(title, 520);
        dialog.MinWidth = 420;
        dialog.MaxWidth = 560;
        dialog.MaxHeight = 640;
        dialog.CanResize = false;
        TrackTheme(dialog, Window.BackgroundProperty, "WindowBackgroundBrush", syncs);
        var header = DialogHeader.Create(
            GetWindowBrush("AccentBrush") ?? Brushes.Purple,
            GetWindowBrush("PrimaryTextBrush") ?? Brushes.White,
            GetWindowBrush("AccentForegroundBrush") ?? Brushes.White,
            icon ?? KodoIcons.EllipsisHorizontal,
            title);
        var headerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(headerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);
        body.Children.Add(headerDivider);
        if (!string.IsNullOrWhiteSpace(description))
        {
            var desc = new TextBlock { Text = description, FontSize = 13, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            TrackTheme(desc, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
            body.Children.Add(desc);
        }
        var optionsPanel = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 6, 4) };
        foreach (var option in options)
        {
            var captured = option;
            var stack = new StackPanel { Spacing = 2 };
            var optionLabel = new TextBlock { Text = option.Label, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = GetWindowBrush(option.Danger ? "DangerBrush" : "PrimaryTextBrush"), TextWrapping = TextWrapping.Wrap };
            TrackTheme(optionLabel, TextBlock.ForegroundProperty, option.Danger ? "DangerBrush" : "PrimaryTextBrush", syncs);
            stack.Children.Add(optionLabel);
            if (!string.IsNullOrWhiteSpace(option.Description))
            {
                var optionDesc = new TextBlock { Text = option.Description, FontSize = 12, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap };
                TrackTheme(optionDesc, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
                stack.Children.Add(optionDesc);
            }
            var button = new Button
            {
                Content = stack,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8),
                CornerRadius = KodoDesignTokens.ControlRadius,
                Cursor = HandCursor
            };
            ToolTip.SetTip(button, option.Description);
            button.Click += (_, _) => dialog.Close(captured);
            TrackButton(button, syncs, "ButtonBrush", option.Danger ? "DangerBrush" : "PrimaryTextBrush");
            optionsPanel.Children.Add(DialogHeader.WithDepth(button));
        }
        body.Children.Add(optionsPanel);

        var bodyScroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var footerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(footerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(CreateDialogButton("Close", "Close without choosing an action", async () =>
        {
            dialog.Close(null);
            await Task.CompletedTask;
        }, syncs, "AccentBrush", "AccentForegroundBrush", "AccentBrush"));
        var content = new DockPanel { LastChildFill = true };
        content.Children.Add(buttons);
        DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(footerDivider);
        DockPanel.SetDock(footerDivider, Dock.Bottom);
        content.Children.Add(bodyScroll);
        dialog.Content = CreateDialogSurface(content, syncs);
        GitActionOption? selected;
        try
        {
            using (PerformanceBudget.TrackModal())
            {
                selected = await dialog.ShowDialog<GitActionOption?>(_window);
            }
        }
        finally
        {
            DisposeThemeSyncs(syncs);
        }
        if (selected is not null) await selected.Action();
    }

    private async Task<List<GitHunk>?> SelectHunksDialogAsync(string title, string description, GitFilePatch patch)
    {
        if (_window is null || patch.Hunks.Count == 0) return null;
        var syncs = new List<IDisposable>();
        var dialog = CreateDialogWindow(title, 780);
        dialog.MinWidth = 480;
        dialog.MaxWidth = 820;
        dialog.MaxHeight = 720;
        dialog.CanResize = true;
        TrackTheme(dialog, Window.BackgroundProperty, "WindowBackgroundBrush", syncs);
        var header = DialogHeader.Create(
            GetWindowBrush("AccentBrush") ?? Brushes.Purple,
            GetWindowBrush("PrimaryTextBrush") ?? Brushes.White,
            GetWindowBrush("AccentForegroundBrush") ?? Brushes.White,
            KodoIcons.Pencil,
            title);
        var headerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(headerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var desc = new TextBlock { Text = description, FontSize = 13, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        TrackTheme(desc, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);
        body.Children.Add(headerDivider);
        body.Children.Add(desc);
        var hunkPanel = new StackPanel { Spacing = 10 };
        var checks = new List<(GitHunk Hunk, CheckBox Box)>();
        foreach (var hunk in patch.Hunks)
        {
            var captured = hunk;
            var check = new CheckBox { IsChecked = true, Content = hunk.Header.Trim(), FontSize = 12, FontFamily = KodoFonts.MonoFamily, Foreground = GetWindowBrush("PrimaryTextBrush") };
            TrackTheme(check, CheckBox.ForegroundProperty, "PrimaryTextBrush", syncs);
            hunkPanel.Children.Add(check);
            var preview = new TextBox
            {
                Text = hunk.Content,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = KodoFonts.MonoFamily,
                FontSize = 11,
                MinHeight = 48,
                MaxHeight = 160,
                Padding = new Thickness(10),
                CornerRadius = KodoDesignTokens.ControlRadius
            };
            TrackTheme(preview, TextBox.BackgroundProperty, "ButtonBrush", syncs);
            TrackTheme(preview, TextBox.ForegroundProperty, "PrimaryTextBrush", syncs);
            TrackTheme(preview, TextBox.BorderBrushProperty, "SurfaceBorderBrush", syncs);
            hunkPanel.Children.Add(preview);
            checks.Add((captured, check));
        }
        body.Children.Add(hunkPanel);

        var bodyScroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var footerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(footerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var leftButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        leftButtons.Children.Add(CreateDialogButton("Select All", "Select every hunk", async () =>
        {
            foreach (var pair in checks) pair.Box.IsChecked = true;
            await Task.CompletedTask;
        }, syncs));
        leftButtons.Children.Add(CreateDialogButton("Select None", "Clear the hunk selection", async () =>
        {
            foreach (var pair in checks) pair.Box.IsChecked = false;
            await Task.CompletedTask;
        }, syncs));
        var rightButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        rightButtons.Children.Add(CreateDialogButton("Cancel", "Close without applying selected hunks", async () =>
        {
            dialog.Close(null);
            await Task.CompletedTask;
        }, syncs));
        rightButtons.Children.Add(CreateDialogButton("Apply Selected Hunks", "Apply only the checked hunks", async () =>
        {
            dialog.Close(checks.Where(pair => pair.Box.IsChecked == true).Select(pair => pair.Hunk).ToList());
            await Task.CompletedTask;
        }, syncs, "AccentBrush", "AccentForegroundBrush", "AccentBrush"));
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        footer.Children.Add(leftButtons);
        Grid.SetColumn(rightButtons, 1);
        footer.Children.Add(rightButtons);

        var content = new DockPanel { LastChildFill = true };
        content.Children.Add(footer);
        DockPanel.SetDock(footer, Dock.Bottom);
        content.Children.Add(footerDivider);
        DockPanel.SetDock(footerDivider, Dock.Bottom);
        content.Children.Add(bodyScroll);
        dialog.Content = CreateDialogSurface(content, syncs);
        try
        {
            using (PerformanceBudget.TrackModal())
            {
                return await dialog.ShowDialog<List<GitHunk>?>(_window);
            }
        }
        finally
        {
            DisposeThemeSyncs(syncs);
        }
    }

    private async Task ShowCommitDetailsAsync(GitCommit commit)
    {
        if (_window is null || _repository is null) return;
        List<GitChangedFile> files;
        try
        {
            files = await _repository.GetChangedFilesAsync(commit.Hash, _lifetime?.Token ?? CancellationToken.None);
        }
        catch (GitCommandException ex)
        {
            await ShowInfoDialogAsync("Commit Error", ex.Message + Environment.NewLine + Environment.NewLine + ex.Error.Guidance, 620, 360, KodoIcons.ExclamationTriangle);
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var syncs = new List<IDisposable>();
        var dialog = CreateDialogWindow("Commit " + commit.ShortHash, 780);
        dialog.MinWidth = 520;
        dialog.MaxWidth = 900;
        dialog.MaxHeight = 720;
        dialog.CanResize = true;
        TrackTheme(dialog, Window.BackgroundProperty, "WindowBackgroundBrush", syncs);
        var header = DialogHeader.Create(
            GetWindowBrush("AccentBrush") ?? Brushes.Purple,
            GetWindowBrush("PrimaryTextBrush") ?? Brushes.White,
            GetWindowBrush("AccentForegroundBrush") ?? Brushes.White,
            KodoIcons.Check,
            commit.Subject);
        var headerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(headerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);

        var meta = new StackPanel { Spacing = 4 };
        var hashLine = new TextBlock { Text = $"{commit.Hash} · {commit.Author} <{commit.AuthorEmail}> · {commit.AuthorDate}", FontSize = 12, FontFamily = KodoFonts.MonoFamily, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap };
        TrackTheme(hashLine, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
        meta.Children.Add(hashLine);
        if (!string.IsNullOrWhiteSpace(commit.Refs))
        {
            var refs = new TextBlock { Text = "Refs: " + commit.Refs, FontSize = 12, Foreground = GetWindowBrush("AccentBrush"), TextWrapping = TextWrapping.Wrap };
            TrackTheme(refs, TextBlock.ForegroundProperty, "AccentBrush", syncs);
            meta.Children.Add(refs);
        }
        if (commit.ParentHashes.Count > 0)
        {
            var parents = new TextBlock { Text = $"Parents: {string.Join(", ", commit.ParentHashes.Select(p => p[..Math.Min(7, p.Length)]))}{(commit.IsMerge ? " (merge commit)" : string.Empty)}", FontSize = 12, Foreground = GetWindowBrush("MutedTextBrush"), TextWrapping = TextWrapping.Wrap };
            TrackTheme(parents, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
            meta.Children.Add(parents);
        }
        if (commit.HasBody)
        {
            var commitBody = new TextBlock { Text = commit.Body, FontSize = 13, Foreground = GetWindowBrush("PrimaryTextBrush"), TextWrapping = TextWrapping.Wrap, MaxHeight = 90 };
            TrackTheme(commitBody, TextBlock.ForegroundProperty, "PrimaryTextBrush", syncs);
            meta.Children.Add(commitBody);
        }

        var actionPanel = new WrapPanel();
        void AddAction(string label, string tip, Func<Task> action, bool danger = false)
        {
            var button = CreateDialogButton(label, tip, async () =>
            {
                dialog.Close(action);
                await Task.CompletedTask;
            }, syncs, foregroundBrush: danger ? "DangerBrush" : "PrimaryTextBrush");
            button.Margin = new Thickness(0, 0, 6, 6);
            actionPanel.Children.Add(button);
        }
        AddAction("Open Diff", "Open the full commit patch in a read-only editor tab", () => ShowCommitAsync(commit));
        AddAction("Cherry-pick", "Apply this commit onto the current branch", () => CherryPickCommitFromDialogAsync(commit));
        AddAction("Revert...", "Create a new commit that reverses this commit", () => RevertCommitFromDialogAsync(commit));
        AddAction("Reset...", "Move the current branch to this commit", () => ResetToCommitFromDialogAsync(commit), danger: true);
        AddAction("Create Branch...", "Create a branch at this commit", () => CreateBranchFromCommitDialogAsync(commit));
        AddAction("Create Tag...", "Create a tag at this commit", () => CreateTagForCommitDialogAsync(commit));
        AddAction("Checkout (detached)", "Switch to this commit in detached HEAD state", () => CheckoutCommitDetachedAsync(commit.Hash));
        AddAction("Export Patch...", "Save this commit as a patch file", () => ExportCommitPatchAsync(commit.Hash));
        AddAction("Compare with Working Tree", "Show the difference from this commit to the current working tree", () => CompareCommitWithWorktreeAsync(commit.Hash));
        var copy = CreateDialogButton("Copy Hash", "Copy the full commit hash", async () =>
        {
            try { await TopLevel.GetTopLevel(_window)!.Clipboard!.SetTextAsync(commit.Hash); } catch { }
            SetStatus("Commit hash copied.");
        }, syncs);
        copy.Margin = new Thickness(0, 0, 6, 6);
        actionPanel.Children.Add(copy);

        var filesTitle = new TextBlock { Text = $"CHANGED FILES ({files.Count})", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = GetWindowBrush("MutedTextBrush") };
        TrackTheme(filesTitle, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
        var filesPanel = new StackPanel { Spacing = 2 };
        foreach (var file in files.Take(100))
        {
            var capturedFile = file;
            var filePath = file.IsRenameOrCopy ? $"{file.OriginalPath} → {file.Path}" : file.Path;
            var fileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 7 };
            var fileCode = new TextBlock
            {
                Text = file.Code.ToString(),
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                FontFamily = KodoFonts.MonoFamily,
                Foreground = GetWindowBrush(GetStatusBrushName(file.Code)),
                VerticalAlignment = VerticalAlignment.Center
            };
            fileRow.Children.Add(fileCode);
            var fileLabel = new TextBlock
            {
                Text = filePath,
                FontSize = 12,
                Foreground = GetWindowBrush("PrimaryTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(fileLabel, 1);
            fileRow.Children.Add(fileLabel);
            var fileButton = new Button
            {
                Content = fileRow,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 5),
                CornerRadius = KodoDesignTokens.CompactRadius,
                Cursor = HandCursor
            };
            TrackTheme(fileCode, TextBlock.ForegroundProperty, GetStatusBrushName(file.Code), syncs);
            TrackTheme(fileLabel, TextBlock.ForegroundProperty, "PrimaryTextBrush", syncs);
            ToolTip.SetTip(fileButton, "Open this file diff in an editor tab");
            fileButton.Click += (_, _) => dialog.Close((Func<Task>)(() => ShowCommitFileDiffAsync(commit, capturedFile)));
            TrackQuietButton(fileButton, syncs);
            filesPanel.Children.Add(fileButton);
        }
        if (files.Count > 100)
        {
            var more = new TextBlock { Text = $"{files.Count - 100} more files not listed.", FontSize = 11, Foreground = GetWindowBrush("MutedTextBrush"), Margin = new Thickness(4, 2) };
            TrackTheme(more, TextBlock.ForegroundProperty, "MutedTextBrush", syncs);
            filesPanel.Children.Add(more);
        }
        var filesScroll = new ScrollViewer { MaxHeight = 160, Content = filesPanel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var filesSection = new StackPanel { Spacing = 6, Children = { filesTitle, filesScroll } };

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);
        body.Children.Add(headerDivider);
        body.Children.Add(meta);
        body.Children.Add(actionPanel);
        body.Children.Add(filesSection);
        var bodyScroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var footerDivider = DialogHeader.CreateDivider(GetWindowBrush("SurfaceBorderBrush") ?? Brushes.Transparent);
        TrackTheme(footerDivider, Border.BackgroundProperty, "SurfaceBorderBrush", syncs);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(CreateDialogButton("Close", "Close commit details", async () =>
        {
            dialog.Close(null);
            await Task.CompletedTask;
        }, syncs, "AccentBrush", "AccentForegroundBrush", "AccentBrush"));

        var content = new DockPanel { LastChildFill = true };
        content.Children.Add(buttons);
        DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(footerDivider);
        DockPanel.SetDock(footerDivider, Dock.Bottom);
        content.Children.Add(bodyScroll);
        dialog.Content = CreateDialogSurface(content, syncs);
        Func<Task>? next = null;
        try
        {
            using (PerformanceBudget.TrackModal())
            {
                next = await dialog.ShowDialog<Func<Task>?>(_window);
            }
        }
        finally
        {
            DisposeThemeSyncs(syncs);
        }
        if (next is not null) await next();
    }

    private async Task ShowCommitFileDiffAsync(GitCommit commit, GitChangedFile file)
    {
        if (_repository is null) return;
        try
        {
            var result = await _repository.RunQueryAsync(["show", "--no-color", "--no-ext-diff", "--patch", "--format=", commit.Hash, "--", file.Path], _lifetime?.Token ?? CancellationToken.None);
            var content = result.Output.Trim().Length > 0 ? result.Output : (result.Error.Trim().Length > 0 ? result.Error : "No textual diff for this file.");
            var sourceFile = _repositoryRoot is null ? null : Path.GetFullPath(Path.Combine(_repositoryRoot, file.Path));
            await OpenDiffPreviewAsync(
                $"commitfile|{commit.Hash}|{file.Path}",
                Path.GetExtension(file.Path),
                Path.GetFileName(file.Path),
                $"{file.Path} ({commit.ShortHash})",
                content,
                sourcePath: sourceFile,
                workspacePath: _repositoryRoot);
        }
        catch (GitCommandException ex)
        {
            await ShowGitErrorAsync("Diff Error", ex.Error);
        }
    }

    private async Task ShowGitErrorAsync(string title, GitErrorInfo error)
    {
        var text = error.Message;
        if (!string.IsNullOrWhiteSpace(error.Guidance)) text += Environment.NewLine + Environment.NewLine + error.Guidance;
        await ShowInfoDialogAsync(title, text, 680, 400, KodoIcons.ExclamationTriangle);
        SetStatus(error.Message);
    }
}
