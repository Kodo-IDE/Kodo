// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Services/Settings.h"
#include "mainwindow.h"

#include <slint.h>
#include <cctype>
#include <memory>
#include <string>
#include <thread>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winhttp.h>
#endif

struct Announcement {
    std::string title;
    std::string date;
    std::string body;
    std::string type = "News";
};

static slint::ComponentWeakHandle<MainWindow> g_window;

static std::string trim(const std::string& text)
{
    size_t start = text.find_first_not_of(" \t\r\n");
    if (start == std::string::npos) {
        return "";
    }
    size_t end = text.find_last_not_of(" \t\r\n");
    return text.substr(start, end - start + 1);
}

#ifdef _WIN32
struct WinHttpHandle {
    HINTERNET handle = nullptr;

    ~WinHttpHandle()
    {
        if (handle) {
            WinHttpCloseHandle(handle);
        }
    }
};

static std::string http_get(const wchar_t* host, const wchar_t* path, const wchar_t* accept)
{
    WinHttpHandle session{ WinHttpOpen(L"Kodo-C++", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY,
                                       WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0) };
    if (!session.handle) {
        return "";
    }
    WinHttpSetTimeouts(session.handle, 5000, 5000, 8000, 8000);

    WinHttpHandle connection{ WinHttpConnect(session.handle, host, INTERNET_DEFAULT_HTTPS_PORT, 0) };
    if (!connection.handle) {
        return "";
    }

    WinHttpHandle request{ WinHttpOpenRequest(connection.handle, L"GET", path, nullptr,
                                              WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES,
                                              WINHTTP_FLAG_SECURE) };
    if (!request.handle) {
        return "";
    }

    std::wstring headers = std::wstring(L"Accept: ") + accept + L"\r\nCache-Control: no-cache\r\n";
    if (!WinHttpSendRequest(request.handle, headers.c_str(), -1L, WINHTTP_NO_REQUEST_DATA, 0, 0, 0)) {
        return "";
    }
    if (!WinHttpReceiveResponse(request.handle, nullptr)) {
        return "";
    }

    DWORD status = 0;
    DWORD status_size = sizeof(status);
    if (!WinHttpQueryHeaders(request.handle, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                             WINHTTP_HEADER_NAME_BY_INDEX, &status, &status_size, WINHTTP_NO_HEADER_INDEX) ||
        status != 200) {
        return "";
    }

    std::string body;
    DWORD available = 0;
    while (WinHttpQueryDataAvailable(request.handle, &available) && available > 0) {
        std::string chunk(available, '\0');
        DWORD read = 0;
        if (!WinHttpReadData(request.handle, chunk.data(), available, &read)) {
            break;
        }
        body.append(chunk.data(), read);
    }
    return body;
}
#else
static std::string http_get(const wchar_t*, const wchar_t*, const wchar_t*)
{
    return "";
}
#endif

static void skip_ws(const std::string& text, size_t& pos)
{
    while (pos < text.size() && std::isspace((unsigned char)text[pos])) {
        ++pos;
    }
}

static unsigned parse_hex4(const std::string& text, size_t& pos)
{
    unsigned value = 0;
    for (int i = 0; i < 4 && pos < text.size(); ++i) {
        char c = text[pos++];
        value <<= 4;
        if (c >= '0' && c <= '9') {
            value |= c - '0';
        } else if (c >= 'a' && c <= 'f') {
            value |= c - 'a' + 10;
        } else if (c >= 'A' && c <= 'F') {
            value |= c - 'A' + 10;
        }
    }
    return value;
}

static void append_utf8(std::string& out, unsigned cp)
{
    if (cp <= 0x7F) {
        out += (char)cp;
    } else if (cp <= 0x7FF) {
        out += (char)(0xC0 | (cp >> 6));
        out += (char)(0x80 | (cp & 0x3F));
    } else if (cp <= 0xFFFF) {
        out += (char)(0xE0 | (cp >> 12));
        out += (char)(0x80 | ((cp >> 6) & 0x3F));
        out += (char)(0x80 | (cp & 0x3F));
    } else {
        out += (char)(0xF0 | (cp >> 18));
        out += (char)(0x80 | ((cp >> 12) & 0x3F));
        out += (char)(0x80 | ((cp >> 6) & 0x3F));
        out += (char)(0x80 | (cp & 0x3F));
    }
}

static std::string parse_json_string(const std::string& text, size_t& pos)
{
    std::string out;
    if (pos >= text.size() || text[pos] != '"') {
        return out;
    }
    ++pos;

    while (pos < text.size() && text[pos] != '"') {
        char c = text[pos++];
        if (c != '\\') {
            out += c;
            continue;
        }
        if (pos >= text.size()) {
            break;
        }
        char esc = text[pos++];
        switch (esc) {
        case '"': out += '"'; break;
        case '\\': out += '\\'; break;
        case '/': out += '/'; break;
        case 'b': out += '\b'; break;
        case 'f': out += '\f'; break;
        case 'n': out += '\n'; break;
        case 'r': out += '\r'; break;
        case 't': out += '\t'; break;
        case 'u': {
            unsigned cp = parse_hex4(text, pos);
            if (cp >= 0xD800 && cp <= 0xDBFF && pos + 6 <= text.size() &&
                text[pos] == '\\' && text[pos + 1] == 'u') {
                size_t next = pos + 2;
                unsigned low = parse_hex4(text, next);
                if (low >= 0xDC00 && low <= 0xDFFF) {
                    cp = 0x10000 + ((cp - 0xD800) << 10) + (low - 0xDC00);
                    pos = next;
                }
            }
            append_utf8(out, cp);
            break;
        }
        default:
            out += esc;
            break;
        }
    }
    if (pos < text.size() && text[pos] == '"') {
        ++pos;
    }
    return out;
}

static void skip_json_value(const std::string& text, size_t& pos)
{
    skip_ws(text, pos);
    if (pos >= text.size()) {
        return;
    }

    char c = text[pos];
    if (c == '"') {
        parse_json_string(text, pos);
        return;
    }

    if (c == '{' || c == '[') {
        int depth = 0;
        while (pos < text.size()) {
            char ch = text[pos];
            if (ch == '"') {
                parse_json_string(text, pos);
                continue;
            }
            if (ch == '{' || ch == '[') {
                ++depth;
            } else if (ch == '}' || ch == ']') {
                --depth;
                if (depth == 0) {
                    ++pos;
                    return;
                }
            }
            ++pos;
        }
        return;
    }

    while (pos < text.size() && text[pos] != ',' && text[pos] != '}' && text[pos] != ']' &&
           !std::isspace((unsigned char)text[pos])) {
        ++pos;
    }
}

static std::string json_top_string(const std::string& json, const std::string& key)
{
    size_t pos = 0;
    skip_ws(json, pos);
    if (pos >= json.size() || json[pos] != '{') {
        return "";
    }
    ++pos;

    while (pos < json.size()) {
        skip_ws(json, pos);
        if (pos >= json.size() || json[pos] == '}') {
            break;
        }
        if (json[pos] == ',') {
            ++pos;
            continue;
        }
        if (json[pos] != '"') {
            skip_json_value(json, pos);
            continue;
        }

        std::string name = parse_json_string(json, pos);
        skip_ws(json, pos);
        if (pos < json.size() && json[pos] == ':') {
            ++pos;
        }
        skip_ws(json, pos);

        if (name == key && pos < json.size() && json[pos] == '"') {
            return parse_json_string(json, pos);
        }
        skip_json_value(json, pos);
    }
    return "";
}

static std::vector<std::string> json_object_array(const std::string& json)
{
    std::vector<std::string> objects;
    size_t pos = 0;
    skip_ws(json, pos);
    if (pos >= json.size() || json[pos] != '[') {
        return objects;
    }
    ++pos;

    while (pos < json.size()) {
        skip_ws(json, pos);
        if (pos >= json.size() || json[pos] == ']') {
            break;
        }
        if (json[pos] == ',') {
            ++pos;
            continue;
        }
        if (json[pos] == '{') {
            size_t start = pos;
            skip_json_value(json, pos);
            objects.push_back(json.substr(start, pos - start));
        } else {
            skip_json_value(json, pos);
        }
    }
    return objects;
}

static std::string pretty_date(const std::string& raw)
{
    if (raw.size() != 10 || raw[4] != '-' || raw[7] != '-') {
        return raw;
    }

    static const char* months[] = {
        "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December"
    };

    int year = 0;
    int month = 0;
    int day = 0;
    try {
        year = std::stoi(raw.substr(0, 4));
        month = std::stoi(raw.substr(5, 2));
        day = std::stoi(raw.substr(8, 2));
    } catch (...) {
        return raw;
    }

    if (month < 1 || month > 12) {
        return raw;
    }

    return std::string(months[month - 1]) + " " + std::to_string(day) + ", " + std::to_string(year);
}

static std::vector<Announcement> parse_announcements(const std::string& markdown)
{
    std::vector<Announcement> items;
    Announcement current;
    bool has_section = false;
    bool has_date = false;

    auto flush = [&]() {
        if (has_section) {
            current.body = trim(current.body);
            items.push_back(current);
        }
        current = Announcement();
        has_section = false;
        has_date = false;
    };

    size_t pos = 0;
    while (pos <= markdown.size()) {
        size_t next = markdown.find('\n', pos);
        std::string line = markdown.substr(pos, next == std::string::npos ? std::string::npos : next - pos);
        line = trim(line);

        if (line == "---") {
            flush();
        } else if (line.rfind("## ", 0) == 0) {
            if (has_section) {
                flush();
            }
            current.title = trim(line.substr(3));
            has_section = true;
        } else if (has_section && !has_date && line.rfind("> ", 0) == 0) {
            current.date = pretty_date(trim(line.substr(2)));
            has_date = true;
        } else if (has_section && line.size() > 2 && line.front() == '~' && line.back() == '~') {
            std::string flag = trim(line.substr(1, line.size() - 2));
            std::string norm;
            for (char c : flag) {
                norm += (c == '_') ? '-' : (char)std::toupper((unsigned char)c);
            }
            if (norm == "BANNER") {
                current.type = "Banner";
            } else if (norm == "BANNER-CRIT" || norm == "BANNERCRIT" || norm == "CRITICAL") {
                current.type = "Banner-Crit";
            } else {
                current.type = "News";
            }
        } else if (has_section && line.size() > 2 && line.front() == '#' && line.back() == '#') {
            continue;
        } else if (has_section && line.size() > 3 && line.front() == '[' && line.back() == ')') {
            continue;
        } else if (has_section && !line.empty()) {
            if (!current.body.empty()) {
                current.body += "\n";
            }
            current.body += line;
        }

        if (next == std::string::npos) {
            break;
        }
        pos = next + 1;
    }
    flush();

    return items;
}

static std::string prepare_release_markdown(const std::string& raw)
{
    std::string out;
    size_t pos = 0;

    while (pos <= raw.size()) {
        size_t end = raw.find('\n', pos);
        std::string line = raw.substr(pos, end == std::string::npos ? std::string::npos : end - pos);
        pos = (end == std::string::npos) ? raw.size() + 1 : end + 1;

        if (!line.empty() && line.back() == '\r') {
            line.pop_back();
        }

        size_t first = line.find_first_not_of(" \t");
        if (first == std::string::npos) {
            out += "\n";
            continue;
        }

        std::string indent = line.substr(0, first);
        std::string body = line.substr(first);

        if (body.rfind("```", 0) == 0) {
            continue;
        }

        if (body.front() == '#') {
            size_t hashes = 0;
            while (hashes < body.size() && body[hashes] == '#') {
                ++hashes;
            }
            std::string heading = trim(body.substr(hashes));
            if (heading.empty()) {
                continue;
            }
            if (!out.empty()) {
                out += "\n";
            }
            body = "**" + heading + "**";
        }

        if (body.rfind("<details", 0) == 0 || body.rfind("</details", 0) == 0 || body.rfind("<summary", 0) == 0 || body.rfind("</summary", 0) == 0) {
            continue;
        }

        out += indent + body + "\n";
    }

    return out;
}

static void fetch_announcements()
{
    std::thread([]() {
        std::string markdown = http_get(L"raw.githubusercontent.com",
                                        L"/Kodo-IDE/Kodo/main/Announcements/ANNOUNCEMENTS.md", L"*/*");
        std::string source = "Kodo main";

        if (markdown.empty()) {
            markdown = http_get(L"api.github.com",
                                L"/repos/Kodo-IDE/Kodo-Extensions/contents/Announcements/ANNOUNCEMENTS.md",
                                L"application/vnd.github.raw+json");
            source = "Kodo-Extensions";
        }

        std::vector<Announcement> items;
        if (!markdown.empty()) {
            items = parse_announcements(markdown);
        }

        slint::invoke_from_event_loop([items, source]() {
            auto ui = g_window.lock();
            if (!ui) {
                return;
            }

            auto banners = std::make_shared<slint::VectorModel<BannerEntry>>();
            auto news = std::make_shared<slint::VectorModel<NewsEntry>>();

            for (auto it = items.rbegin(); it != items.rend(); ++it) {
                bool is_banner = (it->type == "Banner" || it->type == "Banner-Crit");
                if (is_banner) {
                    BannerEntry banner;
                    banner.title = it->title.c_str();
                    banner.body = it->body.c_str();
                    banners->push_back(banner);
                } else {
                    NewsEntry entry;
                    entry.title = it->title.c_str();
                    entry.date = it->date.c_str();
                    entry.body = it->body.c_str();
                    news->push_back(entry);
                }
            }

            const bool failed = banners->row_count() == 0 && news->row_count() == 0;

            (*ui)->set_banners(banners);
            (*ui)->set_news(news);
            (*ui)->set_news_loading(false);
            (*ui)->set_news_error(failed);

            if (failed) {
                klog("home", "could not load announcements from GitHub");
                return;
            }

            klog("home", "loaded %d banner(s) and %d news item(s) from %s",
                 (int)banners->row_count(), (int)news->row_count(), source.c_str());
        });
    }).detach();
}

static void fetch_releases()
{
    std::thread([]() {
        std::string json = http_get(L"api.github.com", L"/repos/Kodo-IDE/Kodo/releases?per_page=10",
                                    L"application/vnd.github+json");
        if (json.empty()) {
            json = http_get(L"api.github.com", L"/repos/Kodo-IDE/Kodo/releases/latest",
                            L"application/vnd.github+json");
        }

        bool found = false;
        std::string title;
        std::string tag_label;
        std::string notes;

        if (!json.empty()) {
            std::vector<std::string> releases = json_object_array(json);
            if (releases.empty()) {
                releases.push_back(json);
            }

            for (const std::string& release : releases) {
                std::string name = json_top_string(release, "name");
                std::string tag = json_top_string(release, "tag_name");
                std::string published = json_top_string(release, "published_at");
                std::string body = json_top_string(release, "body");

                title = name.empty() ? tag : name;
                if (title.empty() && body.empty()) {
                    continue;
                }
                tag_label = (!tag.empty() && tag != title) ? tag : pretty_date(published.substr(0, 10));
                notes = body;
                found = true;
                break;
            }
        }

        slint::invoke_from_event_loop([found, title, tag_label, notes]() {
            auto ui = g_window.lock();
            if (!ui) {
                return;
            }

            if (!found) {
                if (std::string((*ui)->get_release_title()).empty()) {
                    (*ui)->set_release_status("Could not load release info from GitHub.");
                }
                klog("home", "could not load release notes from GitHub");
                return;
            }

            std::string markdown = notes.empty() ? "No release notes available." : prepare_release_markdown(notes);
            auto styled = slint::StyledText::from_markdown(markdown);
            if (styled.has_value()) {
                (*ui)->set_release_notes(*styled);
            } else {
                klog("home", "renderer did not accept the release markdown, showing plain text");
                (*ui)->set_release_notes(slint::StyledText::from_plain_text(markdown));
            }

            (*ui)->set_release_title(title.c_str());
            (*ui)->set_release_tag(tag_label.c_str());
            (*ui)->set_release_status("");
            klog("home", "loaded release %s (%s) from GitHub", title.c_str(), tag_label.c_str());
        });
    }).detach();
}

void home_refresh(const slint::ComponentWeakHandle<MainWindow>& weak)
{
    g_window = weak;

    const AppSettings& s = app_settings();
    const bool fetch_news = !(s.perf_mode && s.news_disabled);
    const bool fetch_release = !(s.perf_mode && s.whats_new_disabled);
    if (!fetch_news && !fetch_release) {
        return;
    }
    klog("home", "loading news and release notes from GitHub");

    if (auto ui = weak.lock()) {
        if (fetch_news) {
            (*ui)->set_news_loading(true);
            (*ui)->set_news_error(false);
        }
        if (fetch_release && std::string((*ui)->get_release_title()).empty()) {
            (*ui)->set_release_status("Loading latest release...");
        }
    }

    if (fetch_news) {
        fetch_announcements();
    }
    if (fetch_release) {
        fetch_releases();
    }
}

void home_wire(const slint::ComponentWeakHandle<MainWindow>& weak)
{
    home_refresh(weak);
}
