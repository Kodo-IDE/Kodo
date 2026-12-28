// Licensed under GPL-v3.0

#pragma once

#include <filesystem>
#include <string>

struct ProjectInfo {
    bool found = false;
    std::filesystem::path file;
    std::filesystem::path root;
    std::string kind;
    std::string name;
    std::string badge;
    std::string build_command;
    std::string run_command;
};

ProjectInfo find_project(const std::filesystem::path& workspace, const std::filesystem::path& current_file);
