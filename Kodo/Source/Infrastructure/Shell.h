// Licensed under GPL-v3.0

#pragma once

#include <filesystem>
#include <string>

bool shell_copy_text(void* owner_window, const std::string& text);
bool shell_reveal_path(void* owner_window, const std::filesystem::path& target, bool select);
bool shell_open_terminal(void* owner_window, const std::filesystem::path& dir);
bool shell_confirm(void* owner_window, const std::string& message, const std::string& title);
