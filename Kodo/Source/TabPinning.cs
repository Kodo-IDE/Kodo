// Licensed under the GNU GPL-v3.0
using Avalonia.Interactivity;
using Kodo.Models;
using System;
using System.Collections.ObjectModel;
using System.Linq;

namespace Kodo;

public partial class MainWindow
{
    private void TogglePinEditorTabMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<EditorTab>(sender) is not { } tab) return;
        RecordPassiveAction("cmd.toggle-pin-active-tab");
        SetEditorTabPinned(tab, !tab.IsPinned);
    }

    private void TogglePinTerminalSessionMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (TryGetTaggedData<TerminalSession>(sender) is not { } session) return;
        RecordPassiveAction("cmd.toggle-pin-terminal-session");
        SetTerminalSessionPinned(session, !session.IsPinned);
    }

    private void SetEditorTabPinned(EditorTab tab, bool pinned)
    {
        if (tab.IsPinned == pinned) return;
        tab.IsPinned = pinned;
        MoveEditorTabToPinSection(OpenTabs, tab);
        MoveEditorTabToPinSection(_editorPane.Tabs, tab);
        MoveEditorTabToPinSection(_secondaryEditorPane.Tabs, tab);
        SaveSettings();
    }

    private void SetTerminalSessionPinned(TerminalSession session, bool pinned)
    {
        if (session.IsPinned == pinned) return;
        session.IsPinned = pinned;
        var from = TerminalSessions.IndexOf(session);
        if (from < 0) return;
        var index = session.IsPinned
            ? TerminalSessions.Count(candidate => candidate.IsPinned) - 1
            : TerminalSessions.Count(candidate => candidate.IsPinned);
        if (index != from)
            TerminalSessions.Move(from, Math.Clamp(index, 0, TerminalSessions.Count - 1));
    }

    private static void MoveEditorTabToPinSection(ObservableCollection<EditorTab> tabs, EditorTab tab)
    {
        var from = tabs.IndexOf(tab);
        if (from < 0) return;
        var index = tab.IsPinned
            ? tabs.Count(candidate => candidate.IsPinned) - 1
            : tabs.Count(candidate => candidate.IsPinned);
        if (index != from)
            tabs.Move(from, Math.Clamp(index, 0, tabs.Count - 1));
    }
}
