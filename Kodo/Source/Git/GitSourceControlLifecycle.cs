// Licensed under the GNU GPL-v3.0
using GitSourceControl;
using System;
using System.Collections.Generic;
using System.IO;

namespace Kodo;

public partial class MainWindow
{
    private GitSourceControlIntegration? _gitSourceControlIntegration;

    private void UpdateGitSourceControlLifecycle()
    {
        if (!IsGitSourceControlEnabled)
        {
            StopGitSourceControl();
            return;
        }

        if (_gitSourceControlIntegration is not null)
            return;

        var integration = new GitSourceControlIntegration();
        try
        {
            integration.OnLoad(this);
            _gitSourceControlIntegration = integration;
        }
        catch (Exception ex)
        {
            try { integration.OnUnload(); } catch { }
            KodoDiagnostics.LogDebug("Git Source Control failed to start", ex);
        }
    }

    private void StopGitSourceControl()
    {
        var integration = _gitSourceControlIntegration;
        _gitSourceControlIntegration = null;
        if (integration is null)
            return;

        try { integration.OnUnload(); }
        catch (Exception ex) { KodoDiagnostics.LogDebug("Git Source Control failed to stop cleanly", ex); }
    }

    internal bool RunGitInIntegratedTerminal(IReadOnlyList<string> arguments, string? workingDirectory)
    {
        var directory = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : ResolveTerminalWorkingDirectory();
        if (!CreateTerminalSession(workingDirectoryOverride: directory))
            return false;
        var session = ActiveTerminalSession;
        if (session is null) return false;
        var parts = new List<string>(arguments.Count + 1) { "git" };
        foreach (var argument in arguments)
            parts.Add(GitCommandLine.QuoteForShell(argument, session.ShellId));
        SendTextToTerminal(session, string.Join(' ', parts) + "\r");
        return true;
    }
}
