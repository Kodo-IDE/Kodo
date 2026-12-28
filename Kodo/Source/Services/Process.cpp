// Licensed under GPL-v3.0

#include "Services/Process.h"

#include <array>
#include <cstdio>
#include <string>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#else
#include <sys/wait.h>
#endif

#ifdef _WIN32
namespace {

std::wstring widen(const std::string& text)
{
    if (text.empty()) {
        return {};
    }
    int size = MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, nullptr, 0);
    if (size <= 1) {
        return {};
    }
    std::wstring wide(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, wide.data(), size);
    wide.resize(static_cast<size_t>(size - 1));
    return wide;
}

std::string narrow_console(const char* data, int length)
{
    if (length <= 0) {
        return {};
    }
    int wide_size = MultiByteToWideChar(CP_OEMCP, 0, data, length, nullptr, 0);
    if (wide_size <= 0) {
        return std::string(data, static_cast<size_t>(length));
    }
    std::wstring wide(static_cast<size_t>(wide_size), L'\0');
    MultiByteToWideChar(CP_OEMCP, 0, data, length, wide.data(), wide_size);
    int utf8_size = WideCharToMultiByte(CP_UTF8, 0, wide.data(), wide_size, nullptr, 0, nullptr, nullptr);
    if (utf8_size <= 0) {
        return {};
    }
    std::string out(static_cast<size_t>(utf8_size), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide.data(), wide_size, out.data(), utf8_size, nullptr, nullptr);
    return out;
}

}

int run_command_streaming(const std::string& command, const std::filesystem::path& working_directory,
                          const std::function<void(const std::string&)>& on_output)
{
    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.bInheritHandle = TRUE;

    HANDLE read_pipe = nullptr;
    HANDLE write_pipe = nullptr;
    if (!CreatePipe(&read_pipe, &write_pipe, &sa, 0)) {
        if (on_output) {
            on_output("Could not create the output pipe.");
        }
        return -1;
    }
    SetHandleInformation(read_pipe, HANDLE_FLAG_INHERIT, 0);

    SECURITY_ATTRIBUTES null_sa{};
    null_sa.nLength = sizeof(null_sa);
    null_sa.bInheritHandle = TRUE;
    HANDLE null_input = CreateFileW(L"NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, &null_sa, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);

    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    startup.dwFlags = STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW;
    startup.wShowWindow = SW_HIDE;
    startup.hStdOutput = write_pipe;
    startup.hStdError = write_pipe;
    startup.hStdInput = null_input == INVALID_HANDLE_VALUE ? nullptr : null_input;

    PROCESS_INFORMATION process{};
    std::wstring cmdline = L"cmd.exe /d /s /c \"" + widen(command) + L"\"";
    std::wstring cwd = working_directory.empty() ? std::wstring() : working_directory.wstring();
    const wchar_t* cwd_ptr = cwd.empty() ? nullptr : cwd.c_str();

    BOOL started = CreateProcessW(nullptr, cmdline.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW, nullptr, cwd_ptr, &startup, &process);
    CloseHandle(write_pipe);
    if (null_input != INVALID_HANDLE_VALUE) {
        CloseHandle(null_input);
    }
    if (!started) {
        CloseHandle(read_pipe);
        if (on_output) {
            on_output("Could not start the command. Make sure the tool is installed and on PATH.");
        }
        return -1;
    }

    std::string pending;
    std::array<char, 4096> buffer{};
    DWORD read = 0;
    while (ReadFile(read_pipe, buffer.data(), static_cast<DWORD>(buffer.size()), &read, nullptr) && read > 0) {
        pending += narrow_console(buffer.data(), static_cast<int>(read));
        size_t pos = 0;
        while ((pos = pending.find('\n')) != std::string::npos) {
            std::string line = pending.substr(0, pos);
            if (!line.empty() && line.back() == '\r') {
                line.pop_back();
            }
            pending.erase(0, pos + 1);
            if (on_output) {
                on_output(line);
            }
        }
    }
    if (!pending.empty()) {
        if (on_output) {
            on_output(pending);
        }
    }

    WaitForSingleObject(process.hProcess, INFINITE);
    DWORD exit_code = 0;
    GetExitCodeProcess(process.hProcess, &exit_code);
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    CloseHandle(read_pipe);
    return static_cast<int>(exit_code);
}
#else
int run_command_streaming(const std::string& command, const std::filesystem::path& working_directory,
                          const std::function<void(const std::string&)>& on_output)
{
    std::string full = "cd \"" + working_directory.string() + "\" && (" + command + ") 2>&1";
    FILE* pipe = popen(full.c_str(), "r");
    if (!pipe) {
        if (on_output) {
            on_output("Could not start the command. Make sure the tool is installed and on PATH.");
        }
        return -1;
    }
    std::array<char, 4096> buffer{};
    while (fgets(buffer.data(), static_cast<int>(buffer.size()), pipe)) {
        std::string line(buffer.data());
        while (!line.empty() && (line.back() == '\n' || line.back() == '\r')) {
            line.pop_back();
        }
        if (on_output) {
            on_output(line);
        }
    }
    int status = pclose(pipe);
    if (status == -1) {
        return -1;
    }
    if (WIFEXITED(status)) {
        return WEXITSTATUS(status);
    }
    return status;
}
#endif
