// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Files/Explorer.h"
#include "Files/Files.h"
#include "Services/Settings.h"
#include "mainwindow.h"

#include <slint.h>
#include <cctype>
#include <memory>
#include <string>
#include <vector>

void tabs_open_file(MainWindow& win, const std::filesystem::path& path, bool remember);
void compiler_refresh(MainWindow& win);

namespace {

std::string lower_text(const std::string& text)
{
    std::string out = text;
    for (char& c : out) {
        c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    }
    return out;
}

}

void explorer_sync(MainWindow& win)
{
    const std::string active_path = lower_text(std::string(win.get_current_path()));
    auto model = std::make_shared<slint::VectorModel<FileTreeEntry>>();
    for (const ExplorerEntry& entry : explorer_entries()) {
        FileTreeEntry row;
        row.name = slint::SharedString(entry.name.c_str());
        row.icon = slint::SharedString(entry.icon.c_str());
        row.icon_color = slint::Color::from_argb_encoded(0xFF000000u | entry.color);
        row.depth = entry.depth;
        row.is_folder = entry.is_directory;
        row.expanded = entry.expanded;
        row.active = !entry.is_directory && !active_path.empty() && lower_text(path_to_utf8(entry.path)) == active_path;
        model->push_back(row);
    }
    win.set_file_tree(model);

    const bool has_root = explorer_has_root();
    win.set_has_workspace(has_root);
    if (has_root) {
        const std::filesystem::path root = explorer_root();
        std::string root_text = path_to_utf8(root);
        std::string name = path_to_utf8(root.filename());
        if (name.empty()) {
            name = root_text;
        }
        win.set_workspace_name(slint::SharedString(name.c_str()));
        win.set_workspace_path(slint::SharedString(root_text.c_str()));
    } else {
        win.set_workspace_name("");
        win.set_workspace_path("");
    }
}

void workspace_open(MainWindow& win, const std::filesystem::path& folder, bool remember)
{
    std::error_code ec;
    const std::string folder_text = path_to_utf8(folder);
    if (folder.empty() || !std::filesystem::is_directory(folder, ec)) {
        win.set_status_message("Could not open that folder");
        klog("explorer", "could not open folder %s: missing or not a folder", folder_text.c_str());
        return;
    }

    explorer_open_root(folder);
    if (remember) {
        app_settings().last_folder = folder_text;
        recent_add(win, folder);
        settings_save();
    }
    win.set_show_settings(false);
    win.set_editor_page(true);
    explorer_sync(win);
    compiler_refresh(win);

    std::string name = path_to_utf8(folder.filename());
    if (name.empty()) {
        name = folder_text;
    }
    std::string msg = "Opened folder " + name;
    win.set_status_message(msg.c_str());
    klog("explorer", "opened folder %s", folder_text.c_str());
}

void workspace_close(MainWindow& win)
{
    if (!explorer_has_root()) {
        return;
    }
    explorer_close_root();
    app_settings().last_folder.clear();
    settings_save();
    explorer_sync(win);
    compiler_refresh(win);
    if (!win.get_tabs() || win.get_tabs()->row_count() == 0) {
        win.set_editor_page(false);
    }
    win.set_status_message("Closed folder");
    klog("explorer", "closed folder");
}

void explorer_wire(const slint::ComponentWeakHandle<MainWindow>& weak)
{
    auto ui = weak.lock();
    if (!ui) {
        return;
    }

    (*ui)->on_tree_clicked([weak](int index) {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        if (index < 0) {
            return;
        }
        const std::vector<ExplorerEntry> rows = explorer_entries();
        if (static_cast<size_t>(index) >= rows.size()) {
            return;
        }
        const ExplorerEntry entry = rows[static_cast<size_t>(index)];
        if (entry.is_directory) {
            if (explorer_toggle_at(static_cast<size_t>(index))) {
                explorer_sync(**handle);
            }
            return;
        }
        tabs_open_file(**handle, entry.path, true);
    });
}
