// Licensed under GPL-v3.0

#pragma once

#include <filesystem>
#include <string>

std::string explorer_norm_key(const std::filesystem::path& path);
bool explorer_same_path(const std::filesystem::path& a, const std::filesystem::path& b);
bool explorer_path_within(const std::filesystem::path& child, const std::filesystem::path& parent);
bool explorer_valid_name(const std::string& name);
std::filesystem::path explorer_unique_child(const std::filesystem::path& dir, const std::string& base, const std::string& ext);
bool explorer_move_path(const std::filesystem::path& source, const std::filesystem::path& dest, std::string& error);
bool explorer_copy_path(const std::filesystem::path& source, const std::filesystem::path& dest, std::string& error);
bool explorer_delete_path(const std::filesystem::path& target, std::string& error);
