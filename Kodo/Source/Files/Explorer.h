// Licensed under GPL-v3.0

#pragma once

#include <filesystem>
#include <string>
#include <vector>

struct ExplorerEntry {
    std::string name;
    std::string icon;
    unsigned color = 0x9da5b4;
    int depth = 0;
    bool is_directory = false;
    bool expanded = false;
    std::filesystem::path path;
};

std::filesystem::path explorer_root();
bool explorer_has_root();
void explorer_open_root(const std::filesystem::path& root);
void explorer_close_root();
void explorer_refresh();
std::vector<ExplorerEntry> explorer_entries();
bool explorer_toggle_at(size_t index);
bool explorer_expand_path(const std::filesystem::path& dir);
void explorer_collapse_all();
