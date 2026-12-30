// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Files/Files.h"
#include "Files/FileIcons.h"

#include <algorithm>
#include <cctype>
#include <chrono>
#include <cstdlib>
#include <fstream>
#include <memory>
#include <utility>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <objbase.h>
#include <shobjidl.h>
#endif

namespace {

struct StoredRecent {
    bool folder = false;
    bool pinned = false;
    long long opened_at = 0;
    std::string path;
};

std::vector<StoredRecent> g_recent;
bool g_loaded = false;

const size_t kMaxRecent = 20;

long long now_seconds()
{
    return (long long)std::chrono::duration_cast<std::chrono::seconds>(
        std::chrono::system_clock::now().time_since_epoch()).count();
}

std::filesystem::path recent_store_path()
{
#ifdef _WIN32
    wchar_t buffer[MAX_PATH * 4];
    DWORD len = GetEnvironmentVariableW(L"APPDATA", buffer, (DWORD)(sizeof(buffer) / sizeof(buffer[0])));
    if (len > 0 && len < (DWORD)(sizeof(buffer) / sizeof(buffer[0]))) {
        return std::filesystem::path(std::wstring(buffer, len)) / L"Kodo" / L"recent.txt";
    }
    return std::filesystem::temp_directory_path() / "Kodo" / "recent.txt";
#else
    const char* config = std::getenv("XDG_CONFIG_HOME");
    if (config && *config) {
        return std::filesystem::path(config) / "kodo" / "recent.txt";
    }
    const char* home = std::getenv("HOME");
    if (home && *home) {
        return std::filesystem::path(home) / ".config" / "kodo" / "recent.txt";
    }
    return std::filesystem::temp_directory_path() / "kodo" / "recent.txt";
#endif
}

void load_recent()
{
    g_recent.clear();
    g_loaded = true;

    std::ifstream in(recent_store_path(), std::ios::binary);
    if (!in) {
        return;
    }

    std::string line;
    while (std::getline(in, line)) {
        if (!line.empty() && line.back() == '\r') {
            line.pop_back();
        }
        size_t t1 = line.find('\t');
        if (t1 == std::string::npos) {
            continue;
        }
        size_t t2 = line.find('\t', t1 + 1);
        if (t2 == std::string::npos) {
            continue;
        }

        StoredRecent entry;
        std::string flags = line.substr(0, t1);
        entry.folder = flags.find('f') != std::string::npos;
        entry.pinned = flags.find('p') != std::string::npos;
        try {
            entry.opened_at = std::stoll(line.substr(t1 + 1, t2 - t1 - 1));
        } catch (...) {
            continue;
        }
        entry.path = line.substr(t2 + 1);
        if (entry.path.empty()) {
            continue;
        }

        g_recent.push_back(entry);
        if (g_recent.size() >= kMaxRecent) {
            break;
        }
    }
}

void save_recent()
{
    std::filesystem::path store = recent_store_path();
    std::error_code ec;
    std::filesystem::create_directories(store.parent_path(), ec);

    std::ofstream out(store, std::ios::binary | std::ios::trunc);
    if (!out) {
        klog("recent", "could not save recent files to %s", path_to_utf8(store).c_str());
        return;
    }

    for (const StoredRecent& entry : g_recent) {
        std::string flags;
        if (entry.folder) {
            flags += 'f';
        }
        if (entry.pinned) {
            flags += 'p';
        }
        out << flags << '\t' << entry.opened_at << '\t' << entry.path << '\n';
    }
}

std::string relative_when(long long opened_at)
{
    long long diff = now_seconds() - opened_at;
    if (diff < 0) {
        diff = 0;
    }
    if (diff < 60) {
        return "Just now";
    }
    if (diff < 3600) {
        return std::to_string(diff / 60) + "m ago";
    }
    if (diff < 86400) {
        return std::to_string(diff / 3600) + "h ago";
    }
    return std::to_string(diff / 86400) + "d ago";
}

std::string entry_name(const StoredRecent& entry)
{
    std::filesystem::path path = path_from_utf8(entry.path);
    std::filesystem::path name = path.filename();
    if (name.empty()) {
        name = path;
    }
    return path_to_utf8(name);
}

std::string entry_kind(const StoredRecent& entry)
{
    if (entry.folder) {
        return "Folder";
    }
    std::filesystem::path path = path_from_utf8(entry.path);
    std::string ext = path_to_utf8(path.extension());
    if (ext.empty()) {
        return "File";
    }
    for (char& c : ext) {
        if (c >= 'A' && c <= 'Z') {
            c = (char)(c - 'A' + 'a');
        }
    }
    return ext + " file";
}

void apply_recent(MainWindow& win)
{
    auto recent = std::make_shared<slint::VectorModel<RecentEntry>>();
    auto pinned = std::make_shared<slint::VectorModel<PinnedEntry>>();

    for (int i = 0; i < (int)g_recent.size(); ++i) {
        const StoredRecent& item = g_recent[i];
        std::string name = entry_name(item);
        std::string kind = entry_kind(item);
        std::string when = relative_when(item.opened_at);

        RecentEntry row;
        row.name = name.c_str();
        row.kind = kind.c_str();
        row.when = when.c_str();
        row.is_folder = item.folder;
        row.pinned = item.pinned;
        recent->push_back(row);

        if (item.pinned) {
            PinnedEntry chip;
            chip.name = name.c_str();
            chip.index = i;
            pinned->push_back(chip);
        }
    }

    win.set_recent(recent);
    win.set_pinned(pinned);
}

}

std::string file_breadcrumb(const std::filesystem::path& path)
{
    std::string root = path_to_utf8(path.root_name());
    if (root.empty() && path.is_absolute()) {
        root = "/";
    }

    std::string out = root;
    for (const auto& part : path.relative_path()) {
        std::string segment = path_to_utf8(part);
        if (segment.empty()) {
            continue;
        }
        if (!out.empty()) {
            out += "  ›  ";
        }
        out += segment;
    }
    return out;
}

std::string file_tab_icon(const std::filesystem::path& path)
{
    return file_icon_for(path, false, false).text;
}

std::string file_kind_label(const std::filesystem::path& path)
{
    std::string name = path_to_utf8(path.filename());
    size_t dot = name.find('.');
    if (dot != std::string::npos && dot + 1 < name.size()) {
        std::string label = name.substr(dot);
        for (char& c : label) {
            c = (char)std::tolower((unsigned char)c);
        }
        return label + " file";
    }
    if (name.empty()) {
        return "Plain Text";
    }
    return name + " file";
}

std::string detect_line_ending(const std::string& text)
{
    return text.find("\r\n") != std::string::npos ? "CRLF" : "LF";
}

bool is_plain_text_file(const std::filesystem::path& path)
{
    std::string ext = path_to_utf8(path.extension());
    for (char& c : ext) {
        c = (char)std::tolower((unsigned char)c);
    }
    return ext == ".txt" || ext == ".text" || ext == ".log";
}

bool is_image_file(const std::filesystem::path& path)
{
    std::string ext = path_to_utf8(path.extension());
    for (char& c : ext) {
        c = (char)std::tolower((unsigned char)c);
    }
    for (const char* known : { ".png", ".apng", ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".dib", ".gif",
                               ".webp", ".ico", ".cur", ".tif", ".tiff" }) {
        if (ext == known) {
            return true;
        }
    }
    return false;
}

static std::string read_head(const std::filesystem::path& path, std::size_t limit)
{
    std::ifstream in(path, std::ios::binary);
    std::string head(limit, '\0');
    in.read(head.data(), static_cast<std::streamsize>(limit));
    head.resize(static_cast<std::size_t>(in.gcount()));
    return head;
}

bool has_wide_text_bom(const std::filesystem::path& path)
{
    const std::string head = read_head(path, 4);
    return head.starts_with("\xFF\xFE") || head.starts_with("\xFE\xFF")
        || head.starts_with(std::string("\0\0\xFE\xFF", 4));
}

bool is_binary_file(const std::filesystem::path& path)
{
    const std::string head = read_head(path, 8192);
    if (head.starts_with("\xEF\xBB\xBF") || has_wide_text_bom(path)) {
        return false;
    }
    return head.find('\0') != std::string::npos;
}

std::string detect_indentation(const std::string& text)
{
    int tabs = 0;
    int space2 = 0;
    int space4 = 0;
    int space8 = 0;
    int other = 0;
    size_t pos = 0;
    while (pos < text.size()) {
        size_t end = text.find('\n', pos);
        if (end == std::string::npos) {
            end = text.size();
        }
        size_t i = pos;
        if (i < end && text[i] == '\t') {
            ++tabs;
        } else if (i < end && text[i] == ' ') {
            size_t n = 0;
            while (i + n < end && text[i + n] == ' ') {
                ++n;
            }
            if (n == 2) {
                ++space2;
            } else if (n == 4) {
                ++space4;
            } else if (n == 8) {
                ++space8;
            } else if (n > 1) {
                ++other;
            }
        }
        pos = end + 1;
    }
    int spaces = space2 + space4 + space8 + other;
    if (tabs > spaces) {
        return "Tab Size: 4";
    }
    if (spaces == 0) {
        return "Spaces: 4";
    }
    if (space2 >= space4 && space2 >= space8 && space2 >= other) {
        return "Spaces: 2";
    }
    if (space8 > space4 && space8 > other) {
        return "Spaces: 8";
    }
    return "Spaces: 4";
}

FileStats compute_file_stats(const std::string& text)
{
    FileStats stats;
    stats.lines = 1;
    bool in_word = false;

    for (unsigned char c : text) {
        if (c == '\r') {
            continue;
        }
        if ((c & 0xC0) != 0x80) {
            stats.chars++;
        }
        if (c == '\n') {
            stats.lines++;
        }
        bool space = (c == ' ' || c == '\t' || c == '\n');
        if (space) {
            in_word = false;
        } else if (!in_word) {
            in_word = true;
            stats.words++;
        }
    }
    return stats;
}

bool write_text_file(const std::filesystem::path& path, const std::string& text)
{
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    if (!out) {
        return false;
    }
    out.write(text.data(), (std::streamsize)text.size());
    return out.good();
}

std::filesystem::path pick_file_to_open(void* owner_window)
{
#ifdef _WIN32
    HWND owner = (HWND)owner_window;
    HRESULT init = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
    if (FAILED(init)) {
        klog("files", "could not start COM for the open dialog");
        return {};
    }

    std::filesystem::path picked;
    IFileOpenDialog* dialog = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dialog));
    if (SUCCEEDED(hr) && dialog) {
        DWORD options = 0;
        dialog->GetOptions(&options);
        dialog->SetOptions(options | FOS_FORCEFILESYSTEM | FOS_FILEMUSTEXIST | FOS_PATHMUSTEXIST);
        dialog->SetTitle(L"Open File");

        COMDLG_FILTERSPEC filters[] = {
            { L"All files (*.*)", L"*.*" },
            { L"Text files (*.txt;*.md)", L"*.txt;*.md" },
        };
        dialog->SetFileTypes((UINT)(sizeof(filters) / sizeof(filters[0])), filters);

        if (owner) {
            EnableWindow(owner, FALSE);
        }
        hr = dialog->Show(owner);
        if (owner) {
            EnableWindow(owner, TRUE);
        }

        if (SUCCEEDED(hr)) {
            IShellItem* item = nullptr;
            if (SUCCEEDED(dialog->GetResult(&item)) && item) {
                PWSTR text = nullptr;
                if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &text)) && text) {
                    picked = std::filesystem::path(text);
                    CoTaskMemFree(text);
                }
                item->Release();
            }
        }
        dialog->Release();
    } else {
        klog("files", "could not create the open dialog");
    }

    CoUninitialize();
    return picked;
#else
    (void)owner_window;
    klog("files", "the open file dialog is not implemented on this platform yet");
    return {};
#endif
}

std::filesystem::path pick_folder_to_open(void* owner_window)
{
#ifdef _WIN32
    HWND owner = (HWND)owner_window;
    HRESULT init = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
    if (FAILED(init)) {
        klog("files", "could not start COM for the folder dialog");
        return {};
    }

    std::filesystem::path picked;
    IFileOpenDialog* dialog = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dialog));
    if (SUCCEEDED(hr) && dialog) {
        DWORD options = 0;
        dialog->GetOptions(&options);
        dialog->SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
        dialog->SetTitle(L"Open Folder");

        if (owner) {
            EnableWindow(owner, FALSE);
        }
        hr = dialog->Show(owner);
        if (owner) {
            EnableWindow(owner, TRUE);
        }

        if (SUCCEEDED(hr)) {
            IShellItem* item = nullptr;
            if (SUCCEEDED(dialog->GetResult(&item)) && item) {
                PWSTR text = nullptr;
                if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &text)) && text) {
                    picked = std::filesystem::path(text);
                    CoTaskMemFree(text);
                }
                item->Release();
            }
        }
        dialog->Release();
    } else {
        klog("files", "could not create the folder dialog");
    }

    CoUninitialize();
    return picked;
#else
    (void)owner_window;
    klog("files", "the open folder dialog is not implemented on this platform yet");
    return {};
#endif
}

std::filesystem::path pick_file_to_save(void* owner_window, const std::string& suggested_name)
{
#ifdef _WIN32
    HWND owner = (HWND)owner_window;
    HRESULT init = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
    if (FAILED(init)) {
        klog("files", "could not start COM for the save dialog");
        return {};
    }

    std::filesystem::path picked;
    IFileSaveDialog* dialog = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_FileSaveDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dialog));
    if (SUCCEEDED(hr) && dialog) {
        DWORD options = 0;
        dialog->GetOptions(&options);
        dialog->SetOptions(options | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_OVERWRITEPROMPT);
        dialog->SetTitle(L"Save File");

        COMDLG_FILTERSPEC filters[] = {
            { L"All files (*.*)", L"*.*" },
            { L"Text files (*.txt;*.md)", L"*.txt;*.md" },
        };
        dialog->SetFileTypes((UINT)(sizeof(filters) / sizeof(filters[0])), filters);

        std::wstring wide_name(suggested_name.begin(), suggested_name.end());
        if (!wide_name.empty()) {
            dialog->SetFileName(wide_name.c_str());
        }

        if (owner) {
            EnableWindow(owner, FALSE);
        }
        hr = dialog->Show(owner);
        if (owner) {
            EnableWindow(owner, TRUE);
        }

        if (SUCCEEDED(hr)) {
            IShellItem* item = nullptr;
            if (SUCCEEDED(dialog->GetResult(&item)) && item) {
                PWSTR text = nullptr;
                if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &text)) && text) {
                    picked = std::filesystem::path(text);
                    CoTaskMemFree(text);
                }
                item->Release();
            }
        }
        dialog->Release();
    } else {
        klog("files", "could not create the save dialog");
    }

    CoUninitialize();
    return picked;
#else
    (void)owner_window;
    (void)suggested_name;
    klog("files", "the save file dialog is not implemented on this platform yet");
    return {};
#endif
}

void recent_wire(MainWindow& win)
{
    if (!g_loaded) {
        load_recent();
    }
    apply_recent(win);
    klog("recent", "loaded %d recent entries", (int)g_recent.size());
}

bool recent_add(MainWindow& win, const std::filesystem::path& path)
{
    if (!g_loaded) {
        load_recent();
    }

    std::string utf8 = path_to_utf8(path);
    if (utf8.empty()) {
        return false;
    }

    std::error_code ec;
    bool folder = std::filesystem::is_directory(path, ec);

    g_recent.erase(std::remove_if(g_recent.begin(), g_recent.end(),
                                  [&](const StoredRecent& entry) { return entry.path == utf8; }),
                   g_recent.end());

    StoredRecent entry;
    entry.folder = folder;
    entry.opened_at = now_seconds();
    entry.path = utf8;
    g_recent.insert(g_recent.begin(), entry);
    if (g_recent.size() > kMaxRecent) {
        g_recent.resize(kMaxRecent);
    }

    save_recent();
    apply_recent(win);
    return true;
}

std::filesystem::path recent_path_at(int index)
{
    if (!g_loaded) {
        load_recent();
    }
    if (index < 0 || index >= (int)g_recent.size()) {
        return {};
    }
    return path_from_utf8(g_recent[index].path);
}

void recent_toggle_pin(MainWindow& win, int index)
{
    if (index < 0 || index >= (int)g_recent.size()) {
        return;
    }
    g_recent[index].pinned = !g_recent[index].pinned;
    save_recent();
    apply_recent(win);
}

void recent_remove(MainWindow& win, int index)
{
    if (index < 0 || index >= (int)g_recent.size()) {
        return;
    }
    g_recent.erase(g_recent.begin() + index);
    save_recent();
    apply_recent(win);
}

void recent_clear(MainWindow& win)
{
    g_recent.clear();
    save_recent();
    apply_recent(win);
}
