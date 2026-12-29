// Licensed under GPL-v3.0

#pragma once

#include <filesystem>
#include <string>

struct FileIcon {
    std::string text;
    unsigned rgb = 0x9da5b4;
};

FileIcon file_icon_for(const std::filesystem::path& path, bool is_directory, bool expanded);
