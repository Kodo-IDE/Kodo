// Licensed under GPL-v3.0

#include "Infrastructure/Shell.h"

#include <filesystem>
#include <string>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <shellapi.h>
#else
#include <sys/wait.h>
#include <unistd.h>
#endif

bool shell_copy_text(void* owner_window, const std::string& text)
{
#ifdef _WIN32
    if (!OpenClipboard(reinterpret_cast<HWND>(owner_window))) {
        return false;
    }
    const int len = MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, nullptr, 0);
    if (len <= 0) {
        CloseClipboard();
        return false;
    }
    HGLOBAL memory = GlobalAlloc(GMEM_MOVEABLE, static_cast<size_t>(len) * sizeof(wchar_t));
    if (!memory) {
        CloseClipboard();
        return false;
    }
    wchar_t* dest = static_cast<wchar_t*>(GlobalLock(memory));
    if (!dest) {
        GlobalFree(memory);
        CloseClipboard();
        return false;
    }
    MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, dest, len);
    GlobalUnlock(memory);
    EmptyClipboard();
    if (!SetClipboardData(CF_UNICODETEXT, memory)) {
        GlobalFree(memory);
        CloseClipboard();
        return false;
    }
    CloseClipboard();
    return true;
#else
    (void)owner_window;
    int pipe_fds[2];
    if (pipe(pipe_fds) != 0) {
        return false;
    }
    const pid_t pid = fork();
    if (pid == 0) {
        dup2(pipe_fds[0], STDIN_FILENO);
        close(pipe_fds[0]);
        close(pipe_fds[1]);
        execlp("wl-copy", "wl-copy", static_cast<char*>(nullptr));
        execlp("xclip", "xclip", "-selection", "clipboard", static_cast<char*>(nullptr));
        execlp("xsel", "xsel", "--clipboard", "--input", static_cast<char*>(nullptr));
        _exit(127);
    }
    close(pipe_fds[0]);
    if (pid < 0) {
        close(pipe_fds[1]);
        return false;
    }
    size_t written = 0;
    while (written < text.size()) {
        const ssize_t count = write(pipe_fds[1], text.data() + written, text.size() - written);
        if (count <= 0) {
            break;
        }
        written += static_cast<size_t>(count);
    }
    close(pipe_fds[1]);
    int status = 0;
    waitpid(pid, &status, 0);
    return written == text.size() && WIFEXITED(status) && WEXITSTATUS(status) == 0;
#endif
}

bool shell_reveal_path(void* owner_window, const std::filesystem::path& target, bool select)
{
#ifdef _WIN32
    const std::wstring wide = target.wstring();
    const std::wstring params = select ? (L"/select,\"" + wide + L"\"") : (L"\"" + wide + L"\"");
    HINSTANCE result = ShellExecuteW(reinterpret_cast<HWND>(owner_window), L"open", L"explorer.exe", params.c_str(), nullptr, SW_SHOWNORMAL);
    return reinterpret_cast<INT_PTR>(result) > 32;
#else
    (void)owner_window;
    std::filesystem::path open_target = target;
    if (select) {
        const std::filesystem::path parent = target.parent_path();
        if (!parent.empty()) {
            open_target = parent;
        }
    }
    pid_t pid = fork();
    if (pid == 0) {
        const std::string text = open_target.string();
        execlp("xdg-open", "xdg-open", text.c_str(), static_cast<char*>(nullptr));
        _exit(127);
    }
    return pid > 0;
#endif
}

bool shell_confirm(void* owner_window, const std::string& message, const std::string& title)
{
#ifdef _WIN32
    const int len = MultiByteToWideChar(CP_UTF8, 0, message.c_str(), -1, nullptr, 0);
    const int title_len = MultiByteToWideChar(CP_UTF8, 0, title.c_str(), -1, nullptr, 0);
    if (len <= 0 || title_len <= 0) {
        return false;
    }
    std::vector<wchar_t> wide_message(static_cast<size_t>(len));
    std::vector<wchar_t> wide_title(static_cast<size_t>(title_len));
    MultiByteToWideChar(CP_UTF8, 0, message.c_str(), -1, wide_message.data(), len);
    MultiByteToWideChar(CP_UTF8, 0, title.c_str(), -1, wide_title.data(), title_len);
    (void)owner_window;
    return MessageBoxW(nullptr, wide_message.data(), wide_title.data(), MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2 | MB_SETFOREGROUND | MB_TOPMOST) == IDYES;
#else
    (void)owner_window;
    const pid_t pid = fork();
    if (pid == 0) {
        execlp("zenity", "zenity", "--question", "--title", title.c_str(), "--text", message.c_str(), static_cast<char*>(nullptr));
        execlp("kdialog", "kdialog", "--title", title.c_str(), "--yesno", message.c_str(), static_cast<char*>(nullptr));
        _exit(127);
    }
    if (pid < 0) {
        return false;
    }
    int status = 0;
    waitpid(pid, &status, 0);
    return WIFEXITED(status) && WEXITSTATUS(status) == 0;
#endif
}

bool shell_open_terminal(void* owner_window, const std::filesystem::path& dir)
{
#ifdef _WIN32
    const std::wstring wide_dir = dir.wstring();
    const std::wstring params = L"-d \"" + wide_dir + L"\"";
    HINSTANCE result = ShellExecuteW(reinterpret_cast<HWND>(owner_window), L"open", L"wt.exe", params.c_str(), wide_dir.c_str(), SW_SHOWNORMAL);
    if (reinterpret_cast<INT_PTR>(result) <= 32) {
        result = ShellExecuteW(reinterpret_cast<HWND>(owner_window), L"open", L"cmd.exe", L"/K", wide_dir.c_str(), SW_SHOWNORMAL);
    }
    return reinterpret_cast<INT_PTR>(result) > 32;
#else
    (void)owner_window;
    pid_t pid = fork();
    if (pid == 0) {
        const std::string text = dir.string();
        if (chdir(text.c_str()) != 0) {
            _exit(127);
        }
        execlp("x-terminal-emulator", "x-terminal-emulator", static_cast<char*>(nullptr));
        execlp("gnome-terminal", "gnome-terminal", static_cast<char*>(nullptr));
        execlp("konsole", "konsole", static_cast<char*>(nullptr));
        execlp("xterm", "xterm", static_cast<char*>(nullptr));
        _exit(127);
    }
    return pid > 0;
#endif
}
