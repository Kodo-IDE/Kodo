// Licensed under GPL-v3.0

#pragma once

#include <filesystem>
#include <string>

std::string path_to_utf8(const std::filesystem::path& path);
std::filesystem::path path_from_utf8(const std::string& text);
