// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Infrastructure/Paths.h"
#include "Infrastructure/Shell.h"
#include "Files/Explorer.h"
#include "Files/ExplorerOps.h"
#include "Files/Files.h"
#include "Services/FileSearch.h"
#include "Services/Settings.h"
#include "mainwindow.h"

#include <slint.h>
#include <atomic>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <memory>
#include <string>
#include <system_error>
#include <thread>
#include <utility>
#include <vector>

void tabs_open_file(MainWindow& win, const std::filesystem::path& path, bool remember);
void explorer_new_file(MainWindow& win, const std::filesystem::path& dir);
void explorer_sync(MainWindow& win);
void tabs_retarget_path(MainWindow& win, const std::filesystem::path& old_path, const std::filesystem::path& new_path);
void tabs_close_under(MainWindow& win, const std::filesystem::path& path);
bool tabs_has_dirty_under(const std::filesystem::path& path);
void compiler_refresh(MainWindow& win);

namespace {

struct InlineEdit {
    bool active = false;
    std::filesystem::path target;
    std::string text;
};

struct FileClipboard {
    bool active = false;
    bool cut = false;
    std::filesystem::path path;
};

struct SearchState {
    bool active = false;
    std::filesystem::path scope;
    std::string scope_name;
    std::string query;
    std::vector<SearchResultItem> results;
    std::string count_text;
};

InlineEdit g_edit;
FileClipboard g_clipboard;
SearchState g_search;
std::atomic<int> g_search_generation{0};

void* window_owner(MainWindow& win)
{
#ifdef _WIN32
    return win.window().win32_hwnd();
#else
    (void)win;
    return nullptr;
#endif
}

std::string trim_text(const std::string& text)
{
    size_t start = 0;
    size_t end = text.size();
    while (start < end && (text[start] == ' ' || text[start] == '\t' || text[start] == '\r' || text[start] == '\n')) {
        ++start;
    }
    while (end > start && (text[end - 1] == ' ' || text[end - 1] == '\t' || text[end - 1] == '\r' || text[end - 1] == '\n')) {
        --end;
    }
    return text.substr(start, end - start);
}

std::string file_name_text(const std::filesystem::path& path)
{
    std::filesystem::path name = path.filename();
    if (name.empty()) {
        name = path;
    }
    return path_to_utf8(name);
}

std::string workspace_name_text(const std::filesystem::path& root)
{
    std::string name = path_to_utf8(root.filename());
    if (name.empty()) {
        name = path_to_utf8(root);
    }
    return name;
}

void search_sync(MainWindow& win)
{
    if (g_search.active) {
        const std::string scope_name = g_search.scope_name.empty() ? "folder" : g_search.scope_name;
        win.set_explorer_search_scope(slint::SharedString(scope_name.c_str()));
    } else {
        win.set_explorer_search_scope("");
    }
    win.set_explorer_search_active(g_search.active);
    win.set_explorer_search_query(slint::SharedString(g_search.query.c_str()));
    win.set_explorer_search_count(slint::SharedString(g_search.count_text.c_str()));

    auto model = std::make_shared<slint::VectorModel<SearchResultEntry>>();
    for (const SearchResultItem& item : g_search.results) {
        SearchResultEntry row;
        row.name = slint::SharedString(item.name.c_str());
        row.location = slint::SharedString(item.location.c_str());
        row.preview = slint::SharedString(item.preview.c_str());
        model->push_back(row);
    }
    win.set_explorer_search_results(model);
}

void search_open(MainWindow& win, const std::filesystem::path& scope)
{
    g_edit = InlineEdit{};
    ++g_search_generation;
    g_search = SearchState{};
    g_search.active = true;
    g_search.scope = scope;
    g_search.scope_name = workspace_name_text(scope);
    g_search.count_text = "Type to search in " + g_search.scope_name;
    explorer_sync(win);
    klog("explorer", "search opened in %s", path_to_utf8(scope).c_str());
}

void finish_edit(MainWindow& win, const std::string& input)
{
    if (!g_edit.active) {
        return;
    }
    const std::filesystem::path old_path = g_edit.target;
    const std::string old_name = file_name_text(old_path);
    const std::string name = trim_text(input);
    const bool is_root = explorer_same_path(old_path, explorer_root());
    g_edit.active = false;

    if (name.empty() || name == old_name) {
        explorer_sync(win);
        return;
    }
    if (!explorer_valid_name(name)) {
        win.set_status_message("Rename failed: invalid file name");
        explorer_sync(win);
        return;
    }

    const std::filesystem::path new_path = old_path.parent_path() / path_from_utf8(name);
    std::error_code ec;
    const bool case_only = explorer_norm_key(old_path) == explorer_norm_key(new_path);
    if (!case_only && std::filesystem::exists(new_path, ec)) {
        const std::string msg = "Rename failed: '" + name + "' already exists";
        win.set_status_message(slint::SharedString(msg.c_str()));
        explorer_sync(win);
        return;
    }

    bool was_expanded = false;
    if (!is_root) {
        for (const ExplorerEntry& entry : explorer_entries()) {
            if (explorer_same_path(entry.path, old_path)) {
                was_expanded = entry.expanded;
                break;
            }
        }
    }

    std::string error;
    if (!explorer_move_path(old_path, new_path, error)) {
        const std::string msg = "Rename failed: " + error;
        win.set_status_message(slint::SharedString(msg.c_str()));
        explorer_sync(win);
        klog("explorer", "rename failed for %s: %s", path_to_utf8(old_path).c_str(), error.c_str());
        return;
    }

    if (is_root) {
        ++g_search_generation;
        g_search = SearchState{};
        g_clipboard = FileClipboard{};
        explorer_open_root(new_path);
        app_settings().last_folder = path_to_utf8(new_path);
        settings_save();
        tabs_retarget_path(win, old_path, new_path);
        explorer_sync(win);
        compiler_refresh(win);
    } else {
        tabs_retarget_path(win, old_path, new_path);
        if (was_expanded) {
            explorer_expand_path(new_path);
        } else {
            explorer_refresh();
        }
        explorer_sync(win);
        compiler_refresh(win);
    }
    const std::string msg = "Renamed to " + name;
    win.set_status_message(slint::SharedString(msg.c_str()));
    klog("explorer", "renamed %s to %s", path_to_utf8(old_path).c_str(), path_to_utf8(new_path).c_str());
}

void explorer_new_folder(MainWindow& win, const std::filesystem::path& dir)
{
    if (!explorer_has_root() || dir.empty()) {
        return;
    }
    std::filesystem::path parent = dir;
    std::error_code ec;
    if (!std::filesystem::is_directory(parent, ec)) {
        parent = parent.parent_path();
    }
    if (parent.empty() || !std::filesystem::is_directory(parent, ec)) {
        win.set_status_message("Could not create a folder there");
        return;
    }
    const std::filesystem::path target = explorer_unique_child(parent, "New Folder", "");
    if (!std::filesystem::create_directory(target, ec)) {
        win.set_status_message("Could not create the new folder");
        klog("explorer", "could not create folder %s: %s", path_to_utf8(target).c_str(), ec.message().c_str());
        return;
    }
    ++g_search_generation;
    g_search = SearchState{};
    explorer_expand_path(parent);
    g_edit.active = true;
    g_edit.target = target;
    g_edit.text = file_name_text(target);
    explorer_sync(win);
    win.set_status_message("Type a folder name and press Enter");
    klog("explorer", "created folder %s", path_to_utf8(target).c_str());
}

void paste_into(MainWindow& win, const std::filesystem::path& dest_dir)
{
    if (!g_clipboard.active || dest_dir.empty()) {
        return;
    }
    const std::filesystem::path source = g_clipboard.path;
    const bool was_cut = g_clipboard.cut;
    std::error_code ec;
    if (!std::filesystem::exists(source, ec)) {
        g_clipboard = FileClipboard{};
        explorer_sync(win);
        win.set_status_message("Paste failed: the item no longer exists");
        return;
    }
    const bool source_is_dir = std::filesystem::is_directory(source, ec);
    if (was_cut && explorer_same_path(source.parent_path(), dest_dir)) {
        g_clipboard = FileClipboard{};
        explorer_sync(win);
        win.set_status_message("Item is already in this folder");
        return;
    }
    if (source_is_dir && explorer_path_within(dest_dir, source)) {
        win.set_status_message("Paste failed: cannot paste a folder inside itself");
        return;
    }

    bool source_expanded = false;
    if (source_is_dir) {
        for (const ExplorerEntry& entry : explorer_entries()) {
            if (explorer_same_path(entry.path, source)) {
                source_expanded = entry.expanded;
                break;
            }
        }
    }

    const std::string dest_base = source_is_dir ? file_name_text(source) : path_to_utf8(source.stem());
    const std::string dest_ext = source_is_dir ? std::string() : path_to_utf8(source.extension());
    const std::filesystem::path dest = explorer_unique_child(dest_dir, dest_base, dest_ext);
    std::string error;
    const bool ok = was_cut ? explorer_move_path(source, dest, error) : explorer_copy_path(source, dest, error);
    if (!ok) {
        const std::string msg = "Paste failed: " + error;
        win.set_status_message(slint::SharedString(msg.c_str()));
        klog("explorer", "paste failed for %s: %s", path_to_utf8(source).c_str(), error.c_str());
        return;
    }

    if (was_cut) {
        tabs_retarget_path(win, source, dest);
        g_clipboard = FileClipboard{};
    }
    if (source_is_dir && source_expanded) {
        explorer_expand_path(dest);
    } else {
        explorer_refresh();
    }
    explorer_sync(win);
    compiler_refresh(win);
    const std::string msg = (was_cut ? "Moved " : "Pasted ") + file_name_text(dest);
    win.set_status_message(slint::SharedString(msg.c_str()));
    klog("explorer", "%s %s to %s", was_cut ? "moved" : "copied", path_to_utf8(source).c_str(), path_to_utf8(dest).c_str());
}

void handle_action(MainWindow& win, const std::string& action, int index)
{
    if (!explorer_has_root()) {
        return;
    }
    const bool is_root = index < 0;
    std::filesystem::path target_path;
    bool is_dir = true;
    std::string target_name;
    if (is_root) {
        target_path = explorer_root();
        target_name = workspace_name_text(target_path);
    } else {
        const std::vector<ExplorerEntry> rows = explorer_entries();
        if (index < 0 || static_cast<size_t>(index) >= rows.size()) {
            return;
        }
        const ExplorerEntry entry = rows[static_cast<size_t>(index)];
        target_path = entry.path;
        is_dir = entry.is_directory;
        target_name = entry.name;
    }
    const std::filesystem::path target_dir = is_dir ? target_path : target_path.parent_path();

    if (action == "new-file") {
        explorer_new_file(win, target_dir);
        return;
    }
    if (action == "new-folder") {
        explorer_new_folder(win, target_dir);
        return;
    }
    if (action == "open") {
        if (is_dir) {
            if (!is_root && explorer_toggle_at(static_cast<size_t>(index))) {
                explorer_sync(win);
            }
        } else {
            tabs_open_file(win, target_path, true);
        }
        return;
    }
    if (action == "open-side") {
        if (!is_dir) {
            tabs_open_file(win, target_path, true);
        }
        return;
    }
    if (action == "reveal") {
        if (shell_reveal_path(window_owner(win), target_path, !is_dir)) {
            win.set_status_message("Revealed in File Explorer");
        } else {
            win.set_status_message("Could not open File Explorer");
        }
        return;
    }
    if (action == "search-folder") {
        search_open(win, target_dir);
        return;
    }
    if (action == "terminal") {
        if (shell_open_terminal(window_owner(win), target_dir)) {
            const std::string msg = "Opened terminal in " + file_name_text(target_dir);
            win.set_status_message(slint::SharedString(msg.c_str()));
            klog("explorer", "opened terminal in %s", path_to_utf8(target_dir).c_str());
        } else {
            win.set_status_message("Could not open a terminal");
        }
        return;
    }
    if (action == "rename") {
        ++g_search_generation;
        g_search = SearchState{};
        g_edit.active = true;
        g_edit.target = target_path;
        g_edit.text = target_name;
        explorer_sync(win);
        return;
    }
    if (action == "cut" || action == "copy") {
        g_clipboard.active = true;
        g_clipboard.cut = action == "cut";
        g_clipboard.path = target_path;
        explorer_sync(win);
        const std::string msg = (g_clipboard.cut ? "Cut " : "Copied ") + target_name;
        win.set_status_message(slint::SharedString(msg.c_str()));
        klog("explorer", "%s %s", g_clipboard.cut ? "cut" : "copied", path_to_utf8(target_path).c_str());
        return;
    }
    if (action == "paste") {
        paste_into(win, target_dir);
        return;
    }
    if (action == "copy-name") {
        if (shell_copy_text(window_owner(win), target_name)) {
            win.set_status_message("Copied name");
        } else {
            win.set_status_message("Could not copy the name");
        }
        return;
    }
    if (action == "copy-path") {
        if (shell_copy_text(window_owner(win), path_to_utf8(target_path))) {
            win.set_status_message("Copied path");
        } else {
            win.set_status_message("Could not copy the path");
        }
        return;
    }
    if (action == "copy-relative-path") {
        std::string relative_text;
        if (is_root) {
            relative_text = target_name;
        } else {
            const std::filesystem::path relative = target_path.lexically_relative(explorer_root());
            relative_text = path_to_utf8(relative);
            if (relative_text.empty()) {
                relative_text = ".";
            }
        }
        if (shell_copy_text(window_owner(win), relative_text)) {
            win.set_status_message("Copied relative path");
        } else {
            win.set_status_message("Could not copy the relative path");
        }
        return;
    }
    if (action == "duplicate") {
        if (is_root) {
            return;
        }
        const std::filesystem::path parent = target_path.parent_path();
        const std::string base = is_dir ? target_name : path_to_utf8(target_path.stem());
        const std::string ext = is_dir ? std::string() : path_to_utf8(target_path.extension());
        const std::filesystem::path dest = explorer_unique_child(parent, base, ext);
        std::string error;
        if (!explorer_copy_path(target_path, dest, error)) {
            const std::string msg = "Duplicate failed: " + error;
            win.set_status_message(slint::SharedString(msg.c_str()));
            klog("explorer", "duplicate failed for %s: %s", path_to_utf8(target_path).c_str(), error.c_str());
            return;
        }
        explorer_refresh();
        explorer_sync(win);
        compiler_refresh(win);
        const std::string msg = "Duplicated " + target_name;
        win.set_status_message(slint::SharedString(msg.c_str()));
        klog("explorer", "duplicated %s to %s", path_to_utf8(target_path).c_str(), path_to_utf8(dest).c_str());
        return;
    }
    if (action == "delete") {
        if (is_root) {
            return;
        }
        if (tabs_has_dirty_under(target_path)) {
            const std::string warning = "Open files under \"" + target_name + "\" have unsaved changes. Delete them and discard those changes?";
            if (!shell_confirm(window_owner(win), warning, "Delete")) {
                win.set_status_message("Delete cancelled");
                return;
            }
        }
        const std::string prompt = is_dir
            ? "Delete folder \"" + target_name + "\" and all of its contents?"
            : "Delete \"" + target_name + "\"?";
        if (!shell_confirm(window_owner(win), prompt, "Delete")) {
            win.set_status_message("Delete cancelled");
            return;
        }
        std::string error;
        if (!explorer_delete_path(target_path, error)) {
            const std::string msg = "Delete failed: " + error;
            win.set_status_message(slint::SharedString(msg.c_str()));
            klog("explorer", "delete failed for %s: %s", path_to_utf8(target_path).c_str(), error.c_str());
            return;
        }
        ++g_search_generation;
        if (g_edit.active && (explorer_same_path(g_edit.target, target_path) || explorer_path_within(g_edit.target, target_path))) {
            g_edit = InlineEdit{};
        }
        if (g_clipboard.active && (explorer_same_path(g_clipboard.path, target_path) || explorer_path_within(g_clipboard.path, target_path))) {
            g_clipboard = FileClipboard{};
        }
        if (g_search.active && (explorer_same_path(g_search.scope, target_path) || explorer_path_within(g_search.scope, target_path))) {
            g_search = SearchState{};
        }
        tabs_close_under(win, target_path);
        explorer_refresh();
        explorer_sync(win);
        compiler_refresh(win);
        const std::string msg = "Deleted " + target_name;
        win.set_status_message(slint::SharedString(msg.c_str()));
        klog("explorer", "deleted %s", path_to_utf8(target_path).c_str());
        return;
    }
}

}

void explorer_new_file(MainWindow& win, const std::filesystem::path& dir)
{
    if (!explorer_has_root() || dir.empty()) {
        return;
    }
    std::filesystem::path parent = dir;
    std::error_code ec;
    if (!std::filesystem::is_directory(parent, ec)) {
        parent = parent.parent_path();
    }
    if (parent.empty() || !std::filesystem::is_directory(parent, ec)) {
        win.set_status_message("Could not create a file there");
        return;
    }
    const std::filesystem::path target = explorer_unique_child(parent, "new-file", ".txt");
    std::ofstream out(target, std::ios::binary);
    if (!out) {
        win.set_status_message("Could not create the new file");
        klog("explorer", "could not create file %s", path_to_utf8(target).c_str());
        return;
    }
    out.close();
    win.set_show_settings(false);
    win.set_editor_page(true);
    ++g_search_generation;
    g_search = SearchState{};
    explorer_expand_path(parent);
    g_edit.active = true;
    g_edit.target = target;
    g_edit.text = file_name_text(target);
    explorer_sync(win);
    win.set_status_message("Type a file name and press Enter");
    klog("explorer", "created file %s", path_to_utf8(target).c_str());
}

void explorer_sync(MainWindow& win)
{
    const std::string current_path = std::string(win.get_current_path());
    const std::string active_path = current_path.empty() ? std::string() : explorer_norm_key(path_from_utf8(current_path));
    auto model = std::make_shared<slint::VectorModel<FileTreeEntry>>();
    for (const ExplorerEntry& entry : explorer_entries()) {
        FileTreeEntry row;
        row.name = slint::SharedString(entry.name.c_str());
        row.icon = slint::SharedString(entry.icon.c_str());
        row.icon_color = slint::Color::from_argb_encoded(0xFF000000u | entry.color);
        row.depth = entry.depth;
        row.is_folder = entry.is_directory;
        row.expanded = entry.expanded;
        row.active = !entry.is_directory && !active_path.empty() && explorer_norm_key(entry.path) == active_path;
        row.renaming = g_edit.active && explorer_same_path(entry.path, g_edit.target);
        row.rename_text = row.renaming ? slint::SharedString(g_edit.text.c_str()) : slint::SharedString("");
        model->push_back(row);
    }
    win.set_file_tree(model);

    const bool has_root = explorer_has_root();
    win.set_has_workspace(has_root);
    bool root_renaming = false;
    if (has_root) {
        const std::filesystem::path root = explorer_root();
        const std::string root_text = path_to_utf8(root);
        const std::string name = workspace_name_text(root);
        win.set_workspace_name(slint::SharedString(name.c_str()));
        win.set_workspace_path(slint::SharedString(root_text.c_str()));
        root_renaming = g_edit.active && explorer_same_path(root, g_edit.target);
    } else {
        win.set_workspace_name("");
        win.set_workspace_path("");
    }
    win.set_root_renaming(root_renaming);
    win.set_root_rename_text(root_renaming ? slint::SharedString(g_edit.text.c_str()) : slint::SharedString(""));
    win.set_can_paste(g_clipboard.active);
    search_sync(win);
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

    g_edit = InlineEdit{};
    g_clipboard = FileClipboard{};
    ++g_search_generation;
    g_search = SearchState{};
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
    g_edit = InlineEdit{};
    g_clipboard = FileClipboard{};
    ++g_search_generation;
    g_search = SearchState{};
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
        if (g_edit.active) {
            g_edit.active = false;
            explorer_sync(**handle);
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

    (*ui)->on_explorer_action([weak](const slint::SharedString& action, int index) {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        handle_action(**handle, std::string(action), index);
    });

    (*ui)->on_tree_rename_committed([weak](int index, const slint::SharedString& text) {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        const std::vector<ExplorerEntry> rows = explorer_entries();
        if (index < 0 || static_cast<size_t>(index) >= rows.size()) {
            return;
        }
        if (!g_edit.active || !explorer_same_path(rows[static_cast<size_t>(index)].path, g_edit.target)) {
            return;
        }
        finish_edit(**handle, std::string(text));
    });

    (*ui)->on_tree_rename_cancelled([weak](int index) {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        const std::vector<ExplorerEntry> rows = explorer_entries();
        if (index < 0 || static_cast<size_t>(index) >= rows.size()) {
            return;
        }
        if (!g_edit.active || !explorer_same_path(rows[static_cast<size_t>(index)].path, g_edit.target)) {
            return;
        }
        g_edit.active = false;
        explorer_sync(**handle);
    });

    (*ui)->on_root_rename_committed([weak](const slint::SharedString& text) {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        if (!g_edit.active || !explorer_same_path(g_edit.target, explorer_root())) {
            return;
        }
        finish_edit(**handle, std::string(text));
    });

    (*ui)->on_root_rename_cancelled([weak]() {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        if (!g_edit.active || !explorer_same_path(g_edit.target, explorer_root())) {
            return;
        }
        g_edit.active = false;
        explorer_sync(**handle);
    });

    (*ui)->on_explorer_search_changed([weak](const slint::SharedString& query) {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        g_search.query = std::string(query);
        g_search.results.clear();
        const std::string scope_name = g_search.scope_name.empty() ? "folder" : g_search.scope_name;
        if (g_search.query.empty()) {
            ++g_search_generation;
            g_search.count_text = "Type to search in " + scope_name;
            search_sync(**handle);
            return;
        }
        g_search.count_text = "Searching...";
        search_sync(**handle);
        const int generation = ++g_search_generation;
        slint::ComponentWeakHandle<MainWindow> weak_copy = weak;
        slint::Timer::single_shot(std::chrono::milliseconds(160), [weak_copy, generation]() {
            if (generation != g_search_generation.load()) {
                return;
            }
            auto ui = weak_copy.lock();
            if (!ui || !g_search.active) {
                return;
            }
            const std::filesystem::path scope = g_search.scope;
            const std::string needle = g_search.query;
            const std::string name = g_search.scope_name.empty() ? "folder" : g_search.scope_name;
            std::thread([weak_copy, generation, scope, needle, name]() {
                const SearchOutcome outcome = search_folder(scope, needle, name, [generation]() {
                    return generation != g_search_generation.load();
                });
                if (generation != g_search_generation.load()) {
                    return;
                }
                slint::invoke_from_event_loop([weak_copy, generation, outcome]() {
                    if (generation != g_search_generation.load()) {
                        return;
                    }
                    auto handle = weak_copy.lock();
                    if (!handle || !g_search.active) {
                        return;
                    }
                    g_search.results = outcome.results;
                    g_search.count_text = outcome.count_text;
                    search_sync(**handle);
                });
            }).detach();
        });
    });

    (*ui)->on_explorer_search_close([weak]() {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        ++g_search_generation;
        g_search = SearchState{};
        explorer_sync(**handle);
    });

    (*ui)->on_explorer_search_result_clicked([weak](int index) {
        auto handle = weak.lock();
        if (!handle) {
            return;
        }
        if (index < 0 || static_cast<size_t>(index) >= g_search.results.size()) {
            return;
        }
        const SearchResultItem item = g_search.results[static_cast<size_t>(index)];
        tabs_open_file(**handle, item.path, true);
        (*handle)->set_editor_goto_offset(-1);
        (*handle)->set_editor_goto_offset(item.line_offset);
    });
}
