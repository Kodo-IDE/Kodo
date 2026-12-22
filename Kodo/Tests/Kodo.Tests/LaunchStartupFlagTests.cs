// Licensed under the GNU GPL-v3.0
using System;
using System.IO;
using Xunit;

namespace Kodo.Tests;

public sealed class LaunchStartupFlagTests
{
    [Fact]
    public void NoPrimary_StartsPrimaryWithStartupOptions()
    {
        var options = new LaunchCommandOptions
        {
            Relaunch = true,
            ResetKodo = true,
            SafeMode = true,
        };

        var decision = LaunchStartupPolicy.Decide(primaryAcquired: true, options);

        Assert.Equal(LaunchStartupDecisionKind.StartPrimary, decision.Kind);
    }

    [Fact]
    public void ExistingPrimary_SafeModeWithoutRelaunch_IsRejected()
    {
        var decision = LaunchStartupPolicy.Decide(primaryAcquired: false, new LaunchCommandOptions { SafeMode = true });

        Assert.Equal(LaunchStartupDecisionKind.Reject, decision.Kind);
        Assert.Equal(LaunchStartupPolicy.StartupOptionRequiresRestartCode, decision.ErrorCode);
        Assert.Contains("--safe-mode", decision.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("--relaunch", decision.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingPrimary_ResetWithoutRelaunch_IsRejected()
    {
        var decision = LaunchStartupPolicy.Decide(primaryAcquired: false, new LaunchCommandOptions { ResetKodo = true });

        Assert.Equal(LaunchStartupDecisionKind.Reject, decision.Kind);
        Assert.Equal(LaunchStartupPolicy.StartupOptionRequiresRestartCode, decision.ErrorCode);
        Assert.Contains("--reset-kodo", decision.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingPrimary_SafeModeAndResetWithoutRelaunch_IsRejected()
    {
        var decision = LaunchStartupPolicy.Decide(primaryAcquired: false, new LaunchCommandOptions
        {
            SafeMode = true,
            ResetKodo = true,
        });

        Assert.Equal(LaunchStartupDecisionKind.Reject, decision.Kind);
        Assert.Equal(LaunchStartupPolicy.StartupOptionRequiresRestartCode, decision.ErrorCode);
        Assert.Contains("--safe-mode", decision.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("--reset-kodo", decision.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingPrimary_RelaunchAfterOldInstanceExits_StartsNewPrimary()
    {
        var options = new LaunchCommandOptions
        {
            Relaunch = true,
            SafeMode = true,
            ResetKodo = true,
        };

        var decision = LaunchStartupPolicy.Decide(primaryAcquired: true, options);

        Assert.Equal(LaunchStartupDecisionKind.StartPrimary, decision.Kind);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ExistingPrimary_RelaunchTimeout_IsReportedForEveryStartupFlagCombination(bool safeMode, bool resetKodo)
    {
        var options = new LaunchCommandOptions
        {
            Relaunch = true,
            SafeMode = safeMode,
            ResetKodo = resetKodo,
        };

        var decision = LaunchStartupPolicy.Decide(primaryAcquired: false, options);

        Assert.Equal(LaunchStartupDecisionKind.Reject, decision.Kind);
        Assert.Equal(LaunchStartupPolicy.RelaunchTimeoutCode, decision.ErrorCode);
        Assert.Contains("Close Kodo", decision.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingPrimary_OrdinaryPaths_AllowHandoff()
    {
        var decision = LaunchStartupPolicy.Decide(primaryAcquired: false, new LaunchCommandOptions());

        Assert.Equal(LaunchStartupDecisionKind.Handoff, decision.Kind);
        Assert.Null(decision.ErrorCode);
    }

    [Fact]
    public void SafeMode_ActivatesOnlyInThePrimaryProcess()
    {
        var options = new LaunchCommandOptions { SafeMode = true };

        Assert.False(LaunchStartupPolicy.ShouldActivateSafeMode(primaryAcquired: false, options));
        Assert.True(LaunchStartupPolicy.ShouldActivateSafeMode(primaryAcquired: true, options));
        Assert.False(LaunchStartupPolicy.ShouldActivateSafeMode(primaryAcquired: true, new LaunchCommandOptions()));
    }

    [Fact]
    public void StartupOnlyFlags_AreNotSerializedIntoLaunchRequest()
    {
        var path = Path.Combine(Path.GetTempPath(), "kodo-startup-flag-test.cs");
        var parsed = LaunchRequestParser.Parse(["--safe-mode", "--reset-kodo", "--relaunch", path], Path.GetTempPath());

        Assert.True(parsed.Success);
        Assert.True(parsed.Options.SafeMode);
        Assert.True(parsed.Options.ResetKodo);
        Assert.True(parsed.Options.Relaunch);

        var payload = LaunchRequestSerializer.Serialize(parsed.Request!);

        Assert.DoesNotContain("safeMode", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("resetKodo", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("relaunch", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--safe-mode", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--reset-kodo", payload, StringComparison.OrdinalIgnoreCase);
        Assert.True(LaunchRequestSerializer.Deserialize(payload).Success);
    }

    [Fact]
    public void ParserOptions_PreserveWorkerAndRelaunch()
    {
        var parsed = LaunchRequestParser.Parse(["--relaunch", "--insight-worker"], Path.GetTempPath());

        Assert.True(parsed.Success);
        Assert.True(parsed.Options.Relaunch);
        Assert.True(parsed.Options.Worker);
        Assert.False(parsed.Options.SafeMode);
        Assert.False(parsed.Options.ResetKodo);
        Assert.Empty(parsed.Request!.FilePaths);
        Assert.Empty(parsed.Request.FolderPaths);
    }
}
