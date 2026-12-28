// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Files/Files.h"
#include "Services/Settings.h"
#include "Services/Welcome.h"
#include "mainwindow.h"

#include <slint.h>
#include <atomic>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <memory>
#include <string>
#include <thread>
#include <utility>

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

struct OpenFileState {
    std::filesystem::path path;
    std::string text;
    std::string saved_text;
    std::string line_ending = "LF";
};

static OpenFileState g_open;
static std::atomic<int> g_autosave_generation{0};

static void schedule_autosave(const slint::ComponentWeakHandle<MainWindow>& weak);
static bool open_path(MainWindow& win, const std::filesystem::path& path, bool remember);

static void update_dirty(MainWindow& win)
{
    win.set_dirty(!g_open.path.empty() && g_open.text != g_open.saved_text);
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

static bool open_path(MainWindow& win, const std::filesystem::path& path, bool remember)
{
    const std::string utf8_path = path_to_utf8(path);

    std::error_code ec;
    if (path.empty() || !std::filesystem::exists(path, ec) || std::filesystem::is_directory(path, ec)) {
        std::string msg = "Could not open " + (path.empty() ? std::string("file") : display_name(path));
        win.set_status_message(msg.c_str());
        klog("files", "could not open %s: missing or is a folder", utf8_path.c_str());
        return false;
    }

    const std::uintmax_t max_size = (std::uintmax_t)2 * 1024 * 1024;
    std::uintmax_t size = std::filesystem::file_size(path, ec);
    if (ec) {
        win.set_status_message("Could not read the file size");
        klog("files", "could not read size of %s", utf8_path.c_str());
        return false;
    }
    if (size > max_size) {
        win.set_status_message("File is too large to open (max 2 MB)");
        klog("files", "refused %s: too large (%llu bytes)", utf8_path.c_str(), (unsigned long long)size);
        return false;
    }

    std::ifstream in(path, std::ios::binary);
    std::string text(static_cast<std::size_t>(size), '\0');
    if (in) {
        in.read(text.data(), static_cast<std::streamsize>(text.size()));
        text.resize(static_cast<std::size_t>(in.gcount()));
    }
    if (!in && !in.eof()) {
        win.set_status_message("Could not read the file");
        klog("files", "could not read %s", utf8_path.c_str());
        return false;
    }
    if (text.find('\0') != std::string::npos) {
        win.set_status_message("Cannot open a binary file");
        klog("files", "refused %s: binary data", utf8_path.c_str());
        return false;
    }
    if (text.starts_with("\xEF\xBB\xBF")) {
        text.erase(0, 3);
    }

    g_open.path = path;
    g_open.text = std::move(text);
    g_open.saved_text = g_open.text;
    g_open.line_ending = detect_line_ending(g_open.text);
    win.set_dirty(false);

    std::string name = display_name(path);
    win.set_current_file(name.c_str());
    win.set_current_path(utf8_path.c_str());
    win.set_breadcrumb(file_breadcrumb(path).c_str());
    win.set_tab_icon(file_tab_icon(path).c_str());
    win.set_file_kind(file_kind_label(path).c_str());
    win.set_encoding_text("UTF-8");
    win.set_line_ending_text(g_open.line_ending.c_str());
    std::string indentation = detect_indentation(g_open.text);
    win.set_indentation_text(indentation.c_str());
    if (app_settings().auto_detect_indentation) {
        bool use_spaces = !indentation.starts_with("Tab");
        int size = 4;
        if (indentation.find("2") != std::string::npos) size = 2;
        else if (indentation.find("8") != std::string::npos) size = 8;
        win.set_editor_use_spaces(use_spaces);
        win.set_editor_tab_text(use_spaces ? slint::SharedString(std::string(static_cast<size_t>(size), ' ').c_str()) : slint::SharedString("\t"));
    }
    win.set_show_word_count(is_plain_text_file(path));
    win.set_caret_text("Ln 1, Col 1");
    win.set_editor_text(g_open.text.c_str());
    win.set_sticky_text("");
    update_editor_stats(win, g_open.text);
    std::string msg = "Opened " + name;
    win.set_status_message(msg.c_str());
    if (remember) {
        recent_add(win, path);
        app_settings().last_file = utf8_path;
        settings_save();
    }
    klog("files", "opened %s (%llu bytes)", utf8_path.c_str(), (unsigned long long)size);
    return true;
}

static void schedule_autosave(const slint::ComponentWeakHandle<MainWindow>& weak)
{
    if (!app_settings().autosave || g_open.path.empty() || g_open.text == g_open.saved_text) {
        return;
    }
    const int generation = ++g_autosave_generation;
    slint::Timer::single_shot(std::chrono::milliseconds(1500), [weak, generation]() {
        if (generation != g_autosave_generation.load() || !app_settings().autosave) {
            return;
        }
        auto ui = weak.lock();
        if (!ui || g_open.path.empty() || g_open.text == g_open.saved_text) {
            return;
        }
        if (write_text_file(g_open.path, g_open.text)) {
            g_open.saved_text = g_open.text;
            update_dirty(**ui);
            std::string msg = "Autosaved " + display_name(g_open.path);
            (*ui)->set_status_message(msg.c_str());
            klog("files", "autosaved %s", path_to_utf8(g_open.path).c_str());
        }
    });
}

static void open_placeholder(MainWindow& win, const slint::SharedString& name, int index)
{
    win.set_selected_index(index);
    win.set_current_file(name);

    std::string text = "// " + std::string(name) + "\n// placeholder, nothing loaded yet.\n";
    win.set_editor_text(text.c_str());

    std::string msg = "opened " + std::string(name);
    win.set_status_message(msg.c_str());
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
    home_wire(weak);

    if (app_settings().restore_session && !app_settings().last_file.empty()) {
        std::filesystem::path last = std::filesystem::u8path(app_settings().last_file);
        std::error_code ec;
        if (std::filesystem::exists(last, ec) && !std::filesystem::is_directory(last, ec)) {
            klog("session", "restoring last session file %s", app_settings().last_file.c_str());
            open_path(*win, last, false);
        }
    }

    win->on_file_clicked([weak](int index) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        if (index < 0) {
            (*ui)->set_current_file("");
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
        open_path(**ui, recent_path_at(index), true);
    });

    win->on_resume_clicked([weak]() {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        slint::SharedString name = (*ui)->get_continue_file();
        if (name.empty()) {
            name = "ANNOUNCEMENTS";
        }

        open_placeholder(**ui, name, 0);
        klog("home", "resume clicked: %s", std::string(name).c_str());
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
            open_path(**ui, recent_path_at(index), true);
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
        if (!ui) {
            return;
        }

        std::string incoming(text);
        if (app_settings().smart_syntax && incoming.size() == g_open.text.size() + 1 && incoming.starts_with(g_open.text)) {
            char added = incoming.back();
            const char* closer = nullptr;
            if (added == '(') closer = ")";
            else if (added == '[') closer = "]";
            else if (added == '{') closer = "}";
            else if (added == '"') closer = "\"";
            else if (added == '\'') closer = "'";
            if (closer) {
                incoming += closer;
                (*ui)->set_editor_text(incoming.c_str());
            }
        }
        g_open.text = incoming;
        update_dirty(**ui);
        update_editor_stats(**ui, g_open.text);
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
            if (!std::string((*ui)->get_current_file()).empty()) {
                (*ui)->set_show_settings(false);
            }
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
                    auto ui = weak_copy.lock();
                    if (!ui) {
                        return;
                    }
                    if (path.empty()) {
                        (*ui)->set_status_message("Open file cancelled");
                        klog("main", "open file cancelled");
                        return;
                    }
                    open_path(**ui, path, true);
                });
            }).detach();
            return;
        }

        if (action == "close-file") {
            if (app_settings().confirm_close && !g_open.path.empty() && g_open.text != g_open.saved_text) {
#ifdef _WIN32
                int answer = MessageBoxW((*ui)->window().win32_hwnd(),
                                         L"This tab has unsaved changes. Save before closing?",
                                         L"Kodo", MB_YESNOCANCEL | MB_ICONWARNING);
                if (answer == IDCANCEL) {
                    return;
                }
                if (answer == IDYES) {
                    if (!write_text_file(g_open.path, g_open.text)) {
                        (*ui)->set_status_message("Could not save the file");
                        return;
                    }
                }
#else
                (*ui)->set_status_message("This tab has unsaved changes");
                return;
#endif
            }
            g_open = OpenFileState();
            (*ui)->set_current_file("");
            (*ui)->set_current_path("");
            (*ui)->set_status_message("Welcome to Kodo!");
            klog("files", "closed file, back to home");
            return;
        }

        if (action == "open-file" || action == "close-file") {
            (*ui)->set_show_settings(false);
        }

        if (action == "save") {
            if (g_open.path.empty()) {
                (*ui)->set_status_message("No file to save");
                return;
            }
            std::string file_name = display_name(g_open.path);
            if (write_text_file(g_open.path, g_open.text)) {
                g_open.saved_text = g_open.text;
                update_dirty(**ui);
                std::string msg = "Saved " + file_name;
                (*ui)->set_status_message(msg.c_str());
                klog("files", "saved %s", path_to_utf8(g_open.path).c_str());
            } else {
                std::string msg = "Could not save " + file_name;
                (*ui)->set_status_message(msg.c_str());
                klog("files", "could not save %s", path_to_utf8(g_open.path).c_str());
            }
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