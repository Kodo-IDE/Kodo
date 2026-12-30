// Licensed under GPL-v3.0

#pragma once

#include "Infrastructure/Paths.h"
#include "mainwindow.h"

#include <filesystem>
#include <string>

struct FileStats {
    int lines = 0;
    int words = 0;
    int chars = 0;
};

std::string file_breadcrumb(const std::filesystem::path& path);
std::string file_tab_icon(const std::filesystem::path& path);
std::string file_kind_label(const std::filesystem::path& path);
std::string detect_line_ending(const std::string& text);
bool is_plain_text_file(const std::filesystem::path& path);
bool is_image_file(const std::filesystem::path& path);
bool is_binary_file(const std::filesystem::path& path);
bool has_wide_text_bom(const std::filesystem::path& path);
std::string detect_indentation(const std::string& text);
FileStats compute_file_stats(const std::string& text);
bool write_text_file(const std::filesystem::path& path, const std::string& text);

std::filesystem::path pick_file_to_open(void* owner_window);
std::filesystem::path pick_folder_to_open(void* owner_window);
std::filesystem::path pick_file_to_save(void* owner_window, const std::string& suggested_name);

void recent_wire(MainWindow& win);
bool recent_add(MainWindow& win, const std::filesystem::path& path);
std::filesystem::path recent_path_at(int index);
void recent_toggle_pin(MainWindow& win, int index);
void recent_remove(MainWindow& win, int index);
void recent_clear(MainWindow& win);
