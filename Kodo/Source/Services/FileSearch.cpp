// Licensed under GPL-v3.0

#include "Services/FileSearch.h"

#include "Infrastructure/Paths.h"

#include <cctype>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <string>
#include <utility>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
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

bool skip_search_entry(const std::filesystem::path& path, const std::string& name)
{
    if (name == ".git" || name == "node_modules" || name == ".vs" || name == "__pycache__" || name == ".venv") {
        return true;
    }
#ifdef _WIN32
    const DWORD attrs = GetFileAttributesW(path.wstring().c_str());
    if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & (FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM))) {
        return true;
    }
#else
    (void)path;
#endif
    return false;
}

}

SearchOutcome search_folder(
    const std::filesystem::path& scope,
    const std::string& query,
    const std::string& scope_name,
    const std::function<bool()>& cancelled)
{
    SearchOutcome outcome;
    const std::string needle = lower_text(query);
    if (needle.empty()) {
        outcome.count_text = "Type to search in " + scope_name;
        return outcome;
    }

    const size_t max_results = 200;
    const size_t max_files = 3000;
    const size_t max_file_bytes = 512 * 1024;
    size_t visited_files = 0;

    std::error_code ec;
    std::filesystem::recursive_directory_iterator it(scope, std::filesystem::directory_options::skip_permission_denied, ec);
    const std::filesystem::recursive_directory_iterator end;
    for (; !ec && it != end && outcome.results.size() < max_results && visited_files < max_files; it.increment(ec)) {
        if (cancelled()) {
            return SearchOutcome{};
        }
        const std::filesystem::directory_entry& entry = *it;
        const std::string name = file_name_text(entry.path());
        if (name.empty()) {
            continue;
        }
        std::error_code kind_ec;
        if (entry.is_directory(kind_ec)) {
            if (skip_search_entry(entry.path(), name)) {
                it.disable_recursion_pending();
            }
            continue;
        }
        if (!entry.is_regular_file(kind_ec)) {
            continue;
        }
        if (skip_search_entry(entry.path(), name)) {
            continue;
        }
        const std::uintmax_t size = entry.file_size(kind_ec);
        if (kind_ec || size > max_file_bytes) {
            continue;
        }
        ++visited_files;

        std::ifstream in(entry.path(), std::ios::binary);
        if (!in) {
            continue;
        }
        std::string text((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
        if (text.find('\0') != std::string::npos) {
            continue;
        }

        std::string relative_text = path_to_utf8(entry.path().parent_path().lexically_relative(scope));
        if (relative_text == ".") {
            relative_text.clear();
        }
        for (char& c : relative_text) {
            if (c == '\\') {
                c = '/';
            }
        }

        size_t line_start = 0;
        int line_number = 1;
        int file_matches = 0;
        while (line_start <= text.size() && file_matches < 5 && outcome.results.size() < max_results) {
            if (cancelled()) {
                return SearchOutcome{};
            }
            size_t line_end = text.find('\n', line_start);
            if (line_end == std::string::npos) {
                line_end = text.size();
            }
            size_t content_end = line_end;
            if (content_end > line_start && text[content_end - 1] == '\r') {
                --content_end;
            }
            const std::string line_text = text.substr(line_start, content_end - line_start);
            if (lower_text(line_text).find(needle) != std::string::npos) {
                std::string preview = trim_text(line_text);
                if (preview.size() > 140) {
                    preview.resize(140);
                    preview += "...";
                }
                if (preview.empty()) {
                    preview = line_text;
                }
                SearchResultItem item;
                item.path = entry.path();
                item.name = name;
                item.location = relative_text.empty()
                    ? "line " + std::to_string(line_number)
                    : relative_text + " : " + std::to_string(line_number);
                item.preview = preview;
                item.line_offset = static_cast<int>(line_start);
                outcome.results.push_back(std::move(item));
                ++file_matches;
            }
            if (line_end >= text.size()) {
                break;
            }
            line_start = line_end + 1;
            ++line_number;
        }
    }

    if (outcome.results.empty()) {
        outcome.count_text = "No matches in " + scope_name;
    } else if (outcome.results.size() >= max_results) {
        outcome.count_text = "Showing first 200 matches";
    } else {
        const size_t count = outcome.results.size();
        outcome.count_text = std::to_string(count) + (count == 1 ? " match in " : " matches in ") + scope_name;
    }
    return outcome;
}
