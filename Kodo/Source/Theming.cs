// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Kodo;

public partial class MainWindow
{
    private static readonly (string Key, string Header)[] SettingsSections =
    [
        ("appearance", "SectionHeaderAppearance"),
        ("editor", "SectionHeaderEditor"),
        ("keyboard", "SectionHeaderKeyboard"),
        ("insight", "SectionHeaderInsight"),
        ("atlas", "SectionHeaderAtlas"),
        ("lsp", "SectionHeaderLsp"),
        ("general", "SectionHeaderGeneral"),
        ("terminal", "SectionHeaderTerminal"),
        ("integrations", "SectionHeaderIntegrations"),
        ("updates", "SectionHeaderUpdates"),
        ("performance", "SectionHeaderPerformance"),
        ("accessibility", "SectionHeaderAccessibility"),
        ("privacy", "SectionHeaderPrivacy"),
        ("personalization", "SectionHeaderPersonalization"),
        ("devoptions", "SectionHeaderDeveloperOptions"),
        ("helpabout", "SectionHeaderHelpAbout")
    ];
    private int _settingsNavigationRequestId;
    private double? _settingsNavigationTargetOffset;
    private FoldingMargin? _foldingMargin;

    private void RaiseMany(params string[] names) { foreach (var n in names) OnPropertyChanged(n); }

    private static string GetThemeColor(JsonElement theme, string propertyName, string fallback) =>
        theme.TryGetProperty(propertyName, out var value) ? value.GetString() ?? fallback : fallback;

    private void SettingsSectionButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string section }) return;
        ActivateSettingsSection(section);
    }

    private void ActivateSettingsSection(string section)
    {
        if (string.Equals(section, "keyboard", StringComparison.OrdinalIgnoreCase))
        {
            InitializeKeyboardShortcuts();
            IsKeyboardShortcutsExpanded = true;
        }
        SetActiveSettingsNavigation(section);
        var targetName = section.ToLowerInvariant() switch
        {
            "appearance" => "SectionHeaderAppearance",
            "editor" => "SectionHeaderEditor",
            "insight" => "SectionHeaderInsight",
            "atlas" => "SectionHeaderAtlas",
            "keyboard" => "SectionHeaderKeyboard",
            "lsp" => "SectionHeaderLsp",
            "general" => "SectionHeaderGeneral",
            "terminal" => "SectionHeaderTerminal",
            "integrations" => "SectionHeaderIntegrations",
            "updates" => "SectionHeaderUpdates",
            "performance" => "SectionHeaderPerformance",
            "accessibility" => "SectionHeaderAccessibility",
            "privacy" => "SectionHeaderPrivacy",
            "personalization" => "SectionHeaderPersonalization",
            "devoptions" => "SectionHeaderDeveloperOptions",
            "helpabout" => "SectionHeaderHelpAbout",
            _ => null,
        };
        if (targetName is null ||
            FindSettingsControl<Control>(targetName) is not { } target ||
            FindSettingsControl<ScrollViewer>("SettingsScrollViewer") is not { } scrollViewer)
            return;

        if (!target.IsVisible && !string.IsNullOrWhiteSpace(SettingsSearchText))
        {
            if (_searchFilterDebounceTimer.IsEnabled)
                _searchFilterDebounceTimer.Stop();
            SettingsSearchText = string.Empty;
            if (_settingsSearchPending)
            {
                _settingsSearchPending = false;
                NotifySettingsSearchChanged();
            }
        }

        var requestId = ++_settingsNavigationRequestId;
        Dispatcher.UIThread.Post(() =>
        {
            if (requestId != _settingsNavigationRequestId || !target.IsVisible)
                return;

            var position = target.TranslatePoint(new Point(0, 0), scrollViewer);
            if (position is not { } point)
                return;

            var targetOffset = Math.Max(0, scrollViewer.Offset.Y + point.Y - 12);
            _settingsNavigationTargetOffset = targetOffset;
            scrollViewer.Offset = new Vector(scrollViewer.Offset.X, targetOffset);
        }, DispatcherPriority.Loaded);
    }

    private void SettingsScrollViewer_OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer || Math.Abs(e.OffsetDelta.Y) < 0.1)
            return;

        var activeSection = SettingsSections
            .Select(section => (section.Key, Header: FindSettingsControl<Control>(section.Header)))
            .Where(section => section.Header is { IsVisible: true })
            .Select(section => (section.Key, Position: section.Header!.TranslatePoint(new Point(0, 0), scrollViewer)?.Y ?? double.MaxValue))
            .Where(section => section.Position <= 160)
            .LastOrDefault();
        var scrollableHeight = scrollViewer.Extent.Height - scrollViewer.Viewport.Height;
        if (scrollableHeight > 0 && scrollViewer.Offset.Y >= scrollableHeight - 4)
        {
            var lastVisible = SettingsSections
                .LastOrDefault(section => FindSettingsControl<Control>(section.Header) is { IsVisible: true });
            if (!string.IsNullOrEmpty(lastVisible.Key))
                activeSection = (lastVisible.Key, 0.0);
        }
        if (activeSection.Key is not null)
            SetActiveSettingsNavigation(activeSection.Key);

        if (_settingsNavigationTargetOffset is { } targetOffset &&
            Math.Abs(scrollViewer.Offset.Y - targetOffset) < 1)
        {
            _settingsNavigationTargetOffset = null;
            return;
        }

        _settingsNavigationTargetOffset = null;
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button button &&
            button.Classes.Contains("settingsnav"))
        {
            _settingsPageRoot?.Focus();
        }
    }

    private void SetActiveSettingsNavigation(string section)
    {
        foreach (var button in (_settingsPageRoot?.GetVisualDescendants() ?? Enumerable.Empty<Visual>()).OfType<Button>()
                     .Where(button => button.Classes.Contains("settingsnav")))
        {
            if (string.Equals(button.Tag as string, section, StringComparison.OrdinalIgnoreCase))
            {
                if (!button.Classes.Contains("active")) button.Classes.Add("active");
            }
            else
            {
                button.Classes.Remove("active");
            }
        }
    }

    private static readonly IBrush CachedLinkBrush = KodoDesignTokens.LinkBrush;

    private const string KodoAccentHex = KodoDesignTokens.DefaultAccentHex;

    private const string TerminalDarkBackground = "#121118";
    private const string TerminalDarkForeground = "#E2E4EB";
    private const string TerminalDarkMuted = "#9691A5";
    private const string IndentGuideFallback = "#808080";

    private void ApplyTerminalTheme(ConsoleTerminal terminal)
    {
        terminal.ApplyKodoTheme(
            GetTerminalThemeColor(EditorBackgroundBrush, Color.Parse(TerminalDarkBackground)),
            GetTerminalThemeColor(PrimaryTextBrush, Color.Parse(TerminalDarkForeground)),
            GetTerminalThemeColor(AccentBrush, KodoDesignTokens.AccentColor),
            GetTerminalThemeColor(MutedTextBrush, Color.Parse(TerminalDarkMuted)));
    }

    private void ApplyThemeToEditor()
    {
        ApplyAtlasTheme();
        ApplyStickyScrollTheme();
        EditorMinimapView?.SetTheme(EditorBackgroundBrush, MutedTextBrush, AccentBrush, DangerBrush);
        SecondaryEditorMinimapView?.SetTheme(EditorBackgroundBrush, MutedTextBrush, AccentBrush, DangerBrush);
        if (_terminalHostControl is { } terminal)
            ApplyTerminalTheme(terminal);
        if (EditorTextBox is null) return;
        _colorSwatchGenerator.PanelBrush = WindowBackgroundBrush;
        _colorSwatchGenerator.ButtonBrush = ButtonBrush;
        _colorSwatchGenerator.BorderBrush = SurfaceBorderBrush;
        _colorSwatchGenerator.TextBrush = PrimaryTextBrush;
        _colorSwatchGenerator.AccentBrush = AccentBrush;
        if (_secondaryColorSwatchGenerator is not null)
        {
            _secondaryColorSwatchGenerator.PanelBrush = WindowBackgroundBrush;
            _secondaryColorSwatchGenerator.BorderBrush = SurfaceBorderBrush;
            _secondaryColorSwatchGenerator.TextBrush = PrimaryTextBrush;
            _secondaryColorSwatchGenerator.AccentBrush = AccentBrush;
        }
        ApplyEditorTheme(PrimaryEditorTextBox);
        ApplyEditorTheme(SecondaryEditorTextBox);
        ApplyFoldingMarginTheme();
        var guideBrush = MutedTextBrush.ToImmutable() is ISolidColorBrush mutedBrush
            ? new SolidColorBrush(mutedBrush.Color, KodoDesignTokens.IndentOpacity)
            : new SolidColorBrush(Color.Parse(IndentGuideFallback), KodoDesignTokens.IndentOpacity);
        _primaryIndentGuideRenderer.GuideBrush = guideBrush;
        _secondaryIndentGuideRenderer.GuideBrush = guideBrush;
        IBrush deadCodeGrey = IsLightThemeActive
            ? new SolidColorBrush(KodoDesignTokens.NeutralGreyLight, 0.30)
            : new SolidColorBrush(KodoDesignTokens.NeutralGrey, 0.22);
        _primaryDeadCodeHighlightRenderer.HighlightBrush = deadCodeGrey;
        _secondaryDeadCodeHighlightRenderer.HighlightBrush = deadCodeGrey;
        _primaryErrorHighlightRenderer.StripeGreyBrush = deadCodeGrey;
        _secondaryErrorHighlightRenderer.StripeGreyBrush = deadCodeGrey;
        var basePrimary = PrimaryTextBrush.ToImmutable() is ISolidColorBrush primarySolid
            ? primarySolid.Color
            : KodoDesignTokens.DarkTextColor;
        var deadCodeTextBrush = new SolidColorBrush(
            PushTowardExtreme(basePrimary, towardWhite: !IsLightThemeActive, amount: 0.3));
        _primaryDeadCodeTextBrightener.TextBrush = deadCodeTextBrush;
        _secondaryDeadCodeTextBrightener.TextBrush = deadCodeTextBrush;
        foreach (var textDarkener in new[] { _primaryErrorTextDarkener, _secondaryErrorTextDarkener })
        {
            textDarkener.IsLightTheme = IsLightThemeActive;
            textDarkener.TextBrush = KodoDesignTokens.DarkTextBrush;
        }
        foreach (var editor in new[] { PrimaryEditorTextBox, SecondaryEditorTextBox })
        {
            editor?.TextArea?.TextView?.InvalidateLayer(KnownLayer.Background);
            editor?.TextArea?.TextView?.InvalidateLayer(KnownLayer.Selection);
            editor?.TextArea?.TextView?.Redraw();
        }

    }

    private void ApplyEditorTheme(AvaloniaEdit.TextEditor? editor)
    {
        if (editor is null) return;
        editor.Background = EditorBackgroundBrush;
        editor.Foreground = PrimaryTextBrush;
        editor.LineNumbersForeground = MutedTextBrush;
        RefreshBookmarkMarginForeground(editor);
        editor.TextArea.SelectionBrush = AccentBrush.ToImmutable() is ISolidColorBrush solid
            ? new SolidColorBrush(solid.Color, 0.3)
            : new SolidColorBrush(Color.Parse(KodoAccentHex), 0.3);
        editor.TextArea.SelectionForeground = PrimaryTextBrush;
        editor.TextArea.TextView.LinkTextForegroundBrush = CachedLinkBrush;
        editor.TextArea.TextView.LinkTextBackgroundBrush = Brushes.Transparent;
    }

    private void ApplyFoldingMarginTheme()
    {
        var primaryMargin = EnsureFoldingMargin(PrimaryEditorTextBox);
        var secondaryMargin = EnsureFoldingMargin(SecondaryEditorTextBox);
        ApplyFoldingMarginTheme(primaryMargin);
        ApplyFoldingMarginTheme(secondaryMargin);
        _foldingMargin = ReferenceEquals(EditorTextBox, SecondaryEditorTextBox)
            ? secondaryMargin
            : primaryMargin;
    }

    private void ApplyFoldingMarginTheme(FoldingMargin? margin)
    {
        if (margin is null) return;
        margin.FoldingMarkerBackgroundBrush = Brushes.Transparent;
        margin.FoldingMarkerBrush = MutedTextBrush;
        margin.SelectedFoldingMarkerBackgroundBrush = ButtonHoverBrush;
        margin.SelectedFoldingMarkerBrush = AccentBrush;
    }

    private static FoldingMargin? FindFoldingMargin(AvaloniaEdit.TextEditor? editor)
    {
        if (editor is null) return null;
        return editor.TextArea.LeftMargins.OfType<FoldingMargin>().FirstOrDefault();
    }

    private static FoldingMargin? EnsureFoldingMargin(AvaloniaEdit.TextEditor? editor)
    {
        if (editor is null) return null;
        var margin = FindFoldingMargin(editor);
        if (margin is not null) return margin;
        margin = new FoldingMargin();
        editor.TextArea.LeftMargins.Add(margin);
        return margin;
    }

    private static Color GetTerminalThemeColor(IBrush brush, Color fallback) =>
        brush.ToImmutable() is ISolidColorBrush solid ? solid.Color : fallback;

    private static IBrush GetAccentForeground(IBrush accent)
    {
        if (accent.ToImmutable() is not ISolidColorBrush solid)
            return Brushes.White;
        return GetReadableForeground(solid.Color);
    }

    private static void SyncSystemAccentResources(IBrush accent)
    {
        if (accent.ToImmutable() is not ISolidColorBrush solid) return;
        var resources = Application.Current?.Resources;
        if (resources is null) return;

        var c = solid.Color;
        resources["SystemAccentColor"] = c;
        resources["SystemAccentColorLight1"] = LightenColor(c, 0.15);
        resources["SystemAccentColorLight2"] = LightenColor(c, 0.30);
        resources["SystemAccentColorLight3"] = LightenColor(c, 0.45);
        resources["SystemAccentColorDark1"] = DarkenColor(c, 0.15);
        resources["SystemAccentColorDark2"] = DarkenColor(c, 0.30);
        resources["SystemAccentColorDark3"] = DarkenColor(c, 0.45);
    }

    private static Color LightenColor(Color c, double amount) => SystemThemeHelper.Lighten(c, amount);
    private static IBrush GetReadableForeground(Color background) => SystemThemeHelper.GetReadableForeground(background);

    private static IBrush EnsureReadableTextBrush(IBrush candidate, params IBrush[] backgrounds)
    {
        const double MinimumReadableContrast = 4.5;

        if (candidate.ToImmutable() is not ISolidColorBrush candidateSolid)
            return candidate;

        var worstContrast = double.MaxValue;
        Color worstBackground = default;
        var foundSolidBackground = false;

        foreach (var background in backgrounds)
        {
            if (background.ToImmutable() is not ISolidColorBrush backgroundSolid)
                continue;
            foundSolidBackground = true;
            var contrast = GetContrastRatio(candidateSolid.Color, backgroundSolid.Color);
            if (contrast < worstContrast)
            {
                worstContrast = contrast;
                worstBackground = backgroundSolid.Color;
            }
        }

        if (!foundSolidBackground || worstContrast >= MinimumReadableContrast)
            return candidate;

        KodoDiagnostics.LogDebug(
            $"Theme text colour failed contrast check ({worstContrast:0.00}:1, needs {MinimumReadableContrast:0.0}:1) " +
            "against its own background - falling back to a safe colour so text stays readable.");

        return GetReadableForeground(worstBackground);
    }

    private IBrush GetCachedBrush(string colorValue)
    {
        if (_brushCache.TryGetValue(colorValue, out var brush))
            return brush;

        try
        {
            brush = Brush.Parse(colorValue);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("Theming.GetCachedBrush", ex, operation: $"Ignoring invalid theme colour '{colorValue}'");
            brush = Brush.Parse(KodoAccentHex);
        }
        _brushCache[colorValue] = brush;
        return brush;
    }

    private static readonly Dictionary<string, string> LightPalette = new()
    {
        ["WindowBackground"] = KodoDesignTokens.LightWindowBackground,
        ["TopBar"] = KodoDesignTokens.LightTopBar,
        ["Sidebar"] = KodoDesignTokens.LightSidebar,
        ["Button"] = KodoDesignTokens.LightButton,
        ["ButtonHover"] = KodoDesignTokens.LightButtonHover,
        ["EditorBackground"] = KodoDesignTokens.LightEditorBackground,
        ["Card"] = KodoDesignTokens.LightCard,
        ["PrimaryText"] = KodoDesignTokens.LightPrimaryText,
        ["MutedText"] = KodoDesignTokens.LightMutedText,
        ["SurfaceBorder"] = KodoDesignTokens.LightSurfaceBorder,
        ["Accent"] = KodoDesignTokens.LightAccent
    };
    private static readonly Dictionary<string, string> DarkPalette = new()
    {
        ["WindowBackground"] = KodoDesignTokens.WindowBackground,
        ["TopBar"] = KodoDesignTokens.TopBar,
        ["Sidebar"] = KodoDesignTokens.Sidebar,
        ["Button"] = KodoDesignTokens.Button,
        ["ButtonHover"] = KodoDesignTokens.ButtonHover,
        ["EditorBackground"] = KodoDesignTokens.EditorBackground,
        ["Card"] = KodoDesignTokens.Card,
        ["PrimaryText"] = KodoDesignTokens.PrimaryText,
        ["MutedText"] = KodoDesignTokens.MutedText,
        ["SurfaceBorder"] = KodoDesignTokens.SurfaceBorder,
        ["Accent"] = KodoDesignTokens.Accent
    };

    private void SetThemeBrushesCore(string themeName)
    {
        _requestedThemeName = themeName;
        var effectiveThemeName = string.Equals(themeName, "System", StringComparison.OrdinalIgnoreCase) ? ResolveSystemThemeName() : themeName;
        var extensionTheme = ThemeExtensions.Select(e => e.ThemeDefinition!).FirstOrDefault(t => string.Equals(t.ThemeId, effectiveThemeName, StringComparison.OrdinalIgnoreCase));
        if (extensionTheme is not null)
        {
            CurrentThemeName = extensionTheme.ThemeId;
            var extensionVariant = string.Equals(extensionTheme.BaseTheme, "Light", StringComparison.OrdinalIgnoreCase) ? ThemeVariant.Light : ThemeVariant.Dark;
            if (!Equals(Application.Current!.RequestedThemeVariant, extensionVariant))
                Application.Current.RequestedThemeVariant = extensionVariant;
            WindowBackgroundBrush = GetCachedBrush(extensionTheme.WindowBackground);
            TopBarBrush = GetCachedBrush(extensionTheme.TopBar);
            SidebarBrush = GetCachedBrush(extensionTheme.Sidebar);
            ButtonBrush = GetCachedBrush(extensionTheme.Button);
            ButtonHoverBrush = GetCachedBrush(extensionTheme.ButtonHover);
            EditorBackgroundBrush = GetCachedBrush(extensionTheme.EditorBackground);
            CardBrush = GetCachedBrush(extensionTheme.Card);
            PrimaryTextBrush = GetCachedBrush(extensionTheme.PrimaryText);
            MutedTextBrush = GetCachedBrush(extensionTheme.MutedText);
            PrimaryTextBrush = EnsureReadableTextBrush(PrimaryTextBrush, CardBrush, WindowBackgroundBrush, EditorBackgroundBrush, SidebarBrush, TopBarBrush, ButtonBrush);
            MutedTextBrush = EnsureReadableTextBrush(MutedTextBrush, CardBrush, WindowBackgroundBrush, EditorBackgroundBrush, SidebarBrush, TopBarBrush, ButtonBrush);
            SurfaceBorderBrush = GetCachedBrush(extensionTheme.SurfaceBorder);
            AccentBrush = GetCachedBrush(extensionTheme.Accent);
            _themeAccentHex = extensionTheme.Accent; _hasThemeAccent = true;
            _windowBackgroundHex = extensionTheme.WindowBackground; _hasWindowBackground = true;
            ThemeAccentPreviewBrush = GetCachedBrush(extensionTheme.Accent);
        }
        else
        {
            CurrentThemeName = effectiveThemeName == "Light" ? "Light" : "Dark";
            var builtInVariant = CurrentThemeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
            if (!Equals(Application.Current!.RequestedThemeVariant, builtInVariant))
                Application.Current.RequestedThemeVariant = builtInVariant;
            var pal = CurrentThemeName == "Light" ? LightPalette : DarkPalette;
            WindowBackgroundBrush = GetCachedBrush(pal["WindowBackground"]);
            TopBarBrush = GetCachedBrush(pal["TopBar"]);
            SidebarBrush = GetCachedBrush(pal["Sidebar"]);
            ButtonBrush = GetCachedBrush(pal["Button"]);
            ButtonHoverBrush = GetCachedBrush(pal["ButtonHover"]);
            EditorBackgroundBrush = GetCachedBrush(pal["EditorBackground"]);
            CardBrush = GetCachedBrush(pal["Card"]);
            PrimaryTextBrush = GetCachedBrush(pal["PrimaryText"]);
            MutedTextBrush = GetCachedBrush(pal["MutedText"]);
            SurfaceBorderBrush = GetCachedBrush(pal["SurfaceBorder"]);
            AccentBrush = GetCachedBrush(pal["Accent"]);
            _themeAccentHex = pal["Accent"]; _windowBackgroundHex = pal["WindowBackground"];
            _hasThemeAccent = false; _hasWindowBackground = false;
            ThemeAccentPreviewBrush = GetCachedBrush(pal["Accent"]);
        }
        RefreshSystemAccentPreview();
        var resolvedAccent = _accentColorMode switch
        {
            "theme" => _themeAccentHex,
            "windows" => _systemAccentHex,
            "custom" => _customAccentHex,
            _ => KodoAccentHex
        };
        try { AccentBrush = GetCachedBrush(resolvedAccent); } catch { AccentBrush = GetCachedBrush(KodoAccentHex); }
        AccentForegroundBrush = GetAccentForeground(AccentBrush);
        SyncSystemAccentResources(AccentBrush);
        RefreshAccentDepthResources();
    }

    private void ApplyThemeBrushes(string themeName) { SetThemeBrushesCore(themeName); RefreshSystemThemePreview(); }

    private void ApplyTheme(string themeName)
    {
        SetThemeBrushesCore(themeName);
        RaiseMany(nameof(WindowBackgroundBrush), nameof(TopBarBrush), nameof(SidebarBrush), nameof(ButtonBrush), nameof(ButtonHoverBrush), nameof(EditorBackgroundBrush), nameof(CardBrush), nameof(PrimaryTextBrush), nameof(MutedTextBrush), nameof(SurfaceBorderBrush), nameof(HasThemeAccent), nameof(IsAccentKodo), nameof(IsAccentTheme), nameof(ThemeAccentPreviewBrush), nameof(IsSystemThemeActive), nameof(IsDarkThemeActive), nameof(IsLightThemeActive));
        RefreshSystemThemePreview();
        ApplyAccentOverride();
        SaveSettings(); RefreshState(fullRefresh: true); RefreshExtensionTheme();
    }

    private void ApplyAccentOverride()
    {
        RefreshSystemAccentPreview();

        if (_accentColorMode == "kodo")
        {
            AccentBrush = GetCachedBrush(KodoAccentHex);
            AccentForegroundBrush = GetAccentForeground(AccentBrush);
            SyncSystemAccentResources(AccentBrush);
            OnPropertyChanged(nameof(AccentBrush));
            OnPropertyChanged(nameof(AccentForegroundBrush));
            RefreshAccentDepthResources();
            ApplyThemeToEditor();
            return;
        }

        var hex = _accentColorMode switch
        {
            "theme" => _themeAccentHex,
            "windows" => _systemAccentHex,
            "custom" => _customAccentHex,
            _ => KodoAccentHex
        };
        try { AccentBrush = GetCachedBrush(hex); }
        catch { AccentBrush = GetCachedBrush(KodoAccentHex); }
        AccentForegroundBrush = GetAccentForeground(AccentBrush);
        SyncSystemAccentResources(AccentBrush);
        OnPropertyChanged(nameof(AccentBrush));
        OnPropertyChanged(nameof(AccentForegroundBrush));
        RefreshAccentDepthResources();
        ApplyThemeToEditor();
    }

    private void RefreshSystemAccentPreview()
    {
        var detected = GetWindowsAccentColor();
        _hasSystemAccent = !string.IsNullOrWhiteSpace(detected);
        _systemAccentHex = detected ?? (_hasThemeAccent && !string.IsNullOrWhiteSpace(_themeAccentHex) ? _themeAccentHex : KodoAccentHex);

        try { WindowsAccentPreviewBrush = GetCachedBrush(_systemAccentHex); }
        catch { WindowsAccentPreviewBrush = GetCachedBrush(KodoAccentHex); }

        OnPropertyChanged(nameof(WindowsAccentPreviewBrush));
        OnPropertyChanged(nameof(HasSystemAccent));
    }

    private static string? GetWindowsAccentColor() => SystemThemeHelper.GetSystemAccentHex();
    private static bool? GetWindowsAppsUseLightTheme() => SystemThemeHelper.GetIsLightTheme();

    private static string ResolveSystemThemeName() =>
        GetWindowsAppsUseLightTheme() == true ? "Light" : "Dark";

    private void RefreshSystemThemePreview()
    {
        var isLight = GetWindowsAppsUseLightTheme() == true;
        SystemThemePreviewBackground = GetCachedBrush(isLight ? "#FFFFFF" : KodoDesignTokens.WindowBackground);
        SystemThemePreviewBorder = GetCachedBrush(isLight ? KodoDesignTokens.LightSurfaceBorder : KodoDesignTokens.SurfaceBorder);
        OnPropertyChanged(nameof(SystemThemePreviewBackground));
        OnPropertyChanged(nameof(SystemThemePreviewBorder));
    }

    private async void AccentColorPickerButton_OnClick(object? sender, RoutedEventArgs e)
    {
        Window? dialog = null;
        var confirmed = false;

        var initialColor = Color.Parse(KodoDesignTokens.DefaultAccentHex);
        try { initialColor = Color.Parse(_customAccentHex); } catch { }

        RgbToHsv(initialColor.R, initialColor.G, initialColor.B,
            out var hue, out var sat, out var val);

        var hueCanvas = new Canvas { Width = 300, Height = 20 };
        var hueGrad = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        };
        foreach (var (offset, h) in new (double, double)[]
            { (0,0),(1/6d,60),(2/6d,120),(3/6d,180),(4/6d,240),(5/6d,300),(1,360) })
        {
            HsvToRgb(h, 1, 1, out var hr2, out var hg2, out var hb2);
            hueGrad.GradientStops.Add(new GradientStop(Color.FromRgb(hr2, hg2, hb2), offset));
        }
        var hueRect = new Avalonia.Controls.Shapes.Rectangle
        { Width = 300, Height = 20, Fill = hueGrad, RadiusX = 4, RadiusY = 4 };
        hueCanvas.Children.Add(hueRect);

        var hueCursor = new Avalonia.Controls.Shapes.Rectangle
        {
            Width = 4,
            Height = 24,
            Fill = Brushes.White,
            RadiusX = 2,
            RadiusY = 2,
            Stroke = new SolidColorBrush(Colors.Black),
            StrokeThickness = 1,
        };
        Canvas.SetTop(hueCursor, -2);
        Canvas.SetLeft(hueCursor, hue / 360.0 * 296);
        hueCanvas.Children.Add(hueCursor);

        const double svSize = 300.0;
        const double svHeight = 180.0;
        var svCanvas = new Canvas { Width = svSize, Height = svHeight };

        var svHueFill = new Avalonia.Controls.Shapes.Rectangle { Width = svSize, Height = svHeight, RadiusX = 4, RadiusY = 4 };
        var svWhiteOverlay = new Avalonia.Controls.Shapes.Rectangle { Width = svSize, Height = svHeight, RadiusX = 4, RadiusY = 4 };
        var svBlackOverlay = new Avalonia.Controls.Shapes.Rectangle
        {
            Width = svSize,
            Height = svHeight,
            RadiusX = 4,
            RadiusY = 4,
            Fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0,   0, 0, 0), 0),
                    new GradientStop(Color.FromArgb(255, 0, 0, 0), 1),
                },
            },
        };

        void RefreshSvSquare()
        {
            HsvToRgb(hue, 1, 1, out var hr3, out var hg3, out var hb3);
            svHueFill.Fill = new SolidColorBrush(Color.FromRgb(hr3, hg3, hb3));
            svWhiteOverlay.Fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(255, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(0,   255, 255, 255), 1),
                },
            };
        }
        RefreshSvSquare();

        svCanvas.Children.Add(svHueFill);
        svCanvas.Children.Add(svWhiteOverlay);
        svCanvas.Children.Add(svBlackOverlay);

        var svCursor = new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 12,
            Height = 12,
            Stroke = Brushes.White,
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Colors.Transparent),
        };
        Canvas.SetLeft(svCursor, sat * svSize - 6);
        Canvas.SetTop(svCursor, (1 - val) * svHeight - 6);
        svCanvas.Children.Add(svCursor);

        var previewBorder = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = KodoDesignTokens.ControlRadius,
            BorderBrush = SurfaceBorderBrush,
            BorderThickness = new Thickness(1),
        };

        var hexInput = new TextBox
        {
            Text = _customAccentHex,
            PlaceholderText = "#RRGGBB",
            MaxLength = 7,
            Foreground = PrimaryTextBrush,
            Background = ButtonBrush,
            BorderBrush = SurfaceBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6),
            FontSize = 13,
            CaretBrush = PrimaryTextBrush,
            Width = 110,
        };

        var syncingHexFromPicker = false;
        void UpdateAll()
        {
            HsvToRgb(hue, sat, val, out var r2, out var g2, out var b2);
            var c = Color.FromRgb(r2, g2, b2);
            previewBorder.Background = new SolidColorBrush(c);
            syncingHexFromPicker = true;
            try { hexInput.Text = $"#{r2:X2}{g2:X2}{b2:X2}"; }
            finally { syncingHexFromPicker = false; }
            Canvas.SetLeft(hueCursor, hue / 360.0 * 296);
            Canvas.SetLeft(svCursor, sat * svSize - 6);
            Canvas.SetTop(svCursor, (1 - val) * svHeight - 6);
            RefreshSvSquare();
        }
        UpdateAll();

        hueCanvas.PointerPressed += (_, pe) =>
        {
            pe.Pointer.Capture(hueCanvas);
            hue = Math.Clamp(pe.GetPosition(hueCanvas).X / 300.0 * 360, 0, 360);
            UpdateAll();
        };
        hueCanvas.PointerMoved += (_, pe) =>
        {
            if (pe.Pointer.Captured != hueCanvas) return;
            hue = Math.Clamp(pe.GetPosition(hueCanvas).X / 300.0 * 360, 0, 360);
            UpdateAll();
        };
        hueCanvas.PointerReleased += (_, pe) => pe.Pointer.Capture(null);

        svCanvas.PointerPressed += (_, pe) =>
        {
            pe.Pointer.Capture(svCanvas);
            var p = pe.GetPosition(svCanvas);
            sat = Math.Clamp(p.X / svSize, 0, 1);
            val = Math.Clamp(1 - p.Y / svHeight, 0, 1);
            UpdateAll();
        };
        svCanvas.PointerMoved += (_, pe) =>
        {
            if (pe.Pointer.Captured != svCanvas) return;
            var p = pe.GetPosition(svCanvas);
            sat = Math.Clamp(p.X / svSize, 0, 1);
            val = Math.Clamp(1 - p.Y / svHeight, 0, 1);
            UpdateAll();
        };
        svCanvas.PointerReleased += (_, pe) => pe.Pointer.Capture(null);

        hexInput.TextChanged += (_, _) =>
        {
            if (syncingHexFromPicker) return;
            try
            {
                var t = hexInput.Text?.Trim() ?? "";
                if (!t.StartsWith('#')) t = "#" + t;
                var c = Color.Parse(t);
                RgbToHsv(c.R, c.G, c.B, out hue, out sat, out val);
                previewBorder.Background = new SolidColorBrush(c);
                Canvas.SetLeft(hueCursor, hue / 360.0 * 296);
                Canvas.SetLeft(svCursor, sat * svSize - 6);
                Canvas.SetTop(svCursor, (1 - val) * svHeight - 6);
                RefreshSvSquare();
            }
            catch { }
        };

        hexInput.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Enter) { confirmed = true; dialog!.Close(); }
            if (ke.Key == Key.Escape) { dialog!.Close(); }
        };

        var headerRow = DialogHeader.Create(AccentBrush, PrimaryTextBrush, AccentForegroundBrush, KodoIcons.Droplet,
            $"Custom Accent {char.ToUpperInvariant(RegionalSpelling.Color[0])}{RegionalSpelling.Color[1..]}");

        var headerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);

        var footerDivider = DialogHeader.CreateDivider(SurfaceBorderBrush);

        var inner = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                headerRow,
                new TextBlock { Text = $"Pick a {RegionalSpelling.Color} for highlights, selections and buttons", FontSize = 12, Foreground = MutedTextBrush, TextWrapping = TextWrapping.Wrap, Opacity = 0.92 },
                headerDivider,
                new Border
                {
                    Background = WindowBackgroundBrush,
                    BorderBrush = SurfaceBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = KodoDesignTokens.ControlRadius,
                    Padding = new Thickness(10),
                    Child = new StackPanel
                    {
                        Spacing = 12,
                        Children = { svCanvas, hueCanvas }
                    }
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children = { previewBorder, hexInput },
                },
                footerDivider,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children =
                    {
                        CreateDialogButton("Cancel", ButtonBrush, SurfaceBorderBrush, PrimaryTextBrush,
                            () => dialog!.Close()),
                        CreateDialogButton("Apply", AccentBrush, AccentBrush, AccentForegroundBrush,
                            () => { confirmed = true; dialog!.Close(); }),
                    }
                }
            }
        };

        dialog = new Window
        {
            Width = 400,
            SizeToContent = SizeToContent.Height,
            MinWidth = 380,
            MaxHeight = 560,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = $"Custom Accent {char.ToUpperInvariant(RegionalSpelling.Color[0])}{RegionalSpelling.Color[1..]}",
            Background = WindowBackgroundBrush,
            Content = CreateDialogSurface(inner)
        };

        dialog.Opened += (_, _) => { hexInput.Focus(); hexInput.SelectAll(); };
        using (PerformanceBudget.TrackModal())
        {
            await dialog.ShowDialog(this);
        }

        if (!confirmed) return;
        var hex = hexInput.Text?.Trim() ?? string.Empty;
        if (!hex.StartsWith('#')) hex = "#" + hex;
        try
        {
            Brush.Parse(hex);
            _customAccentHex = hex;
            CustomAccentHex = hex;
            AccentColorMode = "custom";
            SaveSettings(immediate: true, synchronous: true);
            ApplyAccentOverride();
        }
        catch { }
    }

    private static void RgbToHsv(byte r, byte g, byte b,
        out double h, out double s, out double v)
    {
        var rf = r / 255.0; var gf = g / 255.0; var bf = b / 255.0;
        var max = Math.Max(rf, Math.Max(gf, bf));
        var min = Math.Min(rf, Math.Min(gf, bf));
        var delta = max - min;
        v = max;
        s = max == 0 ? 0 : delta / max;
        if (delta == 0) { h = 0; return; }
        if (max == rf) h = 60 * (((gf - bf) / delta) % 6);
        else if (max == gf) h = 60 * (((bf - rf) / delta) + 2);
        else h = 60 * (((rf - gf) / delta) + 4);
        if (h < 0) h += 360;
    }

    private static void HsvToRgb(double h, double s, double v,
        out byte r, out byte g, out byte b)
    {
        if (s == 0) { r = g = b = (byte)(v * 255); return; }
        var i = (int)(h / 60) % 6;
        var f = h / 60 - Math.Floor(h / 60);
        var p = v * (1 - s); var q = v * (1 - f * s); var t = v * (1 - (1 - f) * s);
        var (rf, gf, bf) = i switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        r = (byte)(rf * 255); g = (byte)(gf * 255); b = (byte)(bf * 255);
    }

    private void AccentKodoButton_OnClick(object? sender, RoutedEventArgs e)
    {
        AccentColorMode = "kodo";
        SaveSettings(immediate: true, synchronous: true);
        ApplyAccentOverride();
    }

    private void AccentThemeButton_OnClick(object? sender, RoutedEventArgs e)
    {
        AccentColorMode = "theme";
        SaveSettings(immediate: true, synchronous: true);
        ApplyAccentOverride();
    }

    private void AccentWindowsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        AccentColorMode = "windows";
        SaveSettings(immediate: true, synchronous: true);
        ApplyAccentOverride();
    }

    private int _systemAccentProbeInFlight;

    private void WindowsAccentPollTimer_OnTick(object? sender, EventArgs e)
    {
        if (IsSystemPollingDisabled || !IsActive) return;
        if (_accentColorMode != "windows" && !IsSystemThemeActive) return;
        if (System.Threading.Interlocked.Exchange(ref _systemAccentProbeInFlight, 1) == 1) return;

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var current = GetWindowsAccentColor() ?? string.Empty;

                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (current == _lastSeenWindowsAccentHex) return;
                    _lastSeenWindowsAccentHex = current;
                    KodoDiagnostics.LogDebug($"System accent changed to '{current}' (detected: {current.Length > 0}).");
                    ApplyAccentOverride();
                    if (_accentColorMode == "windows")
                    {
                        ApplyThemeToEditor();
                        RefreshExtensionTheme();
                    }
                });
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug("System accent poll failed.", ex);
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _systemAccentProbeInFlight, 0);
            }
        });
    }

    private void WindowsThemePollTimer_OnTick(object? sender, EventArgs e)
    {
        if (IsSystemPollingDisabled || !IsActive) return;
        if (!IsSystemThemeActive && _accentColorMode != "windows") return;

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var current = ResolveSystemThemeName();

                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (current == _lastSeenWindowsThemeName) return;
                    _lastSeenWindowsThemeName = current;
                    RefreshSystemThemePreview();
                    if (IsSystemThemeActive)
                        ApplyTheme("System");
                });
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug("System theme poll failed.", ex);
            }
        });
    }

    private void ThemeButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string themeName })
            ApplyTheme(themeName);
    }

    private void ThemeGroupHeader_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ThemeExtensionGroup group })
            group.IsExpanded = !group.IsExpanded;
    }

    private void ThemesTabButton_OnClick(object? sender, RoutedEventArgs e) =>
        OpenMarketplaceTab(ExtensionsTabModes.Themes);

}
