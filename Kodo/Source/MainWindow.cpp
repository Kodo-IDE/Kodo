// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Infrastructure/Paths.h"
#include "Files/Explorer.h"
#include "Files/Files.h"
#include "Services/Settings.h"
#include "Services/Welcome.h"
#include "mainwindow.h"

#include <slint.h>
#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cmath>
#include <filesystem>
#include <fstream>
#include <memory>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shellapi.h>
#include <dwmapi.h>
#endif

void sidebar_wire(MainWindow& win);
void editor_wire(MainWindow& win);
void status_wire(MainWindow& win);
void home_wire(const slint::ComponentWeakHandle<MainWindow>& weak);
void home_refresh(const slint::ComponentWeakHandle<MainWindow>& weak);
void settings_wire(const slint::ComponentWeakHandle<MainWindow>& weak);
void explorer_wire(const slint::ComponentWeakHandle<MainWindow>& weak);
void explorer_sync(MainWindow& win);
void explorer_new_file(MainWindow& win, const std::filesystem::path& dir);
void workspace_open(MainWindow& win, const std::filesystem::path& folder, bool remember);
void workspace_close(MainWindow& win);
void compiler_wire(const slint::ComponentWeakHandle<MainWindow>& weak);
void compiler_refresh(MainWindow& win);
void compiler_run(const slint::ComponentWeakHandle<MainWindow>& weak, bool build);

static std::filesystem::path app_dir()
{
#ifdef _WIN32
    wchar_t buffer[MAX_PATH];
    DWORD len = GetModuleFileNameW(nullptr, buffer, MAX_PATH);
    return std::filesystem::path(std::wstring(buffer, len)).parent_path();
#else
    return std::filesystem::current_path();
#endif
}

static void load_fonts(MainWindow& win)
{
    const char* files[] = { "Inter-Regular.ttf", "Inter-Medium.ttf", "Inter-SemiBold.ttf", "Inter-Bold.ttf" };
    std::filesystem::path dir = app_dir() / "Assets" / "Fonts";

    for (const char* name : files) {
        std::filesystem::path path = dir / name;
        std::u8string u8 = path.u8string();
        std::string utf8(reinterpret_cast<const char*>(u8.data()), u8.size());

        auto error = win.window().window_handle().register_font_from_path(slint::SharedString(utf8));
        if (error.has_value()) {
            klog("fonts", "could not load %s: %s", name, std::string(*error).c_str());
        } else {
            klog("fonts", "loaded %s", name);
        }
    }
}

static std::string display_name(const std::filesystem::path& path)
{
    std::filesystem::path name = path.filename();
    if (name.empty()) {
        name = path;
    }
    return path_to_utf8(name);
}

static std::string lower_text(const std::string& text)
{
    std::string out = text;
    for (char& c : out) {
        c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    }
    return out;
}

static std::string path_key(const std::filesystem::path& path)
{
    std::string key = path_to_utf8(path.lexically_normal());
#ifdef _WIN32
    key = lower_text(key);
    for (char& c : key) {
        if (c == '\\') {
            c = '/';
        }
    }
#endif
    while (key.size() > 1 && key.back() == '/') {
        key.pop_back();
    }
    return key;
}

static bool same_path(const std::filesystem::path& a, const std::filesystem::path& b)
{
    if (a.empty() || b.empty()) {
        return false;
    }
    return path_key(a) == path_key(b);
}

enum class TabKind { Text, Image, Unsupported };

struct OpenTab {
    TabKind kind = TabKind::Text;
    slint::Image image;
    float zoom = 1.0f;
    std::string notice;
    std::filesystem::path path;
    std::string name;
    std::string text;
    std::string saved_text;
    std::string line_ending = "LF";
};

struct TabsState {
    std::vector<OpenTab> tabs;
    int active = -1;
    int next_untitled = 1;
};

static TabsState g_tabs_state;
static std::atomic<int> g_autosave_generation{0};

static OpenTab* active_tab()
{
    if (g_tabs_state.active < 0 || g_tabs_state.active >= static_cast<int>(g_tabs_state.tabs.size())) {
        return nullptr;
    }
    return &g_tabs_state.tabs[static_cast<size_t>(g_tabs_state.active)];
}

static bool tab_dirty(const OpenTab& tab)
{
    return tab.text != tab.saved_text;
}

static void push_tabs(MainWindow& win)
{
    auto model = std::make_shared<slint::VectorModel<TabEntry>>();
    for (const OpenTab& tab : g_tabs_state.tabs) {
        TabEntry row;
        row.name = slint::SharedString(tab.name.c_str());
        std::string icon = "TXT";
        if (!tab.path.empty()) {
            icon = file_tab_icon(tab.path);
        }
        row.icon = slint::SharedString(icon.c_str());
        row.dirty = tab_dirty(tab);
        model->push_back(row);
    }
    win.set_tabs(model);
    win.set_active_tab(g_tabs_state.active);
}

static void persist_tabs()
{
    AppSettings& s = app_settings();
    s.open_tabs.clear();
    for (const OpenTab& tab : g_tabs_state.tabs) {
        if (!tab.path.empty()) {
            s.open_tabs.push_back(path_to_utf8(tab.path));
        }
    }
    if (OpenTab* tab = active_tab()) {
        s.last_file = tab->path.empty() ? std::string() : path_to_utf8(tab->path);
    } else {
        s.last_file.clear();
    }
}

static bool read_text_file(const std::filesystem::path& path, std::string& text, std::string& error)
{
    std::error_code ec;
    if (path.empty() || !std::filesystem::exists(path, ec) || std::filesystem::is_directory(path, ec)) {
        error = "Could not open " + (path.empty() ? std::string("file") : display_name(path));
        return false;
    }

    const std::uintmax_t max_size = (std::uintmax_t)2 * 1024 * 1024;
    std::uintmax_t size = std::filesystem::file_size(path, ec);
    if (ec) {
        error = "Could not read the file size";
        return false;
    }
    if (size > max_size) {
        error = "File is too large to open (max 2 MB)";
        return false;
    }

    std::ifstream in(path, std::ios::binary);
    text.assign(static_cast<std::size_t>(size), '\0');
    if (in) {
        in.read(text.data(), static_cast<std::streamsize>(text.size()));
        text.resize(static_cast<std::size_t>(in.gcount()));
    }
    if (!in && !in.eof()) {
        error = "Could not read the file";
        return false;
    }
    if (text.starts_with("\xEF\xBB\xBF")) {
        text.erase(0, 3);
    }
    return true;
}

static bool load_tab_content(const std::filesystem::path& path, OpenTab& tab, std::string& error)
{
    std::error_code ec;
    const bool is_file = std::filesystem::is_regular_file(path, ec);
    tab.kind = TabKind::Text;
    tab.image = slint::Image();
    tab.notice.clear();
    tab.text.clear();

    if (is_file && is_image_file(path)) {
        tab.image = slint::Image::load_from_path(slint::SharedString(path_to_utf8(path).c_str()));
        if (tab.image.size().width > 0) {
            tab.kind = TabKind::Image;
        } else {
            tab.kind = TabKind::Unsupported;
            tab.notice = "The image is damaged or its format cannot be displayed.";
        }
    } else if (is_file && is_binary_file(path)) {
        tab.kind = TabKind::Unsupported;
        tab.notice = "The file appears to be binary and cannot be displayed as text.";
    } else if (is_file && has_wide_text_bom(path)) {
        tab.kind = TabKind::Unsupported;
        tab.notice = "UTF-16 and UTF-32 files are not supported yet.";
    } else if (!read_text_file(path, tab.text, error)) {
        return false;
    } else if (tab.text.find('\0') != std::string::npos) {
        tab.kind = TabKind::Unsupported;
        tab.notice = "The file appears to be binary and cannot be displayed as text.";
        tab.text.clear();
    }

    tab.saved_text = tab.text;
    tab.line_ending = detect_line_ending(tab.text);
    return true;
}

static void update_dirty(MainWindow& win)
{
    OpenTab* tab = active_tab();
    win.set_dirty(tab != nullptr && tab_dirty(*tab));
}

static void update_line_numbers(MainWindow& win, int lines)
{
    static int shown_lines = 0;
    if (lines == shown_lines) {
        return;
    }
    shown_lines = lines;

    std::string numbers;
    numbers.reserve(static_cast<std::size_t>(lines) * 7);
    for (int line = 1; line <= lines; ++line) {
        if (line > 1) {
            numbers += '\n';
        }
        numbers += std::to_string(line);
    }
    win.set_line_numbers(numbers.c_str());
}

static void update_editor_stats(MainWindow& win, const std::string& text)
{
    FileStats stats = compute_file_stats(text);
    win.set_line_stat_text((std::to_string(stats.lines) + " lines •").c_str());
    win.set_char_stat_text((std::to_string(stats.chars) + " chars").c_str());
    win.set_word_count_text((std::to_string(stats.words) + " words").c_str());
    update_line_numbers(win, static_cast<int>(stats.lines));
}

static void apply_active_tab(MainWindow& win)
{
    OpenTab* tab = active_tab();
    win.set_view_kind(tab ? static_cast<int>(tab->kind) : 0);
    win.set_preview_image(tab ? tab->image : slint::Image());
    win.set_image_zoom(tab ? tab->zoom : 1.0f);
    win.set_view_notice(tab ? slint::SharedString(tab->notice.c_str()) : slint::SharedString());
    if (!tab) {
        win.set_current_file("");
        win.set_current_path("");
        win.set_breadcrumb("");
        win.set_tab_icon("TXT");
        win.set_file_kind("");
        win.set_encoding_text("UTF-8");
        win.set_line_ending_text("LF");
        win.set_indentation_text("Spaces: 4");
        win.set_show_word_count(false);
        win.set_dirty(false);
        win.set_caret_text("Ln 1, Col 1");
        win.set_editor_text("");
        win.set_sticky_text("");
        update_editor_stats(win, "");
        return;
    }

    win.set_current_file(slint::SharedString(tab->name.c_str()));
    if (tab->path.empty()) {
        win.set_current_path("");
        win.set_breadcrumb(slint::SharedString(tab->name.c_str()));
        win.set_tab_icon("TXT");
        win.set_file_kind("Plain Text");
        win.set_show_word_count(true);
        win.set_indentation_text("Spaces: 4");
    } else {
        const std::string utf8_path = path_to_utf8(tab->path);
        win.set_current_path(slint::SharedString(utf8_path.c_str()));
        win.set_breadcrumb(slint::SharedString(file_breadcrumb(tab->path).c_str()));
        win.set_tab_icon(slint::SharedString(file_tab_icon(tab->path).c_str()));
        win.set_file_kind(slint::SharedString(file_kind_label(tab->path).c_str()));
        win.set_show_word_count(is_plain_text_file(tab->path));
        std::string indentation = detect_indentation(tab->text);
        win.set_indentation_text(slint::SharedString(indentation.c_str()));
        if (app_settings().auto_detect_indentation) {
            bool use_spaces = !indentation.starts_with("Tab");
            int size = 4;
            if (indentation.find("2") != std::string::npos) size = 2;
            else if (indentation.find("8") != std::string::npos) size = 8;
            win.set_editor_use_spaces(use_spaces);
            win.set_editor_tab_text(use_spaces ? slint::SharedString(std::string(static_cast<size_t>(size), ' ').c_str()) : slint::SharedString("\t"));
        }
    }
    win.set_encoding_text("UTF-8");
    win.set_line_ending_text(slint::SharedString(tab->line_ending.c_str()));
    win.set_caret_text("Ln 1, Col 1");
    win.set_editor_text(slint::SharedString(tab->text.c_str()));
    win.set_sticky_text("");
    win.set_dirty(tab_dirty(*tab));
    update_editor_stats(win, tab->text);
    if (tab->kind != TabKind::Text) {
        win.set_file_kind(tab->kind == TabKind::Image ? "Image" : "Binary");
        win.set_show_word_count(false);
        win.set_encoding_text("");
        win.set_line_ending_text("");
        win.set_indentation_text("");
        win.set_caret_text("");
        win.set_line_stat_text("");
        win.set_char_stat_text("");
    }
}

static bool pick_save_path(const slint::ComponentWeakHandle<MainWindow>& weak, const std::string& suggested_name, std::filesystem::path& output)
{
    void* owner = nullptr;
    if (auto ui = weak.lock()) {
#ifdef _WIN32
        owner = (*ui)->window().win32_hwnd();
#else
        (void)owner;
#endif
    }
    output = pick_file_to_save(owner, suggested_name);
    return !output.empty();
}

static bool save_tab(const slint::ComponentWeakHandle<MainWindow>& weak, int index)
{
    auto ui = weak.lock();
    if (!ui) {
        return false;
    }
    if (index < 0 || index >= static_cast<int>(g_tabs_state.tabs.size())) {
        return false;
    }
    OpenTab& tab = g_tabs_state.tabs[static_cast<size_t>(index)];

    if (tab.kind != TabKind::Text) {
        (*ui)->set_status_message("Nothing to save");
        return true;
    }

    const bool was_untitled = tab.path.empty();
    if (was_untitled) {
        std::filesystem::path picked;
        if (!pick_save_path(weak, tab.name, picked)) {
            (*ui)->set_status_message("Save cancelled");
            klog("files", "save cancelled for untitled tab");
            return false;
        }
        tab.path = picked;
        tab.name = display_name(picked);
        if (!explorer_has_root()) {
            recent_add(**ui, picked);
        }
    }

    if (!write_text_file(tab.path, tab.text)) {
        std::string msg = "Could not save " + tab.name;
        (*ui)->set_status_message(slint::SharedString(msg.c_str()));
        klog("files", "could not save %s", path_to_utf8(tab.path).c_str());
        return false;
    }

    tab.saved_text = tab.text;
    persist_tabs();
    settings_save();
    push_tabs(**ui);
    if (was_untitled) {
        explorer_refresh();
    }
    if (index == g_tabs_state.active) {
        if (was_untitled) {
            apply_active_tab(**ui);
        } else {
            update_dirty(**ui);
        }
        explorer_sync(**ui);
        compiler_refresh(**ui);
    }
    std::string msg = "Saved " + tab.name;
    (*ui)->set_status_message(slint::SharedString(msg.c_str()));
    klog("files", "saved %s", path_to_utf8(tab.path).c_str());
    return true;
}

static bool confirm_close_tab(const slint::ComponentWeakHandle<MainWindow>& weak, int index)
{
    if (index < 0 || index >= static_cast<int>(g_tabs_state.tabs.size())) {
        return false;
    }
    OpenTab& tab = g_tabs_state.tabs[static_cast<size_t>(index)];
    if (!tab_dirty(tab)) {
        return true;
    }
    if (!app_settings().confirm_close) {
        return true;
    }
    auto ui = weak.lock();
    if (!ui) {
        return false;
    }
#ifdef _WIN32
    std::string prompt = "\"" + tab.name + "\" has unsaved changes. Save before closing?";
    std::wstring wide(prompt.begin(), prompt.end());
    int answer = MessageBoxW((*ui)->window().win32_hwnd(),
                             wide.c_str(),
                             L"Kodo", MB_YESNOCANCEL | MB_ICONWARNING);
    if (answer == IDCANCEL) {
        return false;
    }
    if (answer == IDYES) {
        return save_tab(weak, index);
    }
    return true;
#else
    (*ui)->set_status_message("This tab has unsaved changes");
    return false;
#endif
}

static void close_tab(const slint::ComponentWeakHandle<MainWindow>& weak, int index)
{
    auto ui = weak.lock();
    if (!ui) {
        return;
    }
    if (index < 0 || index >= static_cast<int>(g_tabs_state.tabs.size())) {
        return;
    }
    if (!confirm_close_tab(weak, index)) {
        return;
    }
    const std::string name = g_tabs_state.tabs[static_cast<size_t>(index)].name;
    g_tabs_state.tabs.erase(g_tabs_state.tabs.begin() + index);
    if (g_tabs_state.active == index) {
        g_tabs_state.active = std::min(index, static_cast<int>(g_tabs_state.tabs.size()) - 1);
    } else if (g_tabs_state.active > index) {
        --g_tabs_state.active;
    }
    persist_tabs();
    settings_save();
    push_tabs(**ui);
    apply_active_tab(**ui);
    if (g_tabs_state.tabs.empty() && !explorer_has_root()) {
        (*ui)->set_editor_page(false);
    }
    explorer_sync(**ui);
    compiler_refresh(**ui);
    std::string msg = g_tabs_state.tabs.empty() ? "Welcome to Kodo!" : "Closed " + name;
    (*ui)->set_status_message(slint::SharedString(msg.c_str()));
    klog("files", "closed tab %s (%d left)", name.c_str(), static_cast<int>(g_tabs_state.tabs.size()));
}

static void activate_tab(MainWindow& win, int index)
{
    if (index < 0 || index >= static_cast<int>(g_tabs_state.tabs.size())) {
        return;
    }
    g_tabs_state.active = index;
    win.set_editor_page(true);
    win.set_show_settings(false);
    persist_tabs();
    settings_save();
    push_tabs(win);
    apply_active_tab(win);
    explorer_sync(win);
    compiler_refresh(win);
    OpenTab& tab = g_tabs_state.tabs[static_cast<size_t>(index)];
    std::string msg = "Switched to " + tab.name;
    win.set_status_message(slint::SharedString(msg.c_str()));
}

static void open_untitled(MainWindow& win, const std::string& preferred_name = "")
{
    OpenTab tab;
    tab.name = preferred_name.empty() ? "untitled-" + std::to_string(g_tabs_state.next_untitled++) + ".txt" : preferred_name;
    tab.text = "";
    tab.saved_text = "";
    tab.line_ending = "LF";
    g_tabs_state.tabs.push_back(tab);
    g_tabs_state.active = static_cast<int>(g_tabs_state.tabs.size()) - 1;
    win.set_editor_page(true);
    win.set_show_settings(false);
    persist_tabs();
    push_tabs(win);
    apply_active_tab(win);
    explorer_sync(win);
    compiler_refresh(win);
    std::string msg = "New file " + g_tabs_state.tabs.back().name;
    win.set_status_message(slint::SharedString(msg.c_str()));
    klog("files", "created untitled tab %s", g_tabs_state.tabs.back().name.c_str());
}

static bool open_path(MainWindow& win, const std::filesystem::path& path, bool remember)
{
    const std::string utf8_path = path_to_utf8(path);
    OpenTab loaded;
    std::string error;
    if (!load_tab_content(path, loaded, error)) {
        win.set_status_message(slint::SharedString(error.c_str()));
        klog("files", "could not open %s: %s", utf8_path.c_str(), error.c_str());
        return false;
    }

    int existing = -1;
    for (int i = 0; i < static_cast<int>(g_tabs_state.tabs.size()); ++i) {
        if (same_path(g_tabs_state.tabs[static_cast<size_t>(i)].path, path)) {
            existing = i;
            break;
        }
    }

    if (existing >= 0) {
        OpenTab& tab = g_tabs_state.tabs[static_cast<size_t>(existing)];
        if (!tab_dirty(tab)) {
            loaded.path = tab.path;
            loaded.name = tab.name;
            loaded.zoom = tab.zoom;
            tab = std::move(loaded);
        }
        g_tabs_state.active = existing;
    } else {
        loaded.path = path;
        loaded.name = display_name(path);
        g_tabs_state.tabs.push_back(std::move(loaded));
        g_tabs_state.active = static_cast<int>(g_tabs_state.tabs.size()) - 1;
    }

    win.set_editor_page(true);
    win.set_show_settings(false);
    persist_tabs();
    push_tabs(win);
    apply_active_tab(win);
    explorer_sync(win);
    compiler_refresh(win);

    std::string name = display_name(path);
    std::string msg = "Opened " + name;
    win.set_status_message(slint::SharedString(msg.c_str()));
    if (remember && !explorer_has_root()) {
        recent_add(win, path);
        settings_save();
    }
    const unsigned long long opened_size = active_tab() ? static_cast<unsigned long long>(active_tab()->text.size()) : 0;
    klog("files", "opened %s (%llu bytes)", utf8_path.c_str(), opened_size);
    return true;
}

void tabs_open_file(MainWindow& win, const std::filesystem::path& path, bool remember)
{
    open_path(win, path, remember);
}

void tabs_retarget_path(MainWindow& win, const std::filesystem::path& old_path, const std::filesystem::path& new_path)
{
    if (old_path.empty() || new_path.empty()) {
        return;
    }
    const std::filesystem::path old_normal = old_path.lexically_normal();
    const std::filesystem::path new_normal = new_path.lexically_normal();
    const std::string old_key = path_key(old_normal);
    bool changed = false;

    for (OpenTab& tab : g_tabs_state.tabs) {
        if (tab.path.empty()) {
            continue;
        }
        const std::filesystem::path tab_normal = tab.path.lexically_normal();
        const std::string key = path_key(tab_normal);
        if (key == old_key) {
            tab.path = new_normal;
            tab.name = display_name(new_normal);
            changed = true;
            continue;
        }
        if (key.size() > old_key.size() && key.starts_with(old_key)) {
            const char sep = key[old_key.size()];
            if (sep != '/' && sep != '\\') {
                continue;
            }
            const std::filesystem::path relative = tab_normal.lexically_relative(old_normal);
            if (relative.empty()) {
                continue;
            }
            bool invalid = false;
            for (const auto& part : relative) {
                if (part == "..") {
                    invalid = true;
                    break;
                }
            }
            if (invalid) {
                continue;
            }
            tab.path = (new_normal / relative).lexically_normal();
            tab.name = display_name(tab.path);
            changed = true;
        }
    }

    if (changed) {
        for (OpenTab& tab : g_tabs_state.tabs) {
            if (tab.path.empty() || tab_dirty(tab) || (tab.kind == TabKind::Image) == is_image_file(tab.path)) {
                continue;
            }
            OpenTab fresh;
            std::string error;
            if (load_tab_content(tab.path, fresh, error)) {
                fresh.path = tab.path;
                fresh.name = tab.name;
                tab = std::move(fresh);
            }
        }
        persist_tabs();
        settings_save();
        push_tabs(win);
        apply_active_tab(win);
        explorer_sync(win);
        compiler_refresh(win);
    }
}

static bool path_key_is_same_or_under(const std::string& key, const std::string& target_key)
{
    if (key == target_key) {
        return true;
    }
    if (key.size() > target_key.size() && key.starts_with(target_key)) {
        const char sep = key[target_key.size()];
        if (sep == '/' || sep == '\\') {
            return true;
        }
    }
    return false;
}

bool tabs_has_dirty_under(const std::filesystem::path& path)
{
    if (path.empty()) {
        return false;
    }
    const std::string target_key = path_key(path.lexically_normal());
    for (const OpenTab& tab : g_tabs_state.tabs) {
        if (tab.path.empty() || !tab_dirty(tab)) {
            continue;
        }
        if (path_key_is_same_or_under(path_key(tab.path.lexically_normal()), target_key)) {
            return true;
        }
    }
    return false;
}

void tabs_close_under(MainWindow& win, const std::filesystem::path& path)
{
    if (path.empty()) {
        return;
    }
    const std::filesystem::path target = path.lexically_normal();
    const std::string target_key = path_key(target);
    std::vector<OpenTab> kept;
    int active_index = -1;
    bool changed = false;
    for (int i = 0; i < static_cast<int>(g_tabs_state.tabs.size()); ++i) {
        OpenTab& tab = g_tabs_state.tabs[static_cast<size_t>(i)];
        bool affected = false;
        if (!tab.path.empty()) {
            const std::string key = path_key(tab.path.lexically_normal());
            affected = path_key_is_same_or_under(key, target_key);
        }
        if (affected) {
            changed = true;
            continue;
        }
        if (i == g_tabs_state.active) {
            active_index = static_cast<int>(kept.size());
        }
        kept.push_back(std::move(tab));
    }
    if (!changed) {
        return;
    }
    g_tabs_state.tabs = std::move(kept);
    if (active_index >= 0) {
        g_tabs_state.active = active_index;
    } else {
        g_tabs_state.active = std::min(g_tabs_state.active, static_cast<int>(g_tabs_state.tabs.size()) - 1);
    }
    persist_tabs();
    settings_save();
    push_tabs(win);
    apply_active_tab(win);
}

static void schedule_autosave(const slint::ComponentWeakHandle<MainWindow>& weak)
{
    if (!app_settings().autosave) {
        return;
    }
    bool has_work = false;
    for (const OpenTab& tab : g_tabs_state.tabs) {
        if (!tab.path.empty() && tab_dirty(tab)) {
            has_work = true;
            break;
        }
    }
    if (!has_work) {
        return;
    }
    const int generation = ++g_autosave_generation;
    slint::Timer::single_shot(std::chrono::milliseconds(1500), [weak, generation]() {
        if (generation != g_autosave_generation.load() || !app_settings().autosave) {
            return;
        }
        auto ui = weak.lock();
        if (!ui) {
            return;
        }
        int saved = 0;
        for (OpenTab& tab : g_tabs_state.tabs) {
            if (tab.path.empty() || !tab_dirty(tab)) {
                continue;
            }
            if (write_text_file(tab.path, tab.text)) {
                tab.saved_text = tab.text;
                ++saved;
                klog("files", "autosaved %s", path_to_utf8(tab.path).c_str());
            }
        }
        if (saved > 0) {
            push_tabs(**ui);
            update_dirty(**ui);
            std::string msg = "Autosaved " + std::to_string(saved) + (saved == 1 ? " file" : " files");
            (*ui)->set_status_message(slint::SharedString(msg.c_str()));
        }
    });
}

static void reload_clean_tabs(MainWindow& win)
{
    int reloaded = 0;
    int skipped = 0;
    for (OpenTab& tab : g_tabs_state.tabs) {
        if (tab.path.empty()) {
            continue;
        }
        if (tab_dirty(tab)) {
            ++skipped;
            continue;
        }
        OpenTab fresh;
        std::string error;
        if (load_tab_content(tab.path, fresh, error)) {
            fresh.path = tab.path;
            fresh.name = tab.name;
            fresh.zoom = tab.zoom;
            tab = std::move(fresh);
            ++reloaded;
        }
    }
    push_tabs(win);
    apply_active_tab(win);
    explorer_sync(win);
    compiler_refresh(win);
    std::string msg = "Reloaded " + std::to_string(reloaded) + (reloaded == 1 ? " tab" : " tabs");
    if (skipped > 0) {
        msg += " (" + std::to_string(skipped) + " with unsaved changes skipped)";
    }
    win.set_status_message(slint::SharedString(msg.c_str()));
    klog("files", "reloaded %d tabs, skipped %d", reloaded, skipped);
}

static void open_placeholder(MainWindow& win, const slint::SharedString& name, int index)
{
    (void)index;
    open_untitled(win, std::string(name));
    win.set_status_message(slint::SharedString(("opened " + std::string(name)).c_str()));
}

static bool open_url(const std::string& url)
{
    if (url.empty()) {
        return false;
    }

#ifdef _WIN32
    int size = MultiByteToWideChar(CP_UTF8, 0, url.c_str(), -1, nullptr, 0);
    if (size <= 0) {
        return false;
    }

    std::wstring wide(size, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, url.c_str(), -1, wide.data(), size);
    wide.resize(size - 1);

    HINSTANCE result = ShellExecuteW(nullptr, L"open", wide.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
    return (INT_PTR)result > 32;
#else
    return false;
#endif
}

static void open_external_link(MainWindow& win, const char* label, const char* url)
{
    if (open_url(url)) {
        std::string msg = std::string("Opening ") + label + "...";
        win.set_status_message(msg.c_str());
        klog("home", "opening %s: %s", label, url);
        return;
    }

    std::string msg = std::string("Could not open ") + label;
    win.set_status_message(msg.c_str());
    klog("home", "could not open %s: %s", label, url);
}

int main()
{
    klog("main", "starting up");

    auto win = MainWindow::create();
    slint::ComponentWeakHandle<MainWindow> weak(win);

    load_fonts(*win);

    settings_load();

    WelcomeMessage welcome = make_welcome_message();
    const bool birthday = kodo_birthday();
    win->set_greeting(welcome.text.c_str());
    win->set_greeting_accent(welcome.accent.c_str());
    win->set_birthday(birthday);
    win->set_version_text("v3.0.0-DEV");
    win->set_continue_file("ANNOUNCEMENTS");
    if (birthday) {
        klog("welcome", "%s", kodo_birthday_line().c_str());
    }

    sidebar_wire(*win);
    editor_wire(*win);
    status_wire(*win);
    settings_wire(weak);
    explorer_wire(weak);
    compiler_wire(weak);
    home_wire(weak);

    if (app_settings().restore_session) {
        if (!app_settings().last_folder.empty()) {
            std::filesystem::path folder = path_from_utf8(app_settings().last_folder);
            std::error_code ec;
            if (std::filesystem::is_directory(folder, ec)) {
                klog("session", "restoring last folder %s", app_settings().last_folder.c_str());
                workspace_open(*win, folder, false);
            }
        }
        const std::vector<std::string> saved_tabs = app_settings().open_tabs;
        const std::string saved_active = app_settings().last_file;
        for (const std::string& saved : saved_tabs) {
            std::filesystem::path file = path_from_utf8(saved);
            std::error_code ec;
            if (std::filesystem::exists(file, ec) && !std::filesystem::is_directory(file, ec)) {
                klog("session", "restoring tab %s", saved.c_str());
                open_path(*win, file, false);
            }
        }
        if (!saved_active.empty()) {
            std::filesystem::path last = path_from_utf8(saved_active);
            std::error_code ec;
            if (std::filesystem::exists(last, ec) && !std::filesystem::is_directory(last, ec)) {
                int existing = -1;
                for (int i = 0; i < static_cast<int>(g_tabs_state.tabs.size()); ++i) {
                    if (same_path(g_tabs_state.tabs[static_cast<size_t>(i)].path, last)) {
                        existing = i;
                        break;
                    }
                }
                if (existing >= 0) {
                    g_tabs_state.active = existing;
                    push_tabs(*win);
                    apply_active_tab(*win);
                } else {
                    open_path(*win, last, false);
                }
            }
        }
        if (!g_tabs_state.tabs.empty() || explorer_has_root()) {
            win->set_editor_page(true);
        }
        explorer_sync(*win);
        compiler_refresh(*win);
    }

    win->on_tab_clicked([weak](int index) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }
        activate_tab(**ui, index);
    });

    win->on_tab_close([weak](int index) {
        close_tab(weak, index);
    });

    win->on_file_clicked([weak](int index) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        if (index < 0) {
            (*ui)->set_editor_page(false);
            (*ui)->set_show_settings(false);
            (*ui)->set_status_message("Welcome to Kodo!");
            klog("main", "back to home");
            return;
        }

        auto files = (*ui)->get_files();
        if (index >= files->row_count()) {
            klog("main", "clicked a file index that does not exist: %d", index);
            return;
        }

        auto maybe_name = files->row_data(index);
        if (!maybe_name.has_value()) {
            return;
        }

        slint::SharedString name = *maybe_name;
        open_placeholder(**ui, name, index);
        klog("main", "file clicked: %s (index %d)", std::string(name).c_str(), index);
    });

    win->on_recent_clicked([weak](int index) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        auto recent = (*ui)->get_recent();
        if (index < 0 || index >= recent->row_count()) {
            klog("main", "recent row index does not exist: %d", index);
            return;
        }

        auto row = recent->row_data(index);
        if (!row.has_value()) {
            return;
        }

        RecentEntry entry = *row;
        klog("main", "recent row clicked: %s (index %d)", std::string(entry.name).c_str(), index);
        if (entry.is_folder) {
            workspace_open(**ui, recent_path_at(index), true);
        } else {
            open_path(**ui, recent_path_at(index), true);
        }
    });

    win->on_resume_clicked([weak]() {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }
        if (!g_tabs_state.tabs.empty()) {
            (*ui)->set_editor_page(true);
            (*ui)->set_show_settings(false);
            apply_active_tab(**ui);
            klog("home", "resume clicked: active tab restored");
            return;
        }
        if (!app_settings().last_file.empty()) {
            std::filesystem::path last = path_from_utf8(app_settings().last_file);
            std::error_code ec;
            if (std::filesystem::exists(last, ec) && !std::filesystem::is_directory(last, ec)) {
                open_path(**ui, last, true);
                klog("home", "resume clicked: reopened last file");
                return;
            }
        }
        open_untitled(**ui);
        klog("home", "resume clicked: new file");
    });

    win->on_version_tapped([weak]() {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        static std::chrono::steady_clock::time_point last_tap{};
        static int tap_count = 0;
        auto now = std::chrono::steady_clock::now();
        if (now - last_tap > std::chrono::milliseconds(1200)) {
            tap_count = 0;
        }
        last_tap = now;
        tap_count++;

        if (tap_count < 7) {
            return;
        }

        tap_count = 0;
        (*ui)->set_version_text("Hehe, that tickles!");
        (*ui)->set_status_message("Hehe, that tickles!");
        klog("home", "version badge tickled");

        slint::Timer::single_shot(std::chrono::seconds(3), [weak]() {
            if (auto ui = weak.lock()) {
                (*ui)->set_version_text("v3.0.0-DEV");
            }
        });
    });

    win->on_link_clicked([weak](const slint::SharedString& url) {
        const std::string link(url);
        klog("home", "release link clicked: %s", link.c_str());
        if (auto ui = weak.lock()) {
            open_external_link(**ui, "link", link.c_str());
        }
    });

    win->on_recent_action([weak](const slint::SharedString& action_name, int index) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        std::string action(action_name);
        auto recent = (*ui)->get_recent();
        if (index < 0 || index >= recent->row_count()) {
            klog("home", "recent action %s on missing row %d", action.c_str(), index);
            return;
        }

        auto row = recent->row_data(index);
        if (!row.has_value()) {
            return;
        }

        RecentEntry entry = *row;
        const std::string name(entry.name);

        if (action == "open") {
            klog("home", "recent action open: %s", name.c_str());
            if (entry.is_folder) {
                workspace_open(**ui, recent_path_at(index), true);
            } else {
                open_path(**ui, recent_path_at(index), true);
            }
            return;
        }

        if (action == "pin") {
            recent_toggle_pin(**ui, index);
            bool now_pinned = entry.pinned;
            if (auto updated = (*ui)->get_recent(); updated && index < updated->row_count()) {
                if (auto updated_row = updated->row_data(index); updated_row.has_value()) {
                    now_pinned = updated_row->pinned;
                }
            }

            std::string msg = (now_pinned ? "Pinned " : "Unpinned ") + name;
            (*ui)->set_status_message(msg.c_str());
            klog("home", "recent %s: %s", now_pinned ? "pinned" : "unpinned", name.c_str());
            return;
        }

        if (action == "remove") {
            recent_remove(**ui, index);
            std::string msg = "Removed " + name + " from recent";
            (*ui)->set_status_message(msg.c_str());
            klog("home", "removed %s from recent", name.c_str());
            return;
        }

        std::string msg = action + " is not wired up yet";
        (*ui)->set_status_message(msg.c_str());
        klog("home", "recent action not wired up: %s", action.c_str());
    });

    win->on_dismiss_banner([weak](int index) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        auto old_banners = (*ui)->get_banners();
        auto banners_left = std::make_shared<slint::VectorModel<BannerEntry>>();

        for (int i = 0; i < old_banners->row_count(); ++i) {
            if (i == index) {
                continue;
            }
            auto banner = old_banners->row_data(i);
            if (banner.has_value()) {
                banners_left->push_back(*banner);
            }
        }

        (*ui)->set_banners(banners_left);
        klog("main", "banner %d dismissed, %d left", index, (int)banners_left->row_count());
    });

    win->on_text_edited([weak](const slint::SharedString& text) {
        auto ui = weak.lock();
        OpenTab* tab = active_tab();
        if (!ui || !tab || tab->kind != TabKind::Text) {
            return;
        }

        std::string incoming(text);
        if (app_settings().smart_syntax && incoming.size() == tab->text.size() + 1 && incoming.starts_with(tab->text)) {
            char added = incoming.back();
            const char* closer = nullptr;
            if (added == '(') closer = ")";
            else if (added == '[') closer = "]";
            else if (added == '{') closer = "}";
            else if (added == '"') closer = "\"";
            else if (added == '\'') closer = "'";
            if (closer) {
                incoming += closer;
                (*ui)->set_editor_text(slint::SharedString(incoming.c_str()));
            }
        }
        tab->text = incoming;
        update_dirty(**ui);
        push_tabs(**ui);
        update_editor_stats(**ui, tab->text);
        schedule_autosave(weak);
    });

    win->on_nav_clicked([weak](const slint::SharedString& name) {
        std::string action(name);
        klog("main", "rail button clicked: %s", action.c_str());
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        if (action == "refresh-news") {
            const AppSettings& s = app_settings();
            if ((s.perf_mode && s.news_disabled) && (s.perf_mode && s.whats_new_disabled)) {
                return;
            }
            (*ui)->set_status_message("Refreshing from GitHub...");
            home_refresh(weak);
            klog("main", "refreshing news from GitHub");
            return;
        }

        if (action == "settings") {
            (*ui)->set_show_settings(true);
            klog("main", "settings page opened");
            return;
        }

        if (action == "editor") {
            (*ui)->set_show_settings(false);
            (*ui)->set_editor_page(true);
            apply_active_tab(**ui);
            explorer_sync(**ui);
            compiler_refresh(**ui);
            return;
        }

        if (action == "run" || action == "build") {
            (*ui)->set_show_settings(false);
            (*ui)->set_editor_page(true);
            compiler_run(weak, action == "build");
            return;
        }

        if (action == "new-file") {
            if (explorer_has_root()) {
                explorer_new_file(**ui, explorer_root());
                return;
            }
            open_untitled(**ui);
            return;
        }

        if (action == "refresh-explorer") {
            explorer_refresh();
            explorer_sync(**ui);
            (*ui)->set_status_message("Explorer refreshed");
            return;
        }

        if (action == "collapse-tree") {
            explorer_collapse_all();
            explorer_sync(**ui);
            return;
        }

        if (action == "close-folder") {
            const std::filesystem::path folder = explorer_root();
            const bool had_folder = explorer_has_root();
            workspace_close(**ui);
            if (had_folder && !folder.empty()) {
                recent_add(**ui, folder);
                settings_save();
            }
            return;
        }

        if (action == "open-folder") {
            static bool folder_dialog_open = false;
            if (folder_dialog_open) {
                return;
            }
            folder_dialog_open = true;

            void* owner = nullptr;
#ifdef _WIN32
            owner = (*ui)->window().win32_hwnd();
#endif
            klog("main", "open folder requested");
            (*ui)->set_status_message("Choose a folder to open...");

            slint::ComponentWeakHandle<MainWindow> weak_copy = weak;
            std::thread([weak_copy, owner]() {
                std::filesystem::path folder = pick_folder_to_open(owner);
                slint::invoke_from_event_loop([weak_copy, folder]() {
                    folder_dialog_open = false;
                    auto handle = weak_copy.lock();
                    if (!handle) {
                        return;
                    }
                    if (folder.empty()) {
                        (*handle)->set_status_message("Open folder cancelled");
                        klog("main", "open folder cancelled");
                        return;
                    }
                    workspace_open(**handle, folder, true);
                });
            }).detach();
            return;
        }

        if (action == "open-file") {
            static bool dialog_open = false;
            if (dialog_open) {
                return;
            }
            dialog_open = true;

            void* owner = nullptr;
#ifdef _WIN32
            owner = (*ui)->window().win32_hwnd();
#endif
            klog("main", "open file requested");
            (*ui)->set_status_message("Choose a file to open...");

            slint::ComponentWeakHandle<MainWindow> weak_copy = weak;
            std::thread([weak_copy, owner]() {
                std::filesystem::path path = pick_file_to_open(owner);
                slint::invoke_from_event_loop([weak_copy, path]() {
                    dialog_open = false;
                    auto handle = weak_copy.lock();
                    if (!handle) {
                        return;
                    }
                    if (path.empty()) {
                        (*handle)->set_status_message("Open file cancelled");
                        klog("main", "open file cancelled");
                        return;
                    }
                    open_path(**handle, path, true);
                });
            }).detach();
            return;
        }

        if (action == "zoom-in" || action == "zoom-out" || action == "zoom-reset") {
            OpenTab* tab = active_tab();
            if (tab && tab->kind == TabKind::Image) {
                float zoom = 1.0f;
                if (action != "zoom-reset") {
                    zoom = tab->zoom + (action == "zoom-in" ? 0.25f : -0.25f);
                    zoom = std::clamp(std::round(zoom / 0.25f) * 0.25f, 0.1f, 10.0f);
                }
                tab->zoom = zoom;
                (*ui)->set_image_zoom(zoom);
            }
            return;
        }

        if (action == "close-file") {
            if (g_tabs_state.active >= 0) {
                close_tab(weak, g_tabs_state.active);
            } else {
                (*ui)->set_status_message("No open tab to close");
            }
            return;
        }

        if (action == "save") {
            if (g_tabs_state.active < 0) {
                (*ui)->set_status_message("No file to save");
                return;
            }
            save_tab(weak, g_tabs_state.active);
            return;
        }

        if (action == "refresh-open-editors") {
            reload_clean_tabs(**ui);
            return;
        }

        if (action == "clear-recent") {
            recent_clear(**ui);
            (*ui)->set_status_message("Recent list cleared");
            klog("main", "recent list cleared");
            return;
        }

        struct ExternalLink {
            const char* action;
            const char* label;
            const char* url;
        };
        static const ExternalLink kExternalLinks[] = {
            { "discord", "Discord", "https://discord.gg/cUQ6C88Z9C" },
            { "instagram", "Instagram", "https://www.instagram.com/kodo.ide/" },
            { "github", "GitHub", "https://github.com/Kodo-IDE" },
            { "website", "Website", "https://kodo-ide.github.io/" },
            { "releases", "Releases", "https://github.com/Kodo-IDE/Kodo/releases" },
        };

        for (const ExternalLink& link : kExternalLinks) {
            if (action == link.action) {
                open_external_link(**ui, link.label, link.url);
                return;
            }
        }

        std::string msg = action + " is not wired up yet";
        (*ui)->set_status_message(msg.c_str());
    });

    win->on_terminal_requested([weak]() {
        klog("main", "create terminal clicked, no terminal code yet");
        auto ui = weak.lock();
        if (!ui) {
            return;
        }
        (*ui)->set_status_message("Terminal is not wired up yet");
    });

    klog("main", "showing window, then filling the screen like the original app");
    slint::Timer::single_shot(std::chrono::milliseconds(300), [weak]() {
        if (auto ui = weak.lock()) {
#ifdef _WIN32
            HWND hwnd = (*ui)->window().win32_hwnd();
            if (hwnd) {
                BOOL dark_title = TRUE;
                if (FAILED(DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, &dark_title, sizeof(dark_title)))) {
                    DwmSetWindowAttribute(hwnd, 19, &dark_title, sizeof(dark_title));
                }
            }
            RECT area{};
            if (hwnd && SystemParametersInfoW(SPI_GETWORKAREA, 0, &area, 0)) {
                SetWindowPos(hwnd, nullptr, area.left, area.top, area.right - area.left, area.bottom - area.top, SWP_SHOWWINDOW);
                klog("window", "sized the native window to the work area %ldx%ld", (long)(area.right - area.left), (long)(area.bottom - area.top));
            } else {
                klog("window", "could not size the native window");
            }
#endif
        }
    });
    win->run();
    klog("main", "window closed, bye");

    return 0;
}
