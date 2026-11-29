// Licensed under the GNU GPL-v3.0
using Kodo;
using Kodo.Models;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Kodo.Tests;

public sealed class SafeModeRequestTests
{
    [Fact]
    public void Parse_DetectsTheExplicitFlag()
    {
        Assert.True(SafeModeRequest.Parse(["--safe-mode"]).Explicit);
    }

    [Fact]
    public void Parse_IsCaseInsensitive()
    {
        Assert.True(SafeModeRequest.Parse(["--SAFE-MODE"]).Explicit);
    }

    [Fact]
    public void Parse_IgnoresUnrelatedArguments()
    {
        var request = SafeModeRequest.Parse(["--relaunch", @"C:\work\Program.cs", "--reset-kodo"]);

        Assert.False(request.Explicit);
    }

    [Fact]
    public void Parse_ToleratesMissingArguments()
    {
        Assert.False(SafeModeRequest.Parse(null).Explicit);
        Assert.False(SafeModeRequest.Parse(Array.Empty<string>()).Explicit);
    }
}

public sealed class SafeModePolicyTests
{
    [Fact]
    public void NormalPolicy_LeavesEverySubsystemAvailable()
    {
        var policy = SafeModePolicy.Normal;

        Assert.False(policy.IsRestricted);
        Assert.True(policy.AllowExtensionPlugins);
        Assert.True(policy.AllowExtensionAutoUpdates);
        Assert.True(policy.AllowCompilerIndexFetch);
        Assert.True(policy.AllowLanguageServers);
        Assert.True(policy.AllowSessionRestore);
        Assert.True(policy.AllowAutomaticAppUpdates);
        Assert.True(policy.AllowPersonalization);
        Assert.True(policy.AllowInsight);
        Assert.True(policy.AllowDiscordPresence);
        Assert.True(policy.AllowStartupNetwork);
        Assert.True(policy.AllowFileAssociationRegistration);
        Assert.Empty(policy.Restrictions);
    }

    [Fact]
    public void RestrictedPolicy_DisablesOnlyOptionalSubsystems()
    {
        var policy = SafeModePolicy.Restricted;

        Assert.True(policy.IsRestricted);
        Assert.False(policy.AllowExtensionPlugins);
        Assert.False(policy.AllowExtensionAutoUpdates);
        Assert.False(policy.AllowCompilerIndexFetch);
        Assert.False(policy.AllowLanguageServers);
        Assert.False(policy.AllowSessionRestore);
        Assert.False(policy.AllowAutomaticAppUpdates);
        Assert.False(policy.AllowPersonalization);
        Assert.False(policy.AllowInsight);
        Assert.False(policy.AllowDiscordPresence);
        Assert.False(policy.AllowStartupNetwork);
        Assert.False(policy.AllowFileAssociationRegistration);
    }

    [Fact]
    public void RestrictedPolicy_LeavesCoreEditorFeaturesOutOfScope()
    {
        var features = SafeModePolicy.Restricted.Restrictions.Select(restriction => restriction.Feature).ToList();

        Assert.DoesNotContain("Editor", features);
        Assert.DoesNotContain("File explorer", features);
        Assert.DoesNotContain("Search", features);
        Assert.DoesNotContain("Terminal", features);
        Assert.DoesNotContain("Git", features);
    }

    [Fact]
    public void RestrictedPolicy_ExplainsEveryRestriction()
    {
        var policy = SafeModePolicy.Restricted;

        Assert.Equal(11, policy.Restrictions.Count);
        Assert.All(policy.Restrictions, restriction =>
        {
            Assert.False(string.IsNullOrWhiteSpace(restriction.Feature));
            Assert.False(string.IsNullOrWhiteSpace(restriction.Impact));
        });

        var description = policy.DescribeDisabledFeatures();
        Assert.Contains("Language servers", description, StringComparison.Ordinal);
        Assert.Contains("Extension plugins", description, StringComparison.Ordinal);
        Assert.Contains("Session restore", description, StringComparison.Ordinal);
        Assert.Contains("Application updates", description, StringComparison.Ordinal);
    }
}

[Collection("SafeModeSession")]
public sealed class SafeModeSessionTests
{
    [Fact]
    public void Activate_SetsPolicyAndExplainsTheSession()
    {
        try
        {
            SafeModeSession.Activate(SafeModeActivationSource.CommandLine, "started with --safe-mode");

            Assert.True(SafeModeSession.IsActive);
            Assert.Same(SafeModePolicy.Restricted, SafeModeSession.Policy);
            Assert.Equal(SafeModeActivationSource.CommandLine, SafeModeSession.ActivationSource);
            Assert.Equal("started with --safe-mode", SafeModeSession.ActivationDetail);
            Assert.Contains("Safe Mode", SafeModeSession.Describe(), StringComparison.Ordinal);
            Assert.Contains("Language servers", SafeModeSession.Describe(), StringComparison.Ordinal);
        }
        finally
        {
            SafeModeSession.Deactivate();
        }
    }

    [Fact]
    public void Deactivate_RestoresNormalPolicy()
    {
        SafeModeSession.Activate(SafeModeActivationSource.StartupRecovery);

        SafeModeSession.Deactivate();

        Assert.False(SafeModeSession.IsActive);
        Assert.Same(SafeModePolicy.Normal, SafeModeSession.Policy);
        Assert.Equal(SafeModeActivationSource.None, SafeModeSession.ActivationSource);
        Assert.Contains("normally", SafeModeSession.Describe(), StringComparison.Ordinal);
    }
}

public sealed class SafeModeSettingsBaselineTests
{
    [Fact]
    public void ApplyTo_RestoresRestrictedPreferencesFromBeforeTheSession()
    {
        var loaded = new AppSettings
        {
            RestoreOpenTabsOnLaunchEnabled = true,
            AutoUpdateAppEnabled = true,
            AutoUpdateAppInBackgroundEnabled = true,
            AutoUpdateExtensionsEnabled = true,
            AutoUpdateExtensionsInBackgroundEnabled = true,
            LspEnabled = true,
            DiscordRichPresenceEnabled = true,
            QuickActionsLearningEnabled = true,
            PaletteLearningEnabled = true,
            InsightLearningEnabled = true,
            InsightEnabled = true,
            InsightCodeSuggestionsEnabled = true,
            InsightDeadCodeEnabled = true,
            InsightErrorDetectionEnabled = true,
            OpenTabPaths = [@"C:\work\one.cs", @"C:\work\two.cs"],
            ActiveTabPath = @"C:\work\two.cs",
            SplitEditorVisible = true,
            PrimaryPaneTabPath = @"C:\work\one.cs",
            SecondaryPaneTabPath = @"C:\work\two.cs",
            PrimaryPaneTabPaths = [@"C:\work\one.cs"],
            SecondaryPaneTabPaths = [@"C:\work\two.cs"],
            ActivePaneIsSecondary = true,
            LastOpenedFolderPath = @"C:\work",
        };
        var baseline = SafeModeSettingsBaseline.Capture(loaded);

        var sessionSnapshot = new AppSettings
        {
            RestoreOpenTabsOnLaunchEnabled = false,
            AutoUpdateAppEnabled = false,
            AutoUpdateAppInBackgroundEnabled = false,
            AutoUpdateExtensionsEnabled = false,
            AutoUpdateExtensionsInBackgroundEnabled = false,
            LspEnabled = false,
            DiscordRichPresenceEnabled = false,
            QuickActionsLearningEnabled = false,
            PaletteLearningEnabled = false,
            InsightLearningEnabled = false,
            InsightEnabled = false,
            InsightCodeSuggestionsEnabled = false,
            InsightDeadCodeEnabled = false,
            InsightErrorDetectionEnabled = false,
            OpenTabPaths = [],
            ActiveTabPath = null,
            SplitEditorVisible = false,
            PrimaryPaneTabPath = null,
            SecondaryPaneTabPath = null,
            PrimaryPaneTabPaths = [],
            SecondaryPaneTabPaths = [],
            ActivePaneIsSecondary = false,
            LastOpenedFolderPath = null,
            EditorFontSize = 18,
        };

        baseline.ApplyTo(sessionSnapshot);

        Assert.True(sessionSnapshot.RestoreOpenTabsOnLaunchEnabled);
        Assert.True(sessionSnapshot.AutoUpdateAppEnabled);
        Assert.True(sessionSnapshot.AutoUpdateAppInBackgroundEnabled);
        Assert.True(sessionSnapshot.AutoUpdateExtensionsEnabled);
        Assert.True(sessionSnapshot.AutoUpdateExtensionsInBackgroundEnabled);
        Assert.True(sessionSnapshot.LspEnabled);
        Assert.True(sessionSnapshot.DiscordRichPresenceEnabled);
        Assert.True(sessionSnapshot.QuickActionsLearningEnabled);
        Assert.True(sessionSnapshot.PaletteLearningEnabled);
        Assert.True(sessionSnapshot.InsightLearningEnabled);
        Assert.True(sessionSnapshot.InsightEnabled);
        Assert.True(sessionSnapshot.InsightCodeSuggestionsEnabled);
        Assert.True(sessionSnapshot.InsightDeadCodeEnabled);
        Assert.True(sessionSnapshot.InsightErrorDetectionEnabled);
        Assert.Equal(new[] { @"C:\work\one.cs", @"C:\work\two.cs" }, sessionSnapshot.OpenTabPaths);
        Assert.Equal(@"C:\work\two.cs", sessionSnapshot.ActiveTabPath);
        Assert.True(sessionSnapshot.SplitEditorVisible);
        Assert.Equal(@"C:\work\one.cs", sessionSnapshot.PrimaryPaneTabPath);
        Assert.Equal(@"C:\work\two.cs", sessionSnapshot.SecondaryPaneTabPath);
        Assert.Equal(new[] { @"C:\work\one.cs" }, sessionSnapshot.PrimaryPaneTabPaths);
        Assert.Equal(new[] { @"C:\work\two.cs" }, sessionSnapshot.SecondaryPaneTabPaths);
        Assert.True(sessionSnapshot.ActivePaneIsSecondary);
        Assert.Equal(@"C:\work", sessionSnapshot.LastOpenedFolderPath);
        Assert.Equal(18, sessionSnapshot.EditorFontSize);
    }

    [Fact]
    public void BaselineAppliedSnapshot_RoundTripsThroughSettingsJson()
    {
        var baseline = SafeModeSettingsBaseline.Capture(new AppSettings
        {
            LspEnabled = true,
            RestoreOpenTabsOnLaunchEnabled = true,
            OpenTabPaths = [@"C:\work\one.cs"],
            LastOpenedFolderPath = @"C:\work",
        });
        var snapshot = new AppSettings
        {
            LspEnabled = false,
            RestoreOpenTabsOnLaunchEnabled = false,
            OpenTabPaths = [],
            LastOpenedFolderPath = null,
            EditorFontSize = 20,
        };

        baseline.ApplyTo(snapshot);
        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(snapshot))!;

        Assert.True(restored.LspEnabled);
        Assert.True(restored.RestoreOpenTabsOnLaunchEnabled);
        Assert.Equal(new[] { @"C:\work\one.cs" }, restored.OpenTabPaths);
        Assert.Equal(@"C:\work", restored.LastOpenedFolderPath);
        Assert.Equal(20, restored.EditorFontSize);
    }

    [Fact]
    public void ApplyTo_KeepsPreferencesThatWereAlreadyDisabled()
    {
        var baseline = SafeModeSettingsBaseline.Capture(new AppSettings
        {
            LspEnabled = false,
            RestoreOpenTabsOnLaunchEnabled = false,
        });

        var snapshot = new AppSettings { LspEnabled = true, RestoreOpenTabsOnLaunchEnabled = true };

        baseline.ApplyTo(snapshot);

        Assert.False(snapshot.LspEnabled);
        Assert.False(snapshot.RestoreOpenTabsOnLaunchEnabled);
    }
}

public sealed class SettingsFileRecoveryTests
{
    [Fact]
    public void TryPreserve_CopiesTheUnreadableFileAndLeavesTheOriginalInPlace()
    {
        using var temp = new TempDirectory();
        var originalPath = temp.Write("kodosettings.json", "{ not valid json");

        var copyPath = SettingsFileRecovery.TryPreserve(originalPath);

        Assert.NotNull(copyPath);
        Assert.NotEqual(originalPath, copyPath);
        Assert.True(File.Exists(originalPath));
        Assert.Equal("{ not valid json", File.ReadAllText(copyPath!));
        Assert.Contains("kodosettings.corrupt-", Path.GetFileName(copyPath), StringComparison.Ordinal);
    }

    [Fact]
    public void TryPreserve_ReturnsNullWhenTheFileIsMissing()
    {
        using var temp = new TempDirectory();

        Assert.Null(SettingsFileRecovery.TryPreserve(temp.Combine("kodosettings.json")));
    }
}

public sealed class StartupRecoveryStoreTests
{
    [Fact]
    public void FreshState_DoesNotOfferSafeMode()
    {
        using var temp = new TempDirectory();
        var store = new StartupRecoveryStore(temp.Combine("startup-recovery.json"));

        Assert.False(store.ShouldOfferSafeMode());
        Assert.Equal(0, store.Read().ConsecutiveFailures);
    }

    [Fact]
    public void OneUncleanStartup_DoesNotOfferSafeMode()
    {
        using var temp = new TempDirectory();
        var store = new StartupRecoveryStore(temp.Combine("startup-recovery.json"));

        store.RecordStartupAttempt(false);

        Assert.False(store.ShouldOfferSafeMode());
    }

    [Fact]
    public void TwoConsecutiveUncleanStartups_OfferSafeMode()
    {
        using var temp = new TempDirectory();
        var store = new StartupRecoveryStore(temp.Combine("startup-recovery.json"));

        store.RecordStartupAttempt(false);
        var state = store.RecordStartupAttempt(false);

        Assert.Equal(2, state.ConsecutiveFailures);
        Assert.True(store.ShouldOfferSafeMode());
    }

    [Fact]
    public void SafeModeAttempt_ResetsTheCountAndPreventsaLoop()
    {
        using var temp = new TempDirectory();
        var store = new StartupRecoveryStore(temp.Combine("startup-recovery.json"));
        store.RecordStartupAttempt(false);
        store.RecordStartupAttempt(false);

        var state = store.RecordStartupAttempt(true);

        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.True(state.LastStartWasSafeMode);
        Assert.False(store.ShouldOfferSafeMode());
    }

    [Fact]
    public void ClearAfterOffer_RequiresTwoFreshFailuresBeforeOfferingAgain()
    {
        using var temp = new TempDirectory();
        var store = new StartupRecoveryStore(temp.Combine("startup-recovery.json"));
        store.RecordStartupAttempt(false);
        store.RecordStartupAttempt(false);

        store.ClearAfterOffer();
        store.RecordStartupAttempt(false);

        Assert.False(store.ShouldOfferSafeMode());

        store.RecordStartupAttempt(false);

        Assert.True(store.ShouldOfferSafeMode());
    }

    [Fact]
    public void MarkHealthy_ClearsTheStoredState()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("startup-recovery.json");
        var store = new StartupRecoveryStore(path);
        store.RecordStartupAttempt(false);
        store.RecordStartupAttempt(false);

        store.MarkHealthy();

        Assert.False(File.Exists(path));
        Assert.False(store.ShouldOfferSafeMode());
    }

    [Fact]
    public void CorruptState_IsTreatedAsAFreshCountInsteadOfCrashing()
    {
        using var temp = new TempDirectory();
        var path = temp.Write("startup-recovery.json", "this is not json");
        var store = new StartupRecoveryStore(path);

        Assert.False(store.ShouldOfferSafeMode());

        var state = store.RecordStartupAttempt(false);

        Assert.Equal(1, state.ConsecutiveFailures);
    }

    [Fact]
    public void FailureCount_IsCapped()
    {
        using var temp = new TempDirectory();
        var store = new StartupRecoveryStore(temp.Combine("startup-recovery.json"));

        StartupRecoveryState state = new(0, false);
        for (var i = 0; i < StartupRecoveryState.MaxTrackedFailures + 5; i++)
            state = store.RecordStartupAttempt(false);

        Assert.Equal(StartupRecoveryState.MaxTrackedFailures, state.ConsecutiveFailures);
    }
}
