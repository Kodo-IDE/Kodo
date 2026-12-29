// Licensed under GPL-v3.0

#include "Files/ExplorerOps.h"

#include "Infrastructure/Paths.h"

#include <cctype>
#include <string>
#include <system_error>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <shellapi.h>
#endif

namespace {

std::string lower_text(const std::string& text)
{
    std::string out = text;
    for (char& c : out) {
        c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    }
    return out;
}

std::string file_name_text(const std::filesystem::path& path)
{
    std::filesystem::path name = path.filename();
    if (name.empty()) {
        name = path;
    }
    return path_to_utf8(name);
}

}

std::string explorer_norm_key(const std::filesystem::path& path)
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

bool explorer_same_path(const std::filesystem::path& a, const std::filesystem::path& b)
{
    if (a.empty() || b.empty()) {
        return false;
    }
    return explorer_norm_key(a) == explorer_norm_key(b);
}

bool explorer_path_within(const std::filesystem::path& child, const std::filesystem::path& parent)
{
    const std::string ck = explorer_norm_key(child);
    const std::string pk = explorer_norm_key(parent);
    if (ck.empty() || pk.empty()) {
        return false;
    }
    if (ck == pk) {
        return true;
    }
    if (pk.back() == '/') {
        return ck.starts_with(pk);
    }
    return ck.size() > pk.size() && ck.starts_with(pk) && ck[pk.size()] == '/';
}

bool explorer_valid_name(const std::string& name)
{
    if (name.empty() || name == "." || name == "..") {
        return false;
    }
    for (char ch : name) {
        const unsigned char c = static_cast<unsigned char>(ch);
        if (c < 0x20) {
            return false;
        }
        if (ch == '/' || ch == '\\' || ch == ':' || ch == '*' || ch == '?' || ch == '"' || ch == '<' || ch == '>' || ch == '|') {
            return false;
        }
    }
    const char last = name.back();
    return last != ' ' && last != '.';
}

std::filesystem::path explorer_unique_child(const std::filesystem::path& dir, const std::string& base, const std::string& ext)
{
    for (int index = 1; index < 10000; ++index) {
        const std::string name = index == 1 ? base + ext : base + " (" + std::to_string(index) + ")" + ext;
        const std::filesystem::path candidate = dir / path_from_utf8(name);
        std::error_code ec;
        if (!std::filesystem::exists(candidate, ec)) {
            return candidate;
        }
    }
    return dir / path_from_utf8(base + " (copy)" + ext);
}

bool explorer_move_path(const std::filesystem::path& source, const std::filesystem::path& dest, std::string& error)
{
    std::error_code ec;
    const bool case_only = explorer_norm_key(source) == explorer_norm_key(dest) && file_name_text(source) != file_name_text(dest);
    if (case_only) {
        std::filesystem::path temp = source.parent_path() / path_from_utf8(file_name_text(source) + ".kodo-rename-tmp");
        int suffix = 2;
        while (std::filesystem::exists(temp, ec)) {
            temp = source.parent_path() / path_from_utf8(file_name_text(source) + ".kodo-rename-tmp" + std::to_string(suffix++));
        }
        std::filesystem::rename(source, temp, ec);
        if (ec) {
            error = ec.message();
            return false;
        }
        std::filesystem::rename(temp, dest, ec);
        if (ec) {
            std::error_code rollback;
            std::filesystem::rename(temp, source, rollback);
            error = ec.message();
            return false;
        }
        return true;
    }

    std::error_code exists_ec;
    const bool dest_existed = std::filesystem::exists(dest, exists_ec);
    std::filesystem::rename(source, dest, ec);
    if (!ec) {
        return true;
    }

    std::error_code kind_ec;
    std::error_code copy_ec;
    if (std::filesystem::is_directory(source, kind_ec)) {
        std::filesystem::copy(source, dest, std::filesystem::copy_options::recursive, copy_ec);
    } else {
        std::filesystem::copy_file(source, dest, std::filesystem::copy_options::none, copy_ec);
    }
    if (copy_ec) {
        if (!dest_existed && copy_ec != std::errc::file_exists) {
            std::error_code cleanup_ec;
            std::filesystem::remove_all(dest, cleanup_ec);
        }
        error = copy_ec.message();
        return false;
    }
    std::error_code remove_ec;
    std::filesystem::remove_all(source, remove_ec);
    if (remove_ec) {
        error = remove_ec.message();
        return false;
    }
    return true;
}

bool explorer_copy_path(const std::filesystem::path& source, const std::filesystem::path& dest, std::string& error)
{
    std::error_code exists_ec;
    const bool dest_existed = std::filesystem::exists(dest, exists_ec);
    std::error_code ec;
    std::error_code kind_ec;
    if (std::filesystem::is_directory(source, kind_ec)) {
        std::filesystem::copy(source, dest, std::filesystem::copy_options::recursive, ec);
    } else {
        std::filesystem::copy_file(source, dest, std::filesystem::copy_options::none, ec);
    }
    if (ec) {
        if (!dest_existed && ec != std::errc::file_exists) {
            std::error_code cleanup_ec;
            std::filesystem::remove_all(dest, cleanup_ec);
        }
        error = ec.message();
        return false;
    }
    return true;
}

bool explorer_delete_path(const std::filesystem::path& target, std::string& error)
{
#ifdef _WIN32
    const std::wstring wide = target.wstring();
    std::vector<wchar_t> from(wide.begin(), wide.end());
    from.push_back(L'\0');
    from.push_back(L'\0');
    SHFILEOPSTRUCTW op{};
    op.wFunc = FO_DELETE;
    op.pFrom = from.data();
    op.fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI;
    const int result = SHFileOperationW(&op);
    if (result != 0) {
        error = "Windows error " + std::to_string(result);
        return false;
    }
    if (op.fAnyOperationsAborted) {
        error = "Delete was cancelled";
        return false;
    }
    return true;
#else
    std::error_code ec;
    std::filesystem::remove_all(target, ec);
    if (ec) {
        error = ec.message();
        return false;
    }
    return true;
#endif
}
