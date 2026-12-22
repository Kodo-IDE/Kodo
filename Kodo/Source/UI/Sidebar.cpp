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
};

const RecentItem kRecentItems[] = {
    { "Kodo", "Folder", "34m ago", true },
    { "SKILL", ".md file", "2d ago", false },
    { "SE-Changelog", ".md file", "3d ago", false },
    { "Kodo", ".csproj file", "17d ago", false },
    { "README", ".md file", "25d ago", false },
    { "Northstar", "Folder", "Nov 15", true },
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
    for (const RecentItem& item : kRecentItems) {
        RecentEntry row;
        row.name = item.name;
        row.kind = item.kind;
        row.when = item.when;
        row.is_folder = item.folder;
        recent->push_back(row);
    }

    win.set_recent(recent);
    klog("sidebar", "loading %d recent entries", (int)recent->row_count());
    win.set_current_file("");
}
