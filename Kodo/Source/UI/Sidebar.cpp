// Licensed under GPL-v3.0

#include "Log.h"
#include "mainwindow.h"

#include <slint.h>
#include <memory>

namespace {

struct RecentItem {
    const char* name;
    const char* kind;
    const char* when;
    bool folder;
    bool pinned;
};

const RecentItem kRecentItems[] = {
    { "Kodo", "Folder", "2h ago", true, true },
    { "Kodo-Development", "Folder", "4h ago", true, true },
    { "Kodo-IDE", "Folder", "5h ago", true, true },
    { "kodo-ide.github.io", "Folder", "9d ago", true, true },
    { "ANNOUNCEMENTS", ".md file", "Just now", false, false },
    { "CHANGELOG1", ".md file", "2h ago", false, false },
};

}

void sidebar_wire(MainWindow& win)
{
    auto files = std::make_shared<slint::VectorModel<slint::SharedString>>();
    files->push_back("main.cpp");
    files->push_back("mainwindow.slint");
    files->push_back("sidebar.slint");
    files->push_back("editorview.slint");
    files->push_back("statusbar.slint");
    files->push_back("README.md");

    klog("sidebar", "loading %d placeholder files", (int)files->row_count());
    win.set_files(files);
    win.set_selected_index(0);

    auto recent = std::make_shared<slint::VectorModel<RecentEntry>>();
    auto pinned = std::make_shared<slint::VectorModel<PinnedEntry>>();
    for (int i = 0; i < (int)(sizeof(kRecentItems) / sizeof(kRecentItems[0])); ++i) {
        const RecentItem& item = kRecentItems[i];
        RecentEntry row;
        row.name = item.name;
        row.kind = item.kind;
        row.when = item.when;
        row.is_folder = item.folder;
        row.pinned = item.pinned;
        recent->push_back(row);

        if (item.pinned) {
            PinnedEntry chip;
            chip.name = item.name;
            chip.index = i;
            pinned->push_back(chip);
        }
    }

    win.set_recent(recent);
    win.set_pinned(pinned);
    klog("sidebar", "loading %d recent entries, %d pinned", (int)recent->row_count(), (int)pinned->row_count());
    win.set_current_file("");
}
