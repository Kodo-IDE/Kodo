// Licensed under GPL-v3.0

#pragma once

#include <filesystem>
#include <functional>
#include <string>
#include <vector>

struct SearchResultItem {
    std::filesystem::path path;
    std::string name;
    std::string location;
    std::string preview;
    int line_offset = 0;
};

struct SearchOutcome {
    std::vector<SearchResultItem> results;
    std::string count_text;
};

SearchOutcome search_folder(
    const std::filesystem::path& scope,
    const std::string& query,
    const std::string& scope_name,
    const std::function<bool()>& cancelled);
