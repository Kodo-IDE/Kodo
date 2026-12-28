// Licensed under GPL-v3.0

#pragma once

#include <filesystem>
#include <functional>
#include <string>

int run_command_streaming(const std::string& command, const std::filesystem::path& working_directory,
                          const std::function<void(const std::string&)>& on_output);
