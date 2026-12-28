// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Files/Files.h"
#include "Services/Settings.h"
#include "Services/Welcome.h"
#include "mainwindow.h"

#include <slint.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cmath>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <string>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <shellapi.h>
#endif

void home_refresh(const slint::ComponentWeakHandle<MainWindow>& weak);

namespace {

const char* kFontChoices[] = {
    "Default", "Cascadia Code", "Consolas", "JetBrains Mono", "Fira Code", "Source Code Pro",
    "Iosevka", "Hack", "Menlo", "SF Mono", "DejaVu Sans Mono", "Ubuntu Mono", "Liberation Mono",
    "Noto Sans Mono", "Courier New"
};

const char* kShellChoices[] = { "PowerShell", "Command Prompt" };

std::string lower(const std::string& text)
{
    std::string out = text;
    std::transform(out.begin(), out.end(), out.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return out;
}

std::string upper(const std::string& text)
{
    std::string out = text;
    std::transform(out.begin(), out.end(), out.begin(), [](unsigned char c) { return static_cast<char>(std::toupper(c)); });
    return out;
}

bool parse_bool(const std::string& value)
{
    return value == "true" || value == "1";
}

int parse_int(const std::string& value, int fallback)
{
    try {
        return std::stoi(value);
    } catch (...) {
        return fallback;
    }
}

std::string strip_hex(const std::string& value)
{
    std::string out;
    for (char c : value) {
        if (c != '#' && !std::isspace(static_cast<unsigned char>(c))) {
            out += c;
        }
    }
    return upper(out);
}

int font_index_for(const std::string& family)
{
    for (size_t i = 0; i < sizeof(kFontChoices) / sizeof(kFontChoices[0]); ++i) {
        if (lower(kFontChoices[i]) == lower(family)) {
            return static_cast<int>(i);
        }
    }
    return 0;
}

slint::SharedString font_family_for(int index)
{
    if (index < 0 || index >= static_cast<int>(sizeof(kFontChoices) / sizeof(kFontChoices[0]))) {
        return "Cascadia Code";
    }
    if (index == 0) {
        return "Cascadia Code";
    }
    return slint::SharedString(kFontChoices[index]);
}

struct KeybindDef {
    const char* id;
    const char* label;
    const char* gesture;
};

const KeybindDef kKeybinds[] = {
    { "home", "Go to Home", "Ctrl+H" },
    { "settings", "Open Settings", "Ctrl+," },
    { "save", "Save", "Ctrl+S" },
    { "open", "Open file", "Ctrl+O" },
    { "close", "Close tab", "Ctrl+W" },
    { "fullscreen", "Toggle full screen", "F11" },
};

std::string trim_text(const std::string& text)
{
    size_t start = text.find_first_not_of(" \t\r\n");
    if (start == std::string::npos) {
        return "";
    }
    size_t end = text.find_last_not_of(" \t\r\n");
    return text.substr(start, end - start + 1);
}

std::string normalize_gesture(const std::string& raw)
{
    bool ctrl = false;
    bool shift = false;
    bool alt = false;
    bool meta = false;
    std::string key;
    size_t pos = 0;
    while (pos <= raw.size()) {
        size_t plus = raw.find('+', pos);
        std::string token = trim_text(raw.substr(pos, plus == std::string::npos ? std::string::npos : plus - pos));
        std::string low = lower(token);
        if (low == "ctrl" || low == "control") ctrl = true;
        else if (low == "shift") shift = true;
        else if (low == "alt") alt = true;
        else if (low == "meta" || low == "win") meta = true;
        else if (!token.empty()) key = token;
        if (plus == std::string::npos) {
            break;
        }
        pos = plus + 1;
    }
    if (key.empty()) {
        return "";
    }
    if (key.size() == 1) {
        key[0] = static_cast<char>(std::toupper(static_cast<unsigned char>(key[0])));
    } else if (lower(key) == "escape" || lower(key) == "esc") {
        key = "Escape";
    } else if (lower(key) == "space") {
        key = "Space";
    } else if (key.size() <= 3 && (key[0] == 'f' || key[0] == 'F') && std::isdigit(static_cast<unsigned char>(key[1]))) {
        key[0] = 'F';
    }
    std::string out;
    if (ctrl) out += "Ctrl+";
    if (shift) out += "Shift+";
    if (alt) out += "Alt+";
    if (meta) out += "Meta+";
    out += key;
    return out;
}

std::string effective_gesture(const std::string& id)
{
    const AppSettings& s = app_settings();
    auto it = s.custom_keybinds.find(id);
    if (it != s.custom_keybinds.end()) {
        return it->second;
    }
    for (const KeybindDef& def : kKeybinds) {
        if (id == def.id) {
            return def.gesture;
        }
    }
    return "";
}

std::string label_for_keybind(const std::string& id)
{
    for (const KeybindDef& def : kKeybinds) {
        if (id == def.id) {
            return def.label;
        }
    }
    return id;
}

slint::Color rgb_color(unsigned rgb)
{
    return slint::Color::from_argb_encoded(0xFF000000u | rgb);
}

void hsv_to_rgb(double h, double s, double v, unsigned& rgb)
{
    h = std::fmod(h, 360.0);
    if (h < 0) h += 360.0;
    if (s <= 0.0) {
        unsigned c = static_cast<unsigned>(std::clamp(v, 0.0, 1.0) * 255.0 + 0.5);
        rgb = (c << 16) | (c << 8) | c;
        return;
    }
    double c = v * s;
    double x = c * (1.0 - std::fabs(std::fmod(h / 60.0, 2.0) - 1.0));
    double m = v - c;
    double r = 0, g = 0, b = 0;
    if (h < 60) { r = c; g = x; }
    else if (h < 120) { r = x; g = c; }
    else if (h < 180) { g = c; b = x; }
    else if (h < 240) { g = x; b = c; }
    else if (h < 300) { r = x; b = c; }
    else { r = c; b = x; }
    unsigned rr = static_cast<unsigned>(std::clamp((r + m) * 255.0 + 0.5, 0.0, 255.0));
    unsigned gg = static_cast<unsigned>(std::clamp((g + m) * 255.0 + 0.5, 0.0, 255.0));
    unsigned bb = static_cast<unsigned>(std::clamp((b + m) * 255.0 + 0.5, 0.0, 255.0));
    rgb = (rr << 16) | (gg << 8) | bb;
}

void rgb_to_hsv(unsigned rgb, double& h, double& s, double& v)
{
    double r = ((rgb >> 16) & 0xFF) / 255.0;
    double g = ((rgb >> 8) & 0xFF) / 255.0;
    double b = (rgb & 0xFF) / 255.0;
    double max = std::max(r, std::max(g, b));
    double min = std::min(r, std::min(g, b));
    double delta = max - min;
    v = max;
    s = max == 0.0 ? 0.0 : delta / max;
    if (delta == 0.0) {
        h = 0.0;
    } else if (max == r) {
        h = 60.0 * std::fmod((g - b) / delta, 6.0);
    } else if (max == g) {
        h = 60.0 * (((b - r) / delta) + 2.0);
    } else {
        h = 60.0 * (((r - g) / delta) + 4.0);
    }
    if (h < 0.0) h += 360.0;
}

std::string hex_from_rgb(unsigned rgb)
{
    static const char* digits = "0123456789ABCDEF";
    std::string out = "#";
    out += digits[(rgb >> 20) & 0xF];
    out += digits[(rgb >> 16) & 0xF];
    out += digits[(rgb >> 12) & 0xF];
    out += digits[(rgb >> 8) & 0xF];
    out += digits[(rgb >> 4) & 0xF];
    out += digits[rgb & 0xF];
    return out;
}

void push_keybind_rows(MainWindow& win)
{
    const AppSettings& s = app_settings();
    auto rows = std::make_shared<slint::VectorModel<KeybindRow>>();
    for (const KeybindDef& def : kKeybinds) {
        KeybindRow row;
        row.id = slint::SharedString(def.id);
        row.label = slint::SharedString(def.label);
        row.gesture = slint::SharedString(effective_gesture(def.id).c_str());
        row.custom = s.custom_keybinds.find(def.id) != s.custom_keybinds.end();
        row.enabled = s.disabled_keybinds.find(def.id) == s.disabled_keybinds.end();
        rows->push_back(row);
    }
    win.global<SettingsState>().set_keybind_rows(rows);
}

static std::optional<slint::ComponentHandle<AccentDialog>> g_accent_dialog;
static std::atomic<int> search_generation{0};

unsigned read_registry_dword(HKEY root, const wchar_t* subkey, const wchar_t* name, unsigned fallback)
{
#ifdef _WIN32
    DWORD value = 0;
    DWORD size = sizeof(value);
    if (RegGetValueW(root, subkey, name, RRF_RT_REG_DWORD, nullptr, &value, &size) == ERROR_SUCCESS) {
        return static_cast<unsigned>(value);
    }
#else
    (void)root;
    (void)subkey;
    (void)name;
#endif
    return fallback;
}

bool system_uses_light_theme()
{
#ifdef _WIN32
    unsigned value = read_registry_dword(HKEY_CURRENT_USER,
                                          L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
                                          L"AppsUseLightTheme", 0);
    return value != 0;
#else
    return false;
#endif
}

unsigned system_accent_rgb()
{
#ifdef _WIN32
    unsigned abgr = read_registry_dword(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\DWM", L"AccentColor", 0);
    if (abgr != 0) {
        unsigned r = abgr & 0xFF;
        unsigned g = (abgr >> 8) & 0xFF;
        unsigned b = (abgr >> 16) & 0xFF;
        return (r << 16) | (g << 8) | b;
    }
#endif
    return 0x0078D4;
}

unsigned effective_accent_rgb(const AppSettings& s)
{
    if (s.theme == "Light" || (s.theme == "System" && system_uses_light_theme())) {
        if (s.accent_mode == "custom") {
            unsigned rgb = 0;
            if (settings_parse_hex("#" + strip_hex(s.custom_accent), rgb)) {
                return rgb;
            }
        }
        return 0x8C00FF;
    }
    if (s.accent_mode == "windows") {
        return system_accent_rgb();
    }
    if (s.accent_mode == "custom") {
        unsigned rgb = 0;
        if (settings_parse_hex("#" + strip_hex(s.custom_accent), rgb)) {
            return rgb;
        }
    }
    return 0x8C00FF;
}

unsigned accent_foreground_rgb(unsigned rgb)
{
    auto lin = [](unsigned channel) {
        double s = channel / 255.0;
        return s <= 0.04045 ? s / 12.92 : std::pow((s + 0.055) / 1.055, 2.4);
    };
    double luminance = 0.2126 * lin((rgb >> 16) & 0xFF) + 0.7152 * lin((rgb >> 8) & 0xFF) + 0.0722 * lin(rgb & 0xFF);
    double white_contrast = 1.05 / (luminance + 0.05);
    double black_contrast = (luminance + 0.05) / 0.05;
    return white_contrast >= black_contrast ? 0xFFFFFF : 0x000000;
}

unsigned lighten(unsigned rgb, double amount)
{
    unsigned r = (rgb >> 16) & 0xFF;
    unsigned g = (rgb >> 8) & 0xFF;
    unsigned b = rgb & 0xFF;
    r = static_cast<unsigned>(std::min(255.0, r + (255 - r) * amount));
    g = static_cast<unsigned>(std::min(255.0, g + (255 - g) * amount));
    b = static_cast<unsigned>(std::min(255.0, b + (255 - b) * amount));
    return (r << 16) | (g << 8) | b;
}

void apply_palette(MainWindow& win)
{
    const AppSettings& s = app_settings();
    const auto& palette = win.global<Palette>();

    const bool light = s.theme == "Light" || (s.theme == "System" && system_uses_light_theme());
    unsigned accent = effective_accent_rgb(s);

    palette.set_accent(slint::Color::from_argb_encoded(0xFF000000u | accent));
    palette.set_accent_foreground(slint::Color::from_argb_encoded(0xFF000000u | accent_foreground_rgb(accent)));
    palette.set_accent_hover(slint::Color::from_argb_encoded(0xFF000000u | lighten(accent, 0.12)));

    if (light) {
        palette.set_window_bg(slint::Color::from_argb_encoded(0xFFF3F3F3u));
        palette.set_chrome_bg(slint::Color::from_argb_encoded(0xFFFFFFFFu));
        palette.set_surface(slint::Color::from_argb_encoded(0xFFE3E8F1u));
        palette.set_card(slint::Color::from_argb_encoded(0xFFF7F9FCu));
        palette.set_hover(slint::Color::from_argb_encoded(0xFFD5DDE9u));
        palette.set_border(slint::Color::from_argb_encoded(0xFFD7DCE5u));
        palette.set_text(slint::Color::from_argb_encoded(0xFF202124u));
        palette.set_muted(slint::Color::from_argb_encoded(0xFF5F6B7Au));
        palette.set_check_border(slint::Color::from_argb_encoded(0xFF8A8A8Au));
        palette.set_selection(slint::Color::from_argb_encoded(0xFFBBD7FFu));
    } else {
        palette.set_window_bg(slint::Color::from_argb_encoded(0xFF1E1E1Eu));
        palette.set_chrome_bg(slint::Color::from_argb_encoded(0xFF181818u));
        palette.set_surface(slint::Color::from_argb_encoded(0xFF252526u));
        palette.set_card(slint::Color::from_argb_encoded(0xFF252526u));
        palette.set_hover(slint::Color::from_argb_encoded(0xFF343434u));
        palette.set_border(slint::Color::from_argb_encoded(0xFF2B2B2Bu));
        palette.set_text(slint::Color::from_argb_encoded(0xFFF4F4F4u));
        palette.set_muted(slint::Color::from_argb_encoded(0xFFA0A0A0u));
        palette.set_check_border(slint::Color::from_argb_encoded(0xFF7A7A7Au));
        palette.set_selection(slint::Color::from_argb_encoded(0xFF264F78u));
    }
}

void apply_editor_settings(MainWindow& win)
{
    const AppSettings& s = app_settings();
    const int size = std::clamp(s.editor_font_size, 8, 32);
    const int shown = s.large_text ? static_cast<int>(size * 1.3 + 0.5) : size;
    win.set_editor_font_size(shown);
    win.set_word_wrap(s.word_wrap);
    win.set_editor_font_family(font_family_for(font_index_for(s.editor_font_family)));
    win.set_status_full_path(s.status_full_path);
    win.set_show_minimap(s.minimap);
    win.set_sticky_scroll(s.sticky_scroll);
    win.set_show_quick_actions(s.quick_actions);
    win.set_editor_use_spaces(s.insert_spaces);
    win.set_editor_tab_char("\t");
    if (s.insert_spaces) {
        win.set_editor_tab_text(slint::SharedString(std::string(static_cast<size_t>(std::clamp(s.tab_size, 2, 8)), ' ').c_str()));
    } else {
        win.set_editor_tab_text("\t");
    }
    if (!s.sticky_scroll) {
        win.set_sticky_text("");
    }
}

void sync_state(MainWindow& win)
{
    const AppSettings& s = app_settings();
    const auto& g = win.global<SettingsState>();

    g.set_theme(slint::SharedString(s.theme.c_str()));
    g.set_accent_mode(slint::SharedString(s.accent_mode.c_str()));
    g.set_custom_accent(slint::SharedString(("#" + strip_hex(s.custom_accent)).c_str()));

    g.set_word_wrap(s.word_wrap);
    g.set_minimap(s.minimap);
    g.set_sticky_scroll(s.sticky_scroll);
    g.set_sticky_scroll_index(std::clamp(s.sticky_scroll_lines, 1, 5) - 1);
    g.set_quick_actions(s.quick_actions);
    int tab_index = 1;
    if (s.insert_spaces) {
        tab_index = s.tab_size == 2 ? 0 : (s.tab_size == 8 ? 2 : 1);
    } else {
        tab_index = 3;
    }
    g.set_tab_index(tab_index);
    g.set_auto_detect_indentation(s.auto_detect_indentation);
    g.set_smart_syntax(s.smart_syntax);
    g.set_editor_font_size(std::clamp(s.editor_font_size, 8, 32));
    g.set_font_index(font_index_for(s.editor_font_family));
    g.set_large_text(s.large_text);

    g.set_autosave(s.autosave);
    g.set_restore_session(s.restore_session);
    g.set_confirm_close(s.confirm_close);
    g.set_status_full_path(s.status_full_path);

    int shell_index = 0;
    for (size_t i = 0; i < sizeof(kShellChoices) / sizeof(kShellChoices[0]); ++i) {
        if (lower(kShellChoices[i]) == lower(s.terminal_shell)) {
            shell_index = static_cast<int>(i);
        }
    }
    g.set_shell_index(shell_index);
    g.set_terminal_scrollback(std::clamp(s.terminal_scrollback, 200, 200000));
    g.set_terminal_scrollback_text(slint::SharedString(std::to_string(std::clamp(s.terminal_scrollback, 200, 200000)).c_str()));

    g.set_discord_rpc(s.discord_rpc);
    g.set_git_scm(s.git_scm);

    g.set_auto_update_app(s.auto_update_app);
    g.set_auto_update_app_bg(s.auto_update_app_bg);
    g.set_auto_update_ext(s.auto_update_ext);
    g.set_auto_update_ext_bg(s.auto_update_ext_bg);

    g.set_perf_mode(s.perf_mode);
    g.set_news_disabled(s.news_disabled);
    g.set_whats_new_disabled(s.whats_new_disabled);
    g.set_debounce_search(s.debounce_search);

    g.set_screen_reader(s.screen_reader);
    g.set_reduce_motion(s.reduce_motion);
    g.set_data_tracking(s.data_tracking);

    g.set_user_name(slint::SharedString(s.user_name.c_str()));
    g.set_user_country(slint::SharedString(s.user_country.c_str()));
    g.set_hemisphere_index(std::clamp(s.user_hemisphere, 0, 2));
    g.set_user_timezone(slint::SharedString(s.user_timezone.c_str()));

    g.set_dev_options(s.dev_options);
    g.set_verbose_logging(s.verbose_logging);
    g.set_runtime_metrics(s.runtime_metrics);
    g.set_slow_stage(slint::SharedString(std::to_string(std::max(0, s.slow_stage)).c_str()));

    g.set_insight_enabled(s.insight_enabled);
    g.set_insight_learning(s.insight_learning);
    g.set_insight_code(s.insight_code);
    g.set_insight_dead_code(s.insight_dead_code);
    g.set_insight_error_detection(s.insight_error_detection);
    g.set_insight_blacklist(slint::SharedString(s.insight_blacklist.c_str()));
    g.set_insight_dead_blacklist(slint::SharedString(s.insight_dead_blacklist.c_str()));
    g.set_insight_skip(s.insight_skip);

    g.set_lsp_enabled(s.lsp_enabled);
    g.set_lsp_diagnostics(s.lsp_diagnostics);
    g.set_lsp_highlights(s.lsp_highlights);
    g.set_lsp_semantic(s.lsp_semantic);
    g.set_lsp_completion(s.lsp_completion);
    g.set_lsp_hover(s.lsp_hover);
    g.set_lsp_signature(s.lsp_signature);
    g.set_lsp_inlay(s.lsp_inlay);
    g.set_lsp_folding(s.lsp_folding);
    g.set_lsp_auto_install(s.lsp_auto_install);

    g.set_atlas_grid(s.atlas_grid);
    g.set_atlas_reveal_active(s.atlas_reveal_active);
    g.set_atlas_auto_expand_index(std::clamp(s.atlas_auto_expand, 0, 3));
    g.set_atlas_explore_depth_index(std::clamp(s.atlas_explore_depth, 1, 2) - 1);
    g.set_atlas_structure(s.atlas_structure);
    g.set_atlas_references(s.atlas_references);
    g.set_atlas_calls(s.atlas_calls);
    g.set_atlas_dependencies(s.atlas_dependencies);
    g.set_atlas_tips(s.atlas_tips);
    g.set_atlas_legend(s.atlas_legend);
    g.set_atlas_confirm_rebuild(s.atlas_confirm_rebuild);

    g.set_windows_accent(rgb_color(system_accent_rgb()));
    push_keybind_rows(win);

    std::error_code ec;
    g.set_has_backup(std::filesystem::exists(settings_backup_file(), ec));
}

void apply_search(MainWindow& win, const std::string& query)
{
    const std::string needle = lower(query);
    auto matches = [&needle](const char* keywords) {
        if (needle.empty()) {
            return true;
        }
        return std::string(keywords).find(needle) != std::string::npos;
    };
    struct CardKeys {
        const char* id;
        const char* keywords;
    };
    static const CardKeys kCards[] = {
        { "theme", "appearance theme colour color built-in dark light system default preview" },
        { "accent", "appearance accent colour color kodo windows custom" },
        { "editor", "editor word wrap minimap sticky scroll lines quick actions panel indentation tab size spaces detect indentation automatically smart syntax font size typeface view" },
        { "keyboard", "keyboard shortcuts shortcut action edit reset state other click edit press new key combination" },
        { "insight", "insight learn from my usage dashboard analysis code suggestions dead code experimental error detection excluded files ignored file types" },
        { "atlas", "atlas dot grid reveal active file when atlas opens auto-expand depth relationships exploration depth containment edges reference edges call edges file dependency edges sidebar show tips show the legend ask before rebuilding the map rebuild the map now" },
        { "lsp", "language servers enable language server features diagnostics error highlighting semantic highlighting completion suggestions hover documentation signature help inlay hints code folding installation install missing servers automatically re-check language servers" },
        { "workspace", "workspace autosave session restore session on launch confirm before closing unsaved tabs status bar full file paths" },
        { "terminal", "terminal default shell powershell history scrollback lines" },
        { "discord", "integrations discord rich presence" },
        { "git", "integrations git source control" },
        { "updates", "updates application check for kodo updates automatically update kodo in the background extensions update extensions automatically update without showing progress" },
        { "performance", "performance mode disable news announcements disable what's new debounce search results memory cpu" },
        { "accessibility", "accessibility screen reader announcements reduce motion large text" },
        { "privacy", "privacy share anonymous usage data open privacy policy" },
        { "personalization", "personalization name country hemisphere time zone offset welcome message home screen greeting" },
        { "devoptions", "developer options show developer options diagnostics logging debug logging runtime metrics logging slow stage threshold copy diagnostic info clear logs insight force skip analysis period folders open crash logs folder settings folder extensions folder plugin cache folder data folder settings data backup settings data restore settings backup clear settings backup export settings import settings reset tutorial consent prompts maintenance clear cache export kodo data reset kodo safe mode restart in safe mode" },
        { "help", "help open tutorial join the discord server visit website" },
        { "about", "help about kodo for windows version check for updates update available download" },
        { "whatsnew", "help what's new release notes view on github refresh full changelog disabled" },
    };
    bool visible[20] = {};
    bool any = false;
    for (size_t i = 0; i < 20; ++i) {
        visible[i] = matches(kCards[i].keywords);
        any = any || visible[i];
    }
    const auto& g = win.global<SettingsState>();
    g.set_show_theme(visible[0]);
    g.set_show_accent(visible[1]);
    g.set_show_editor(visible[2]);
    g.set_show_keyboard(visible[3]);
    g.set_show_insight(visible[4]);
    g.set_show_atlas(visible[5]);
    g.set_show_lsp(visible[6]);
    g.set_show_workspace(visible[7]);
    g.set_show_terminal(visible[8]);
    g.set_show_discord(visible[9]);
    g.set_show_git(visible[10]);
    g.set_show_updates(visible[11]);
    g.set_show_performance(visible[12]);
    g.set_show_accessibility(visible[13]);
    g.set_show_privacy(visible[14]);
    g.set_show_personalization(visible[15]);
    g.set_show_devoptions(visible[16]);
    g.set_show_help(visible[17]);
    g.set_show_about(visible[18]);
    g.set_show_whatsnew(visible[19]);
    g.set_search_active(!needle.empty());
    g.set_search_empty(!needle.empty() && !any);
}

std::string build_sticky_text(const std::string& text, int viewport_line)
{
    const AppSettings& s = app_settings();
    if (!s.sticky_scroll || viewport_line <= 0) {
        return "";
    }
    const int max_lines = std::clamp(s.sticky_scroll_lines, 1, 5);
    std::vector<std::string> lines;
    size_t pos = 0;
    while (pos <= text.size() && static_cast<int>(lines.size()) <= viewport_line) {
        size_t end = text.find('\n', pos);
        if (end == std::string::npos) {
            end = text.size();
        }
        std::string line = text.substr(pos, end - pos);
        if (!line.empty() && line.back() == '\r') {
            line.pop_back();
        }
        lines.push_back(line);
        if (end == text.size()) {
            break;
        }
        pos = end + 1;
    }
    int depth = 0;
    std::vector<int> openers;
    for (int i = 0; i < static_cast<int>(lines.size()) && i < viewport_line; ++i) {
        for (char c : lines[static_cast<size_t>(i)]) {
            if (c == '{') {
                openers.resize(static_cast<size_t>(depth) + 1);
                openers[static_cast<size_t>(depth)] = i;
                ++depth;
            } else if (c == '}' && depth > 0) {
                --depth;
                if (static_cast<size_t>(depth) < openers.size()) {
                    openers.resize(static_cast<size_t>(depth));
                }
            }
        }
    }
    std::string out;
    int start = std::max(0, depth - max_lines);
    for (int i = start; i < depth; ++i) {
        int line_index = openers[static_cast<size_t>(i)];
        if (line_index < 0 || line_index >= static_cast<int>(lines.size())) {
            continue;
        }
        std::string trimmed = trim_text(lines[static_cast<size_t>(line_index)]);
        if (trimmed.empty()) {
            continue;
        }
        if (!out.empty()) {
            out += "   ";
        }
        out += trimmed;
    }
    return out;
}

void sync_accent_dialog_colors(MainWindow& win)
{
    if (!g_accent_dialog) {
        return;
    }
    const auto& p = win.global<Palette>();
    (*g_accent_dialog)->set_col_window_bg(p.get_window_bg());
    (*g_accent_dialog)->set_col_card(p.get_card());
    (*g_accent_dialog)->set_col_surface(p.get_surface());
    (*g_accent_dialog)->set_col_hover(p.get_hover());
    (*g_accent_dialog)->set_col_border(p.get_border());
    (*g_accent_dialog)->set_col_text(p.get_text());
    (*g_accent_dialog)->set_col_muted(p.get_muted());
    (*g_accent_dialog)->set_col_accent(p.get_accent());
    (*g_accent_dialog)->set_col_accent_foreground(p.get_accent_foreground());
}

void show_accent_dialog(const slint::ComponentWeakHandle<MainWindow>& weak)
{
    auto ui = weak.lock();
    if (!ui) {
        return;
    }
    if (!g_accent_dialog) {
        g_accent_dialog = AccentDialog::create();
        (*g_accent_dialog)->on_cancel([]() {
            if (g_accent_dialog) {
                (*g_accent_dialog)->hide();
            }
        });
        (*g_accent_dialog)->on_apply([weak](const slint::SharedString& hex) {
            auto main_window = weak.lock();
            std::string clean = strip_hex(std::string(hex));
            unsigned rgb = 0;
            if (main_window && clean.size() == 6 && settings_parse_hex("#" + clean, rgb)) {
                AppSettings& s = app_settings();
                s.custom_accent = "#" + clean;
                s.accent_mode = "custom";
                settings_save();
                apply_palette(**main_window);
                sync_state(**main_window);
            }
            if (g_accent_dialog) {
                (*g_accent_dialog)->hide();
            }
        });
        (*g_accent_dialog)->on_hsv_changed([weak](float hue, float sat, float val) {
            auto main_window = weak.lock();
            if (!main_window || !g_accent_dialog) {
                return;
            }
            double h = std::clamp(static_cast<double>(hue), 0.0, 360.0);
            double s = std::clamp(static_cast<double>(sat), 0.0, 1.0);
            double v = std::clamp(static_cast<double>(val), 0.0, 1.0);
            unsigned rgb = 0;
            hsv_to_rgb(h, s, v, rgb);
            unsigned hue_rgb = 0;
            hsv_to_rgb(h, 1.0, 1.0, hue_rgb);
            (*g_accent_dialog)->set_hex(slint::SharedString(hex_from_rgb(rgb).c_str()));
            (*g_accent_dialog)->set_swatch_color(rgb_color(rgb));
            (*g_accent_dialog)->set_hue_color(rgb_color(hue_rgb));
        });
        (*g_accent_dialog)->on_hex_edited([weak](const slint::SharedString& text) {
            auto main_window = weak.lock();
            if (!main_window || !g_accent_dialog) {
                return;
            }
            std::string clean = strip_hex(std::string(text));
            unsigned rgb = 0;
            if (clean.size() == 6 && settings_parse_hex("#" + clean, rgb)) {
                double h = 0, s = 0, v = 0;
                rgb_to_hsv(rgb, h, s, v);
                unsigned hue_rgb = 0;
                hsv_to_rgb(h, 1.0, 1.0, hue_rgb);
                (*g_accent_dialog)->set_hue(static_cast<float>(h));
                (*g_accent_dialog)->set_sat(static_cast<float>(s));
                (*g_accent_dialog)->set_val(static_cast<float>(v));
                (*g_accent_dialog)->set_hue_color(rgb_color(hue_rgb));
                (*g_accent_dialog)->set_swatch_color(rgb_color(rgb));
            }
        });
    }

    sync_accent_dialog_colors(**ui);
    const AppSettings& s = app_settings();
    std::string hex = "#" + strip_hex(s.custom_accent);
    unsigned rgb = 0;
    if (hex.size() != 7 || !settings_parse_hex(hex, rgb)) {
        rgb = 0x8C00FF;
        hex = "#8C00FF";
    }
    double h = 0, sat = 0, val = 0;
    rgb_to_hsv(rgb, h, sat, val);
    unsigned hue_rgb = 0;
    hsv_to_rgb(h, 1.0, 1.0, hue_rgb);
    (*g_accent_dialog)->set_hue(static_cast<float>(h));
    (*g_accent_dialog)->set_sat(static_cast<float>(sat));
    (*g_accent_dialog)->set_val(static_cast<float>(val));
    (*g_accent_dialog)->set_hue_color(rgb_color(hue_rgb));
    (*g_accent_dialog)->set_swatch_color(rgb_color(rgb));
    (*g_accent_dialog)->set_hex(slint::SharedString(hex.c_str()));
    (*g_accent_dialog)->show();
}

void open_folder_path(const std::filesystem::path& path)
{
#ifdef _WIN32
    std::error_code ec;
    std::filesystem::create_directories(path, ec);
    std::wstring wide = path.wstring();
    ShellExecuteW(nullptr, L"open", wide.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
#else
    (void)path;
#endif
}

void open_url_shell(const std::string& url)
{
#ifdef _WIN32
    std::wstring wide(url.begin(), url.end());
    ShellExecuteW(nullptr, L"open", wide.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
#else
    (void)url;
#endif
}

}

void settings_wire(const slint::ComponentWeakHandle<MainWindow>& weak)
{
    settings_load();
    klog("settings", "wiring settings page");

    auto startup = weak.lock();
    if (!startup) {
        return;
    }

    apply_palette(**startup);
    apply_editor_settings(**startup);
    (*startup)->set_hide_news(app_settings().perf_mode && app_settings().news_disabled);
    (*startup)->set_hide_whats_new(app_settings().perf_mode && app_settings().whats_new_disabled);
    sync_state(**startup);

    const auto& state = (*startup)->global<SettingsState>();

    (*startup)->on_shortcut_pressed([weak](const slint::SharedString& gesture) -> bool {
        auto ui = weak.lock();
        if (!ui) {
            return false;
        }
        if (!std::string((*ui)->global<SettingsState>().get_capture_id()).empty()) {
            return false;
        }
        const std::string pressed = normalize_gesture(std::string(gesture));
        if (pressed.empty()) {
            return false;
        }
        const AppSettings& s = app_settings();
        for (const KeybindDef& def : kKeybinds) {
            const std::string id(def.id);
            if (s.disabled_keybinds.find(id) != s.disabled_keybinds.end()) {
                continue;
            }
            if (normalize_gesture(effective_gesture(id)) != pressed) {
                continue;
            }
            if (id == "home") {
                (*ui)->invoke_file_clicked(-1);
            } else if (id == "settings") {
                (*ui)->invoke_nav_clicked("settings");
            } else if (id == "save") {
                (*ui)->invoke_nav_clicked("save");
            } else if (id == "open") {
                (*ui)->invoke_nav_clicked("open-file");
            } else if (id == "close") {
                (*ui)->invoke_nav_clicked("close-file");
            } else if (id == "fullscreen") {
                bool full = (*ui)->window().is_fullscreen();
                (*ui)->window().set_fullscreen(!full);
            }
            return true;
        }
        return false;
    });

    (*startup)->on_editor_scrolled([weak](float line) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }
        const std::string text((*ui)->get_editor_text());
        (*ui)->set_sticky_text(slint::SharedString(build_sticky_text(text, static_cast<int>(line)).c_str()));
    });

    state.on_change([weak](const slint::SharedString& key_name, const slint::SharedString& value) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        AppSettings& s = app_settings();
        const std::string key(key_name);
        const std::string val(value);
        const bool flag = parse_bool(val);
        bool changed = true;

        if (key == "word-wrap") s.word_wrap = flag;
        else if (key == "minimap") s.minimap = flag;
        else if (key == "sticky-scroll") s.sticky_scroll = flag;
        else if (key == "sticky-scroll-index") s.sticky_scroll_lines = std::clamp(parse_int(val, 4) + 1, 1, 5);
        else if (key == "quick-actions") s.quick_actions = flag;
        else if (key == "tab-index") {
            int index = std::clamp(parse_int(val, 1), 0, 3);
            if (index == 0) { s.insert_spaces = true; s.tab_size = 2; }
            else if (index == 1) { s.insert_spaces = true; s.tab_size = 4; }
            else if (index == 2) { s.insert_spaces = true; s.tab_size = 8; }
            else { s.insert_spaces = false; s.tab_size = 4; }
        }
        else if (key == "auto-detect-indentation") s.auto_detect_indentation = flag;
        else if (key == "smart-syntax") s.smart_syntax = flag;
        else if (key == "font-index") {
            int index = std::clamp(parse_int(val, 0), 0, static_cast<int>(sizeof(kFontChoices) / sizeof(kFontChoices[0])) - 1);
            s.editor_font_family = kFontChoices[index];
        }
        else if (key == "large-text") s.large_text = flag;
        else if (key == "autosave") s.autosave = flag;
        else if (key == "restore-session") s.restore_session = flag;
        else if (key == "confirm-close") s.confirm_close = flag;
        else if (key == "status-full-path") s.status_full_path = flag;
        else if (key == "shell-index") {
            int index = std::clamp(parse_int(val, 0), 0, 1);
            s.terminal_shell = kShellChoices[index];
        }
        else if (key == "terminal-scrollback-text") {
            int lines = std::clamp(parse_int(val, 5000), 200, 200000);
            s.terminal_scrollback = lines;
        }
        else if (key == "discord-rpc") s.discord_rpc = flag;
        else if (key == "git-scm") s.git_scm = flag;
        else if (key == "auto-update-app") s.auto_update_app = flag;
        else if (key == "auto-update-app-bg") s.auto_update_app_bg = flag;
        else if (key == "auto-update-ext") s.auto_update_ext = flag;
        else if (key == "auto-update-ext-bg") s.auto_update_ext_bg = flag;
        else if (key == "perf-mode") s.perf_mode = flag;
        else if (key == "news-disabled") s.news_disabled = flag;
        else if (key == "whats-new-disabled") s.whats_new_disabled = flag;
        else if (key == "debounce-search") s.debounce_search = flag;
        else if (key == "screen-reader") s.screen_reader = flag;
        else if (key == "reduce-motion") s.reduce_motion = flag;
        else if (key == "data-tracking") s.data_tracking = flag;
        else if (key == "user-name") s.user_name = val;
        else if (key == "user-country") s.user_country = upper(val);
        else if (key == "hemisphere-index") s.user_hemisphere = std::clamp(parse_int(val, 0), 0, 2);
        else if (key == "user-timezone") s.user_timezone = val;
        else if (key == "dev-options") s.dev_options = flag;
        else if (key == "verbose-logging") s.verbose_logging = flag;
        else if (key == "runtime-metrics") s.runtime_metrics = flag;
        else if (key == "slow-stage") s.slow_stage = std::max(0, parse_int(val, 0));
        else if (key == "insight-skip") s.insight_skip = flag;
        else if (key == "insight-enabled") s.insight_enabled = flag;
        else if (key == "insight-learning") s.insight_learning = flag;
        else if (key == "insight-code") s.insight_code = flag;
        else if (key == "insight-dead-code") s.insight_dead_code = flag;
        else if (key == "insight-error-detection") s.insight_error_detection = flag;
        else if (key == "insight-blacklist") s.insight_blacklist = val;
        else if (key == "insight-dead-blacklist") s.insight_dead_blacklist = val;
        else if (key == "lsp-enabled") s.lsp_enabled = flag;
        else if (key == "lsp-diagnostics") s.lsp_diagnostics = flag;
        else if (key == "lsp-highlights") s.lsp_highlights = flag;
        else if (key == "lsp-semantic") s.lsp_semantic = flag;
        else if (key == "lsp-completion") s.lsp_completion = flag;
        else if (key == "lsp-hover") s.lsp_hover = flag;
        else if (key == "lsp-signature") s.lsp_signature = flag;
        else if (key == "lsp-inlay") s.lsp_inlay = flag;
        else if (key == "lsp-folding") s.lsp_folding = flag;
        else if (key == "lsp-auto-install") s.lsp_auto_install = flag;
        else if (key == "atlas-grid") s.atlas_grid = flag;
        else if (key == "atlas-reveal-active") s.atlas_reveal_active = flag;
        else if (key == "atlas-auto-expand-index") s.atlas_auto_expand = std::clamp(parse_int(val, 1), 0, 3);
        else if (key == "atlas-explore-depth-index") s.atlas_explore_depth = std::clamp(parse_int(val, 0), 0, 1) + 1;
        else if (key == "atlas-structure") s.atlas_structure = flag;
        else if (key == "atlas-references") s.atlas_references = flag;
        else if (key == "atlas-calls") s.atlas_calls = flag;
        else if (key == "atlas-dependencies") s.atlas_dependencies = flag;
        else if (key == "atlas-tips") s.atlas_tips = flag;
        else if (key == "atlas-legend") s.atlas_legend = flag;
        else if (key == "atlas-confirm-rebuild") s.atlas_confirm_rebuild = flag;
        else if (key == "custom-accent") {
            std::string clean = strip_hex(val);
            unsigned rgb = 0;
            if (clean.size() == 6 && settings_parse_hex("#" + clean, rgb)) {
                s.custom_accent = "#" + clean;
            } else {
                changed = false;
            }
        }
        else {
            changed = false;
            klog("settings", "unknown setting key: %s", key.c_str());
        }

        if (!changed) {
            sync_state(**ui);
            return;
        }

        settings_save();
        apply_palette(**ui);
        apply_editor_settings(**ui);

        bool refresh_home = key == "perf-mode" || key == "news-disabled" || key == "whats-new-disabled";
        if (key == "user-name" || key == "user-country" || key == "hemisphere-index" || key == "user-timezone") {
            WelcomeMessage welcome = make_welcome_message();
            (*ui)->set_greeting(welcome.text.c_str());
            (*ui)->set_greeting_accent(welcome.accent.c_str());
            refresh_home = false;
        }
        if (key == "debounce-search" || key == "perf-mode") {
            search_generation.fetch_add(1);
            apply_search(**ui, std::string((*ui)->global<SettingsState>().get_search_input()));
        }
        if (refresh_home) {
            (*ui)->set_hide_news(s.perf_mode && s.news_disabled);
            (*ui)->set_hide_whats_new(s.perf_mode && s.whats_new_disabled);
            home_refresh(weak);
        }
        sync_state(**ui);
    });

    state.on_search([weak](const slint::SharedString& query) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }
        const std::string text(query);
        const AppSettings& settings = app_settings();
        if (settings.perf_mode && settings.debounce_search && !text.empty()) {
            const int generation = search_generation.fetch_add(1) + 1;
            slint::Timer::single_shot(std::chrono::milliseconds(350), [weak, text, generation]() {
                if (search_generation.load() != generation) {
                    return;
                }
                if (auto ui = weak.lock()) {
                    apply_search(**ui, text);
                }
            });
            return;
        }
        search_generation.fetch_add(1);
        apply_search(**ui, text);
    });

    state.on_action([weak](const slint::SharedString& action_name) {
        auto ui = weak.lock();
        if (!ui) {
            return;
        }

        AppSettings& s = app_settings();
        const std::string action(action_name);
        auto set_status = [&](const std::string& text) {
            (*ui)->global<SettingsState>().set_status_text(slint::SharedString(text.c_str()));
        };

        if (action == "open-accent-dialog") {
            show_accent_dialog(weak);
            return;
        }

        if (action.starts_with("keybind-edit:")) {
            const std::string id = action.substr(13);
            auto& g = (*ui)->global<SettingsState>();
            g.set_capture_id(slint::SharedString(id.c_str()));
            set_status("Press a new key combination for '" + label_for_keybind(id) + "'. Press Escape to cancel.");
            return;
        }
        if (action == "keybind-cancel") {
            (*ui)->global<SettingsState>().set_capture_id("");
            set_status("");
            return;
        }
        if (action.starts_with("keybind-reset:")) {
            const std::string id = action.substr(14);
            s.custom_keybinds.erase(id);
            s.disabled_keybinds.erase(id);
            settings_save();
            (*ui)->global<SettingsState>().set_capture_id("");
            sync_state(**ui);
            set_status("Shortcut reset to default");
            return;
        }
        if (action.starts_with("keybind-toggle:")) {
            const std::string id = action.substr(15);
            if (s.disabled_keybinds.find(id) != s.disabled_keybinds.end()) {
                s.disabled_keybinds.erase(id);
            } else {
                s.disabled_keybinds.insert(id);
            }
            settings_save();
            sync_state(**ui);
            return;
        }
        if (action.starts_with("keybind-capture:")) {
            auto& g = (*ui)->global<SettingsState>();
            const std::string id(g.get_capture_id());
            if (id.empty()) {
                return;
            }
            const std::string gesture = normalize_gesture(action.substr(16));
            if (gesture.empty()) {
                set_status("Press a letter, number or function key together with any modifiers.");
                return;
            }
            for (const KeybindDef& def : kKeybinds) {
                const std::string other(def.id);
                if (other == id) {
                    continue;
                }
                if (s.disabled_keybinds.find(other) != s.disabled_keybinds.end()) {
                    continue;
                }
                if (normalize_gesture(effective_gesture(other)) == gesture) {
                    set_status(gesture + " is already used by '" + def.label + "'.");
                    return;
                }
            }
            s.custom_keybinds[id] = gesture;
            settings_save();
            g.set_capture_id("");
            sync_state(**ui);
            set_status("Shortcut saved");
            return;
        }

        if (action.starts_with("theme:")) {
            std::string theme = action.substr(6);
            if (theme == "Dark" || theme == "Light" || theme == "System") {
                s.theme = theme;
            }
            settings_save();
            apply_palette(**ui);
            sync_state(**ui);
            return;
        }

        if (action.starts_with("accent:")) {
            std::string mode = action.substr(7);
            if (mode == "kodo" || mode == "windows" || mode == "custom") {
                s.accent_mode = mode;
            }
            settings_save();
            apply_palette(**ui);
            sync_state(**ui);
            return;
        }

        if (action.starts_with("open-link:")) {
            open_url_shell(action.substr(10));
            return;
        }

        if (action == "font-increase" || action == "font-decrease") {
            int next = s.editor_font_size + (action == "font-increase" ? 1 : -1);
            s.editor_font_size = std::clamp(next, 8, 32);
            settings_save();
            apply_editor_settings(**ui);
            sync_state(**ui);
            return;
        }

        if (action == "open-discord") { open_url_shell("https://discord.gg/cUQ6C88Z9C"); set_status("Opening Discord..."); return; }
        if (action == "open-website") { open_url_shell("https://kodo-ide.github.io/"); set_status("Opening website..."); return; }
        if (action == "open-privacy") { open_url_shell("https://github.com/Kodo-IDE/Kodo/blob/main/Policies/PRIVACY%20POLICY.txt"); set_status("Opening Privacy Policy..."); return; }
        if (action == "open-tutorial") { set_status("The tutorial is not available in this build yet"); return; }
        if (action == "check-updates") { set_status("Update checks are not available in this build yet"); return; }
        if (action == "refresh-release") {
            set_status("Refreshing release notes...");
            home_refresh(weak);
            return;
        }
        if (action == "view-release") { open_url_shell("https://github.com/Kodo-IDE/Kodo/releases"); return; }
        if (action == "open-insight") { set_status("Insight is not available in this build yet"); return; }
        if (action == "recheck-lsp") { set_status("Language servers are not available in this build yet"); return; }
        if (action == "rebuild-atlas") { set_status("Atlas is not available in this build yet"); return; }
        if (action == "copy-diagnostics") { set_status("Diagnostics copied is not available in this build yet"); return; }
        if (action == "clear-logs") { set_status("Log files are not written by this build yet"); return; }

        if (action == "open-settings-folder" || action == "open-crash-folder" || action == "open-extensions-folder"
            || action == "open-plugin-cache-folder" || action == "open-data-folder") {
            std::filesystem::path base = settings_dir();
            std::filesystem::path target = base;
            if (action == "open-extensions-folder") target = base / "Extensions";
            else if (action == "open-plugin-cache-folder") target = base / "PluginCache";
            else if (action == "open-crash-folder") target = base / "Logs";
            open_folder_path(target);
            return;
        }

        if (action == "backup-settings") {
            std::error_code ec;
            settings_save();
            std::filesystem::copy_file(settings_file(), settings_backup_file(), std::filesystem::copy_options::overwrite_existing, ec);
            set_status(ec ? "Could not back up settings" : "Settings backed up");
            sync_state(**ui);
            return;
        }
        if (action == "restore-backup") {
            std::error_code ec;
            std::filesystem::copy_file(settings_backup_file(), settings_file(), std::filesystem::copy_options::overwrite_existing, ec);
            if (!ec) {
                settings_load();
                apply_palette(**ui);
                apply_editor_settings(**ui);
                sync_state(**ui);
                set_status("Settings restored from backup");
                WelcomeMessage welcome = make_welcome_message();
                (*ui)->set_greeting(welcome.text.c_str());
                (*ui)->set_greeting_accent(welcome.accent.c_str());
                (*ui)->set_hide_news(s.perf_mode && s.news_disabled);
                (*ui)->set_hide_whats_new(s.perf_mode && s.whats_new_disabled);
                home_refresh(weak);
            } else {
                set_status("Could not restore the settings backup");
            }
            return;
        }
        if (action == "clear-backup") {
            std::error_code ec;
            std::filesystem::remove(settings_backup_file(), ec);
            set_status("Settings backup cleared");
            sync_state(**ui);
            return;
        }
        if (action == "reset-kodo") {
            s = AppSettings();
            settings_save();
            apply_palette(**ui);
            apply_editor_settings(**ui);
            sync_state(**ui);
            set_status("Settings reset to defaults");
            WelcomeMessage welcome = make_welcome_message();
            (*ui)->set_greeting(welcome.text.c_str());
            (*ui)->set_greeting_accent(welcome.accent.c_str());
            (*ui)->set_hide_news(false);
            (*ui)->set_hide_whats_new(false);
            home_refresh(weak);
            return;
        }
        if (action == "export-settings" || action == "import-settings" || action == "export-data"
            || action == "reset-prompts" || action == "clear-cache" || action == "start-safe-mode") {
            set_status(action + " is not available in this build yet");
            return;
        }

        klog("settings", "unhandled settings action: %s", action.c_str());
    });
}
