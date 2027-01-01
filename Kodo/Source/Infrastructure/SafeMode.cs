// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Kodo;

internal enum SafeModeActivationSource
{
    None,
    CommandLine,
    StartupRecovery,
}

internal sealed record SafeModeRequest(bool Explicit)
{
    public const string Flag = "--safe-mode";

    public static SafeModeRequest Parse(IEnumerable<string>? arguments) =>
        new(arguments?.Any(argument => string.Equals(argument, Flag, StringComparison.OrdinalIgnoreCase)) == true);
}

internal sealed record SafeModeRestriction(string Feature, string Impact);

internal sealed class SafeModePolicy
{
    public static SafeModePolicy Normal { get; } = new();

    public static SafeModePolicy Restricted { get; } = new()
    {
        IsRestricted = true,
        AllowExtensionPlugins = false,
        AllowExtensionAutoUpdates = false,
        AllowCompilerIndexFetch = false,
        AllowLanguageServers = false,
        AllowSessionRestore = false,
        AllowAutomaticAppUpdates = false,
        AllowPersonalization = false,
        AllowInsight = false,
        AllowDiscordPresence = false,
        AllowStartupNetwork = false,
        AllowFileAssociationRegistration = false,
    };

    public bool IsRestricted { get; private init; }

    public bool AllowExtensionPlugins { get; private init; } = true;

    public bool AllowExtensionAutoUpdates { get; private init; } = true;

    public bool AllowCompilerIndexFetch { get; private init; } = true;

    public bool AllowLanguageServers { get; private init; } = true;

    public bool AllowSessionRestore { get; private init; } = true;

    public bool AllowAutomaticAppUpdates { get; private init; } = true;

    public bool AllowPersonalization { get; private init; } = true;

    public bool AllowInsight { get; private init; } = true;

    public bool AllowDiscordPresence { get; private init; } = true;

    public bool AllowStartupNetwork { get; private init; } = true;

    public bool AllowFileAssociationRegistration { get; private init; } = true;

    public IReadOnlyList<SafeModeRestriction> Restrictions
    {
        get
        {
            var restrictions = new List<SafeModeRestriction>();
            if (!AllowLanguageServers)
                restrictions.Add(new("Language servers", "code completion, diagnostics, hover, signature help, folding hints and semantic highlighting are unavailable."));
            if (!AllowExtensionPlugins)
                restrictions.Add(new("Extension plugins", "third-party plugins and their commands are not loaded. Installed languages and themes still work."));
            if (!AllowExtensionAutoUpdates)
                restrictions.Add(new("Extension updates", "installed extensions are not checked or updated automatically."));
            if (!AllowSessionRestore)
                restrictions.Add(new("Session restore", "previous tabs, panes and folders are not reopened automatically."));
            if (!AllowAutomaticAppUpdates)
                restrictions.Add(new("Application updates", "Kodo does not check for or install updates automatically."));
            if (!AllowPersonalization)
                restrictions.Add(new(RegionalSpelling.Apply("Personalization"), "Quick Actions, Command Palette and search learning are paused."));
            if (!AllowInsight)
                restrictions.Add(new("Insight analysis", "code suggestions, error detection and dead-code analysis are off."));
            if (!AllowDiscordPresence)
                restrictions.Add(new("Discord Rich Presence", "activity sharing is off."));
            if (!AllowCompilerIndexFetch)
                restrictions.Add(new("Compiler index", "installed compilers stay available, but the remote compiler index and automatic compiler detection are off."));
            if (!AllowStartupNetwork)
                restrictions.Add(new("Startup network services", "marketplace refresh, release notes and announcements are not fetched automatically."));
            if (!AllowFileAssociationRegistration)
                restrictions.Add(new("File associations", "Kodo does not register file associations or desktop entries."));
            return restrictions;
        }
    }

    public string DescribeDisabledFeatures()
    {
        var restrictions = Restrictions;
        if (restrictions.Count == 0)
            return "No features are disabled.";
        return string.Join(" ", restrictions.Select(restriction => $"{restriction.Feature}: {restriction.Impact}"));
    }
}

internal static class SafeModeSession
{
    private static readonly HashSet<string> LoggedSkips = new(StringComparer.Ordinal);

    public static bool IsActive { get; private set; }

    public static SafeModePolicy Policy { get; private set; } = SafeModePolicy.Normal;

    public static SafeModeActivationSource ActivationSource { get; private set; }

    public static string? ActivationDetail { get; private set; }

    public static void Activate(SafeModeActivationSource source, string? detail = null)
    {
        IsActive = true;
        Policy = SafeModePolicy.Restricted;
        ActivationSource = source;
        ActivationDetail = detail;
        LoggedSkips.Clear();
        StartupTrace.Mark("safe mode active", $"source={source}");
        try
        {
            KodoDiagnostics.ReportRuntimeMetric("safe-mode", "active", $"source={source} restrictions={Policy.Restrictions.Count}");
            KodoDiagnostics.LogDebug(
                $"Safe mode active (source={source}){(string.IsNullOrWhiteSpace(detail) ? string.Empty : $": {detail}")}. " +
                $"Disabled: {string.Join(", ", Policy.Restrictions.Select(restriction => restriction.Feature))}.");
        }
        catch
        {
        }
    }

    public static void Deactivate()
    {
        IsActive = false;
        Policy = SafeModePolicy.Normal;
        ActivationSource = SafeModeActivationSource.None;
        ActivationDetail = null;
        LoggedSkips.Clear();
    }

    public static void LogSkipped(string subsystem, string reason)
    {
        lock (LoggedSkips)
        {
            if (!IsActive || !LoggedSkips.Add(subsystem))
                return;
        }
        KodoDiagnostics.LogDebug($"Safe mode skipped {subsystem}: {reason}");
    }

    public static string Describe()
    {
        if (!IsActive)
            return "Kodo is running normally.";
        var source = ActivationSource switch
        {
            SafeModeActivationSource.CommandLine => "started with --safe-mode",
            SafeModeActivationSource.StartupRecovery => "started after repeated unsuccessful launches",
            _ => "started in Safe Mode",
        };
        return $"Kodo is running in Safe Mode ({source}). {Policy.DescribeDisabledFeatures()}";
    }
}

internal sealed record SafeModeSettingsBaseline(
    bool RestoreOpenTabsOnLaunchEnabled,
    bool AutoUpdateAppEnabled,
    bool AutoUpdateAppInBackgroundEnabled,
    bool AutoUpdateExtensionsEnabled,
    bool AutoUpdateExtensionsInBackgroundEnabled,
    bool LspEnabled,
    bool DiscordRichPresenceEnabled,
    bool QuickActionsLearningEnabled,
    bool PaletteLearningEnabled,
    bool InsightLearningEnabled,
    bool InsightEnabled,
    bool InsightCodeSuggestionsEnabled,
    bool InsightDeadCodeEnabled,
    bool InsightErrorDetectionEnabled,
    List<string> OpenTabPaths,
    string? ActiveTabPath,
    bool SplitEditorVisible,
    string? PrimaryPaneTabPath,
    string? SecondaryPaneTabPath,
    List<string> PrimaryPaneTabPaths,
    List<string> SecondaryPaneTabPaths,
    bool ActivePaneIsSecondary,
    string? LastOpenedFolderPath,
    string? ActivePage,
    string? AtlasProjectRoot,
    string? AtlasSelectedNodeId,
    List<string> AtlasExpandedNodeIds,
    List<AtlasSavedEdge> AtlasCodebaseMapEdges)
{
    public static SafeModeSettingsBaseline Capture(AppSettings settings) => new(
        settings.RestoreOpenTabsOnLaunchEnabled,
        settings.AutoUpdateAppEnabled,
        settings.AutoUpdateAppInBackgroundEnabled,
        settings.AutoUpdateExtensionsEnabled,
        settings.AutoUpdateExtensionsInBackgroundEnabled,
        settings.LspEnabled,
        settings.DiscordRichPresenceEnabled,
        settings.QuickActionsLearningEnabled,
        settings.PaletteLearningEnabled,
        settings.InsightLearningEnabled,
        settings.InsightEnabled,
        settings.InsightCodeSuggestionsEnabled,
        settings.InsightDeadCodeEnabled,
        settings.InsightErrorDetectionEnabled,
        [.. settings.OpenTabPaths ?? []],
        settings.ActiveTabPath,
        settings.SplitEditorVisible,
        settings.PrimaryPaneTabPath,
        settings.SecondaryPaneTabPath,
        [.. settings.PrimaryPaneTabPaths ?? []],
        [.. settings.SecondaryPaneTabPaths ?? []],
        settings.ActivePaneIsSecondary,
        settings.LastOpenedFolderPath,
        settings.ActivePage,
        settings.AtlasProjectRoot,
        settings.AtlasSelectedNodeId,
        [.. settings.AtlasExpandedNodeIds ?? []],
        [.. settings.AtlasCodebaseMapEdges ?? []]);

    public void ApplyTo(AppSettings settings)
    {
        settings.RestoreOpenTabsOnLaunchEnabled = RestoreOpenTabsOnLaunchEnabled;
        settings.AutoUpdateAppEnabled = AutoUpdateAppEnabled;
        settings.AutoUpdateAppInBackgroundEnabled = AutoUpdateAppInBackgroundEnabled;
        settings.AutoUpdateExtensionsEnabled = AutoUpdateExtensionsEnabled;
        settings.AutoUpdateExtensionsInBackgroundEnabled = AutoUpdateExtensionsInBackgroundEnabled;
        settings.LspEnabled = LspEnabled;
        settings.DiscordRichPresenceEnabled = DiscordRichPresenceEnabled;
        settings.QuickActionsLearningEnabled = QuickActionsLearningEnabled;
        settings.PaletteLearningEnabled = PaletteLearningEnabled;
        settings.InsightLearningEnabled = InsightLearningEnabled;
        settings.InsightEnabled = InsightEnabled;
        settings.InsightCodeSuggestionsEnabled = InsightCodeSuggestionsEnabled;
        settings.InsightDeadCodeEnabled = InsightDeadCodeEnabled;
        settings.InsightErrorDetectionEnabled = InsightErrorDetectionEnabled;
        settings.OpenTabPaths = [.. OpenTabPaths];
        settings.ActiveTabPath = ActiveTabPath;
        settings.SplitEditorVisible = SplitEditorVisible;
        settings.PrimaryPaneTabPath = PrimaryPaneTabPath;
        settings.SecondaryPaneTabPath = SecondaryPaneTabPath;
        settings.PrimaryPaneTabPaths = [.. PrimaryPaneTabPaths];
        settings.SecondaryPaneTabPaths = [.. SecondaryPaneTabPaths];
        settings.ActivePaneIsSecondary = ActivePaneIsSecondary;
        settings.LastOpenedFolderPath = LastOpenedFolderPath;
        settings.ActivePage = ActivePage;
        settings.AtlasProjectRoot = AtlasProjectRoot;
        settings.AtlasSelectedNodeId = AtlasSelectedNodeId;
        settings.AtlasExpandedNodeIds = [.. AtlasExpandedNodeIds];
        settings.AtlasCodebaseMapEdges = [.. AtlasCodebaseMapEdges];
    }
}
