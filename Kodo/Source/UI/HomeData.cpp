// Licensed under GPL-v3.0

#include "Log.h"
#include "mainwindow.h"

#include <slint.h>
#include <memory>
#include <string>
#include <vector>

static const char* kAnnouncementsMd = R"MD(
## v2.3 is here!
> 2026-11-17
This update features a redesigned UI built on a shared token system, a redesigned terminal with a larger, resizable sidebar, project-aware file icons in the Explorer, a major extension-engine upgrade with LangRules now running asynchronously in an isolated Insight worker (workspace diagnostics and diagnostic-aware code actions), announcement banners above the editor, and KodoIcons throughout the app.
---

## v2.4.0 is here!
> 2026-12-05
This update features Sticky Scroll, bookmarks with their own panel, Quick Actions in the Activity Bar, Signature Help, and a personalization layer built on local, on-device learning. The Command Palette and Quick Open are
3.5x faster, and workspace search now reads each file once for a 38% faster scan.
---

## v2.4.1 is here!
> 2026-12-05
This patch reworks the top toolbar so the Command Palette keeps a usable width on small displays, with secondary actions collapsing into a menu instead of squeezing it, and fixes display issues across the app, especially on narrower windows.
---

## v2.4.3a/b are here!
> 2026-12-19
These hotfixes fix a critical ghost pane issue in the split editor that could fire under certain conditions, as well as minor UI issues in the Settings menu.
---

## v2.4.3a/b is out now!
> 2026-12-19
~Banner~
These hotfixes fix a critical ghost pane issue in the split editor, as well as minor UI issues.
---
)MD";

struct Announcement {
    std::string title;
    std::string date;
    std::string body;
    std::string type = "News";
};

struct ReleaseNote {
    const char* title;
    const char* date;
    const char* body;
};

static const ReleaseNote kWhatsNewNotes[] = {
    { "v2.4.0 is here!", "December 5, 2026",
      "This update features Sticky Scroll, bookmarks with their own panel, Quick Actions in the Activity Bar, Signature Help, and a personalization layer built on local, on-device learning." },
    { "Sticky Scroll", "",
      "The class or structure you're working inside stays pinned to the top of the editor while you scroll, and clicking it takes you back to it." },
    { "Bookmarks", "",
      "Mark the lines you want to return to, label them, and jump between them across files." },
    { "Quick Actions", "",
      "A short list of actions that fit what you're doing right now, run with Ctrl + ." },
    { "Insight", "",
      "Kodo understands the code you're working in well enough to navigate it, flag problems and offer fixes." },
    { "Learning that stays on your device", "",
      "Kodo learns from the actions you actually complete and adapts Quick Actions and search ordering to match. That learning lives in a local file, and you can review, disable or reset it in Settings at any time." },
    { "A faster, smoother editor", "",
      "The Command Palette, project search and startup are noticeably quicker, and the interface has been polished throughout." },
    { "Fluent 2 preview", "",
      "Try Avalonia's next-generation theme engine from Appearance Settings." }
};

static std::string trim(const std::string& text)
{
    size_t start = text.find_first_not_of(" \t\r\n");
    if (start == std::string::npos) {
        return "";
    }
    size_t end = text.find_last_not_of(" \t\r\n");
    return text.substr(start, end - start + 1);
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
            if (flag == "Banner" || flag == "BANNER") {
                current.type = "Banner";
            } else if (flag == "Banner-Crit" || flag == "CRITICAL") {
                current.type = "Banner-Crit";
            }
        } else if (has_section && !line.empty()) {
            if (!current.body.empty() && line != "~Banner~") {
                current.body += "\n";
            }
            if (line != "~Banner~") {
                current.body += line;
            }
        }

        if (next == std::string::npos) {
            break;
        }
        pos = next + 1;
    }
    flush();

    return items;
}

void home_wire(MainWindow& win)
{
    std::vector<Announcement> items = parse_announcements(kAnnouncementsMd);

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

    auto whats_new = std::make_shared<slint::VectorModel<NewsEntry>>();
    for (const ReleaseNote& note : kWhatsNewNotes) {
        NewsEntry entry;
        entry.title = note.title;
        entry.date = note.date;
        entry.body = note.body;
        whats_new->push_back(entry);
    }

    win.set_banners(banners);
    win.set_news(news);
    win.set_whats_new(whats_new);

    klog("home", "loaded %d banner(s), %d news item(s), %d what's new item(s)",
         (int)banners->row_count(), (int)news->row_count(), (int)whats_new->row_count());
}
