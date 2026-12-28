// Licensed under GPL-v3.0
// ---
//
// TO DO (Hook Up Buttons):
// Insight
// Atlas
// LSP's
// Terminal
// Integrations (DRPC / Git)
// Updates / Auto Updates
// Accessibility
// Privacy / Data Tracking
// Dev Options
// Maintenance buttons
// Help
// About
// Finish Shortcuts
//
// ---
#pragma once

#include <filesystem>
#include <map>
#include <set>
#include <string>

struct AppSettings {
    std::string theme = "Dark";
    std::string accent_mode = "kodo";
    std::string custom_accent = "#8C00FF";

    bool word_wrap = false;
    bool minimap = true;
    bool sticky_scroll = true;
    int sticky_scroll_lines = 5;
    bool quick_actions = true;
    int tab_size = 4;
    bool insert_spaces = true;
    bool auto_detect_indentation = true;
    bool smart_syntax = true;
    int editor_font_size = 14;
    std::string editor_font_family = "Default";

    bool autosave = false;
    bool restore_session = false;
    bool confirm_close = true;
    bool status_full_path = true;

    std::string terminal_shell = "PowerShell";
    int terminal_scrollback = 5000;

    bool discord_rpc = true;
    bool git_scm = true;

    bool auto_update_app = true;
    bool auto_update_app_bg = false;
    bool auto_update_ext = false;
    bool auto_update_ext_bg = false;

    bool perf_mode = false;
    bool news_disabled = false;
    bool whats_new_disabled = false;
    bool debounce_search = false;

    bool screen_reader = true;
    bool reduce_motion = false;
    bool large_text = false;

    bool data_tracking = true;

    std::string user_name;
    std::string user_country;
    int user_hemisphere = 0;
    std::string user_timezone;

    bool dev_options = false;
    bool verbose_logging = false;
    bool runtime_metrics = false;
    int slow_stage = 0;
    bool insight_skip = false;

    bool insight_enabled = true;
    bool insight_learning = true;
    bool insight_code = true;
    bool insight_dead_code = false;
    bool insight_error_detection = false;
    std::string insight_blacklist = ".txt,.md";
    std::string insight_dead_blacklist;

    bool lsp_enabled = true;
    bool lsp_diagnostics = true;
    bool lsp_highlights = true;
    bool lsp_semantic = false;
    bool lsp_completion = true;
    bool lsp_hover = true;
    bool lsp_signature = true;
    bool lsp_inlay = true;
    bool lsp_folding = true;
    bool lsp_auto_install = false;

    bool atlas_grid = true;
    bool atlas_reveal_active = false;
    int atlas_auto_expand = 1;
    int atlas_explore_depth = 1;
    bool atlas_structure = true;
    bool atlas_references = true;
    bool atlas_calls = true;
    bool atlas_dependencies = true;
    bool atlas_tips = true;
    bool atlas_legend = true;
    bool atlas_confirm_rebuild = false;

    std::string last_file;

    std::map<std::string, std::string> custom_keybinds;
    std::set<std::string> disabled_keybinds;
};

AppSettings& app_settings();
std::filesystem::path settings_dir();
std::filesystem::path settings_file();
std::filesystem::path settings_backup_file();
void settings_load();
void settings_save();
bool settings_parse_hex(const std::string& hex, unsigned& rgb);
