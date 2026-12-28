// Licensed under GPL-v3.0
#include "Infrastructure/Log.h"
#include "Settings.h"

#include <cctype>
#include <cstdlib>
#include <fstream>
#include <map>
#include <sstream>
#include <vector>

static AppSettings g_settings;

AppSettings& app_settings()
{
    return g_settings;
}

std::filesystem::path settings_dir()
{
#ifdef _WIN32
    const char* appdata = std::getenv("APPDATA");
    if (appdata && *appdata) {
        return std::filesystem::path(appdata) / "Kodo";
    }
    return std::filesystem::current_path();
#else
    const char* xdg = std::getenv("XDG_CONFIG_HOME");
    if (xdg && *xdg) {
        return std::filesystem::path(xdg) / "kodo";
    }
    const char* home = std::getenv("HOME");
    if (home && *home) {
        return std::filesystem::path(home) / ".config" / "kodo";
    }
    return std::filesystem::current_path();
#endif
}

std::filesystem::path settings_file()
{
    return settings_dir() / "settings.json";
}

std::filesystem::path settings_backup_file()
{
    return settings_dir() / "settings.json.bak";
}

bool settings_parse_hex(const std::string& hex, unsigned& rgb)
{
    if (hex.size() < 7 || hex[0] != '#') {
        return false;
    }
    unsigned value = 0;
    for (size_t i = 1; i < 7; ++i) {
        char c = hex[i];
        if (!std::isxdigit(static_cast<unsigned char>(c))) {
            return false;
        }
        value <<= 4;
        value |= static_cast<unsigned>(std::isdigit(static_cast<unsigned char>(c)) ? c - '0' : (std::tolower(static_cast<unsigned char>(c)) - 'a' + 10));
    }
    rgb = value;
    return true;
}

namespace {

std::string json_escape(const std::string& text)
{
    std::string out;
    out.reserve(text.size() + 8);
    for (char c : text) {
        switch (c) {
        case '\\': out += "\\\\"; break;
        case '"': out += "\\\""; break;
        case '\n': out += "\\n"; break;
        case '\r': out += "\\r"; break;
        case '\t': out += "\\t"; break;
        default: out += c; break;
        }
    }
    return out;
}

void skip_ws(const std::string& text, size_t& pos)
{
    while (pos < text.size() && std::isspace(static_cast<unsigned char>(text[pos]))) {
        ++pos;
    }
}

bool read_json_string(const std::string& text, size_t& pos, std::string& out)
{
    if (pos >= text.size() || text[pos] != '"') {
        return false;
    }
    ++pos;
    out.clear();
    while (pos < text.size()) {
        char c = text[pos++];
        if (c == '"') {
            return true;
        }
        if (c == '\\' && pos < text.size()) {
            char e = text[pos++];
            switch (e) {
            case 'n': out += '\n'; break;
            case 'r': out += '\r'; break;
            case 't': out += '\t'; break;
            case 'u': {
                unsigned cp = 0;
                for (int i = 0; i < 4 && pos < text.size(); ++i) {
                    char h = text[pos++];
                    cp <<= 4;
                    cp |= static_cast<unsigned>(std::isxdigit(static_cast<unsigned char>(h)) ? (std::isdigit(static_cast<unsigned char>(h)) ? h - '0' : (std::tolower(static_cast<unsigned char>(h)) - 'a' + 10)) : 0);
                }
                if (cp < 0x80) {
                    out += static_cast<char>(cp);
                } else if (cp < 0x800) {
                    out += static_cast<char>(0xC0 | (cp >> 6));
                    out += static_cast<char>(0x80 | (cp & 0x3F));
                } else {
                    out += static_cast<char>(0xE0 | (cp >> 12));
                    out += static_cast<char>(0x80 | ((cp >> 6) & 0x3F));
                    out += static_cast<char>(0x80 | (cp & 0x3F));
                }
                break;
            }
            default: out += e; break;
            }
        } else {
            out += c;
        }
    }
    return false;
}

std::map<std::string, std::string> read_flat_json(const std::string& text)
{
    std::map<std::string, std::string> out;
    size_t pos = 0;
    skip_ws(text, pos);
    if (pos >= text.size() || text[pos] != '{') {
        return out;
    }
    ++pos;
    while (pos < text.size()) {
        skip_ws(text, pos);
        if (pos >= text.size() || text[pos] == '}') {
            break;
        }
        if (text[pos] == ',') {
            ++pos;
            continue;
        }
        std::string key;
        if (!read_json_string(text, pos, key)) {
            break;
        }
        skip_ws(text, pos);
        if (pos >= text.size() || text[pos] != ':') {
            break;
        }
        ++pos;
        skip_ws(text, pos);
        if (pos >= text.size()) {
            break;
        }
        std::string value;
        if (text[pos] == '"') {
            if (!read_json_string(text, pos, value)) {
                break;
            }
        } else {
            size_t start = pos;
            int depth = 0;
            while (pos < text.size()) {
                char c = text[pos];
                if (c == '[' || c == '{') {
                    ++depth;
                } else if (c == ']' || c == '}') {
                    if (depth == 0) {
                        break;
                    }
                    --depth;
                } else if (c == ',' && depth == 0) {
                    break;
                }
                ++pos;
            }
            value = text.substr(start, pos - start);
            while (!value.empty() && std::isspace(static_cast<unsigned char>(value.back()))) {
                value.pop_back();
            }
        }
        out[key] = value;
    }
    return out;
}

void set_bool(const std::map<std::string, std::string>& values, const char* key, bool& target)
{
    auto it = values.find(key);
    if (it != values.end()) {
        target = it->second == "true" || it->second == "1";
    }
}

void set_int(const std::map<std::string, std::string>& values, const char* key, int& target, int min_value, int max_value)
{
    auto it = values.find(key);
    if (it != values.end()) {
        try {
            int parsed = std::stoi(it->second);
            if (parsed < min_value) parsed = min_value;
            if (parsed > max_value) parsed = max_value;
            target = parsed;
        } catch (...) {
        }
    }
}

void set_string(const std::map<std::string, std::string>& values, const char* key, std::string& target)
{
    auto it = values.find(key);
    if (it != values.end()) {
        target = it->second;
    }
}

std::string json_bool(bool value)
{
    return value ? "true" : "false";
}

std::string json_string(const std::string& value)
{
    return "\"" + json_escape(value) + "\"";
}

}

void settings_load()
{
    g_settings = AppSettings();

    std::ifstream in(settings_file(), std::ios::binary);
    if (!in) {
        klog("settings", "no settings file yet, using defaults");
        return;
    }

    std::ostringstream buffer;
    buffer << in.rdbuf();
    std::map<std::string, std::string> v = read_flat_json(buffer.str());
    if (v.empty()) {
        klog("settings", "settings file is empty or unreadable, using defaults");
        return;
    }

    set_string(v, "theme", g_settings.theme);
    if (g_settings.theme != "Dark" && g_settings.theme != "Light" && g_settings.theme != "System") {
        g_settings.theme = "Dark";
    }
    set_string(v, "accentMode", g_settings.accent_mode);
    if (g_settings.accent_mode != "kodo" && g_settings.accent_mode != "windows" && g_settings.accent_mode != "custom") {
        g_settings.accent_mode = "kodo";
    }
    set_string(v, "customAccent", g_settings.custom_accent);

    set_bool(v, "wordWrap", g_settings.word_wrap);
    set_bool(v, "minimap", g_settings.minimap);
    set_bool(v, "stickyScroll", g_settings.sticky_scroll);
    set_int(v, "stickyScrollLines", g_settings.sticky_scroll_lines, 1, 5);
    set_bool(v, "quickActions", g_settings.quick_actions);
    set_int(v, "tabSize", g_settings.tab_size, 2, 8);
    set_bool(v, "insertSpaces", g_settings.insert_spaces);
    set_bool(v, "autoDetectIndentation", g_settings.auto_detect_indentation);
    set_bool(v, "smartSyntax", g_settings.smart_syntax);
    set_int(v, "editorFontSize", g_settings.editor_font_size, 8, 32);
    set_string(v, "editorFontFamily", g_settings.editor_font_family);

    set_bool(v, "autosave", g_settings.autosave);
    set_bool(v, "restoreSession", g_settings.restore_session);
    set_bool(v, "confirmClose", g_settings.confirm_close);
    set_bool(v, "statusFullPath", g_settings.status_full_path);

    set_string(v, "terminalShell", g_settings.terminal_shell);
    set_int(v, "terminalScrollback", g_settings.terminal_scrollback, 200, 200000);

    set_bool(v, "discordRpc", g_settings.discord_rpc);
    set_bool(v, "gitScm", g_settings.git_scm);

    set_bool(v, "autoUpdateApp", g_settings.auto_update_app);
    set_bool(v, "autoUpdateAppBg", g_settings.auto_update_app_bg);
    set_bool(v, "autoUpdateExt", g_settings.auto_update_ext);
    set_bool(v, "autoUpdateExtBg", g_settings.auto_update_ext_bg);

    set_bool(v, "perfMode", g_settings.perf_mode);
    set_bool(v, "newsDisabled", g_settings.news_disabled);
    set_bool(v, "whatsNewDisabled", g_settings.whats_new_disabled);
    set_bool(v, "debounceSearch", g_settings.debounce_search);

    set_bool(v, "screenReader", g_settings.screen_reader);
    set_bool(v, "reduceMotion", g_settings.reduce_motion);
    set_bool(v, "largeText", g_settings.large_text);

    set_bool(v, "dataTracking", g_settings.data_tracking);

    set_string(v, "userName", g_settings.user_name);
    set_string(v, "userCountry", g_settings.user_country);
    set_int(v, "userHemisphere", g_settings.user_hemisphere, 0, 2);
    set_string(v, "userTimezone", g_settings.user_timezone);

    set_bool(v, "devOptions", g_settings.dev_options);
    set_bool(v, "verboseLogging", g_settings.verbose_logging);
    set_bool(v, "runtimeMetrics", g_settings.runtime_metrics);
    set_int(v, "slowStage", g_settings.slow_stage, 0, 1000000);
    set_bool(v, "insightSkip", g_settings.insight_skip);

    set_bool(v, "insightEnabled", g_settings.insight_enabled);
    set_bool(v, "insightLearning", g_settings.insight_learning);
    set_bool(v, "insightCode", g_settings.insight_code);
    set_bool(v, "insightDeadCode", g_settings.insight_dead_code);
    set_bool(v, "insightErrorDetection", g_settings.insight_error_detection);
    set_string(v, "insightBlacklist", g_settings.insight_blacklist);
    set_string(v, "insightDeadBlacklist", g_settings.insight_dead_blacklist);

    set_bool(v, "lspEnabled", g_settings.lsp_enabled);
    set_bool(v, "lspDiagnostics", g_settings.lsp_diagnostics);
    set_bool(v, "lspHighlights", g_settings.lsp_highlights);
    set_bool(v, "lspSemantic", g_settings.lsp_semantic);
    set_bool(v, "lspCompletion", g_settings.lsp_completion);
    set_bool(v, "lspHover", g_settings.lsp_hover);
    set_bool(v, "lspSignature", g_settings.lsp_signature);
    set_bool(v, "lspInlay", g_settings.lsp_inlay);
    set_bool(v, "lspFolding", g_settings.lsp_folding);
    set_bool(v, "lspAutoInstall", g_settings.lsp_auto_install);

    set_bool(v, "atlasGrid", g_settings.atlas_grid);
    set_bool(v, "atlasRevealActive", g_settings.atlas_reveal_active);
    set_int(v, "atlasAutoExpand", g_settings.atlas_auto_expand, 0, 3);
    set_int(v, "atlasExploreDepth", g_settings.atlas_explore_depth, 1, 2);
    set_bool(v, "atlasStructure", g_settings.atlas_structure);
    set_bool(v, "atlasReferences", g_settings.atlas_references);
    set_bool(v, "atlasCalls", g_settings.atlas_calls);
    set_bool(v, "atlasDependencies", g_settings.atlas_dependencies);
    set_bool(v, "atlasTips", g_settings.atlas_tips);
    set_bool(v, "atlasLegend", g_settings.atlas_legend);
    set_bool(v, "atlasConfirmRebuild", g_settings.atlas_confirm_rebuild);

    set_string(v, "lastFile", g_settings.last_file);
    set_string(v, "lastFolder", g_settings.last_folder);
    g_settings.open_tabs.clear();
    auto tabs_it = v.find("openTabs");
    if (tabs_it != v.end()) {
        std::stringstream entries(tabs_it->second);
        std::string entry;
        while (std::getline(entries, entry, '\n')) {
            if (!entry.empty()) {
                g_settings.open_tabs.push_back(entry);
            }
        }
    }

    g_settings.custom_keybinds.clear();
    auto keybinds_it = v.find("keybinds");
    if (keybinds_it != v.end()) {
        std::stringstream entries(keybinds_it->second);
        std::string entry;
        while (std::getline(entries, entry, ';')) {
            auto eq = entry.find('=');
            if (eq != std::string::npos && eq > 0 && eq + 1 < entry.size()) {
                g_settings.custom_keybinds[entry.substr(0, eq)] = entry.substr(eq + 1);
            }
        }
    }
    g_settings.disabled_keybinds.clear();
    auto disabled_it = v.find("keybindsDisabled");
    if (disabled_it != v.end()) {
        std::stringstream entries(disabled_it->second);
        std::string entry;
        while (std::getline(entries, entry, ',')) {
            if (!entry.empty()) {
                g_settings.disabled_keybinds.insert(entry);
            }
        }
    }

    klog("settings", "loaded settings from %s", settings_file().string().c_str());
}

void settings_save()
{
    std::error_code ec;
    std::filesystem::create_directories(settings_dir(), ec);

    const AppSettings& s = g_settings;
    std::ostringstream out;
    out << "{\n";
    auto line = [&out](const char* key, const std::string& value, bool last = false) {
        out << "  \"" << key << "\": " << value << (last ? "\n" : ",\n");
    };

    line("theme", json_string(s.theme));
    line("accentMode", json_string(s.accent_mode));
    line("customAccent", json_string(s.custom_accent));
    line("wordWrap", json_bool(s.word_wrap));
    line("minimap", json_bool(s.minimap));
    line("stickyScroll", json_bool(s.sticky_scroll));
    line("stickyScrollLines", std::to_string(s.sticky_scroll_lines));
    line("quickActions", json_bool(s.quick_actions));
    line("tabSize", std::to_string(s.tab_size));
    line("insertSpaces", json_bool(s.insert_spaces));
    line("autoDetectIndentation", json_bool(s.auto_detect_indentation));
    line("smartSyntax", json_bool(s.smart_syntax));
    line("editorFontSize", std::to_string(s.editor_font_size));
    line("editorFontFamily", json_string(s.editor_font_family));
    line("autosave", json_bool(s.autosave));
    line("restoreSession", json_bool(s.restore_session));
    line("confirmClose", json_bool(s.confirm_close));
    line("statusFullPath", json_bool(s.status_full_path));
    line("terminalShell", json_string(s.terminal_shell));
    line("terminalScrollback", std::to_string(s.terminal_scrollback));
    line("discordRpc", json_bool(s.discord_rpc));
    line("gitScm", json_bool(s.git_scm));
    line("autoUpdateApp", json_bool(s.auto_update_app));
    line("autoUpdateAppBg", json_bool(s.auto_update_app_bg));
    line("autoUpdateExt", json_bool(s.auto_update_ext));
    line("autoUpdateExtBg", json_bool(s.auto_update_ext_bg));
    line("perfMode", json_bool(s.perf_mode));
    line("newsDisabled", json_bool(s.news_disabled));
    line("whatsNewDisabled", json_bool(s.whats_new_disabled));
    line("debounceSearch", json_bool(s.debounce_search));
    line("screenReader", json_bool(s.screen_reader));
    line("reduceMotion", json_bool(s.reduce_motion));
    line("largeText", json_bool(s.large_text));
    line("dataTracking", json_bool(s.data_tracking));
    line("userName", json_string(s.user_name));
    line("userCountry", json_string(s.user_country));
    line("userHemisphere", std::to_string(s.user_hemisphere));
    line("userTimezone", json_string(s.user_timezone));
    line("devOptions", json_bool(s.dev_options));
    line("verboseLogging", json_bool(s.verbose_logging));
    line("runtimeMetrics", json_bool(s.runtime_metrics));
    line("slowStage", std::to_string(s.slow_stage));
    line("insightSkip", json_bool(s.insight_skip));
    line("insightEnabled", json_bool(s.insight_enabled));
    line("insightLearning", json_bool(s.insight_learning));
    line("insightCode", json_bool(s.insight_code));
    line("insightDeadCode", json_bool(s.insight_dead_code));
    line("insightErrorDetection", json_bool(s.insight_error_detection));
    line("insightBlacklist", json_string(s.insight_blacklist));
    line("insightDeadBlacklist", json_string(s.insight_dead_blacklist));
    line("lspEnabled", json_bool(s.lsp_enabled));
    line("lspDiagnostics", json_bool(s.lsp_diagnostics));
    line("lspHighlights", json_bool(s.lsp_highlights));
    line("lspSemantic", json_bool(s.lsp_semantic));
    line("lspCompletion", json_bool(s.lsp_completion));
    line("lspHover", json_bool(s.lsp_hover));
    line("lspSignature", json_bool(s.lsp_signature));
    line("lspInlay", json_bool(s.lsp_inlay));
    line("lspFolding", json_bool(s.lsp_folding));
    line("lspAutoInstall", json_bool(s.lsp_auto_install));
    line("atlasGrid", json_bool(s.atlas_grid));
    line("atlasRevealActive", json_bool(s.atlas_reveal_active));
    line("atlasAutoExpand", std::to_string(s.atlas_auto_expand));
    line("atlasExploreDepth", std::to_string(s.atlas_explore_depth));
    line("atlasStructure", json_bool(s.atlas_structure));
    line("atlasReferences", json_bool(s.atlas_references));
    line("atlasCalls", json_bool(s.atlas_calls));
    line("atlasDependencies", json_bool(s.atlas_dependencies));
    line("atlasTips", json_bool(s.atlas_tips));
    line("atlasLegend", json_bool(s.atlas_legend));
    line("atlasConfirmRebuild", json_bool(s.atlas_confirm_rebuild));
    line("lastFile", json_string(s.last_file));
    line("lastFolder", json_string(s.last_folder));
    std::string tabs_payload;
    for (const std::string& path : s.open_tabs) {
        if (!tabs_payload.empty()) {
            tabs_payload += '\n';
        }
        tabs_payload += path;
    }
    line("openTabs", json_string(tabs_payload));

    std::string keybind_payload;
    for (const auto& [id, gesture] : s.custom_keybinds) {
        if (!keybind_payload.empty()) {
            keybind_payload += ';';
        }
        keybind_payload += id + "=" + gesture;
    }
    line("keybinds", json_string(keybind_payload));

    std::string disabled_payload;
    for (const auto& id : s.disabled_keybinds) {
        if (!disabled_payload.empty()) {
            disabled_payload += ',';
        }
        disabled_payload += id;
    }
    line("keybindsDisabled", json_string(disabled_payload), true);
    out << "}\n";

    std::ofstream file(settings_file(), std::ios::binary | std::ios::trunc);
    if (!file) {
        klog("settings", "could not write %s", settings_file().string().c_str());
        return;
    }
    const std::string payload = out.str();
    file.write(payload.data(), static_cast<std::streamsize>(payload.size()));
}
