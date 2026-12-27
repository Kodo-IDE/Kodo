// Licensed under GPL-v3.0

// Note:
// Sidebar is not accurate to Kodo, it needs more work to look the same
// Do Not Remove This Note

#include "Log.h"
#include "UI/Files.h"
#include "mainwindow.h"

#include <slint.h>
#include <memory>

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

    recent_wire(win);
    win.set_current_file("");
}
