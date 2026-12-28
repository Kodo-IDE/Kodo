// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Services/Settings.h"
#include "Welcome.h"

#include <cctype>
#include <ctime>
#include <random>
#include <string>
#include <string_view>
#include <vector>

namespace {

struct Clock {
    int year = 0;
    int month = 0;
    int day = 0;
    int weekday = 0;
    int hour = 0;
    int minute = 0;
    int day_of_year = 0;
};

int timezone_offset_hours()
{
    const std::string text = app_settings().user_timezone;
    std::string trimmed;
    for (char c : text) {
        if (!std::isspace(static_cast<unsigned char>(c))) {
            trimmed += c;
        }
    }
    if (trimmed.empty()) {
        return 0;
    }
    size_t pos = 0;
    int sign = 1;
    if (trimmed[pos] == '+') {
        ++pos;
    } else if (trimmed[pos] == '-') {
        sign = -1;
        ++pos;
    }
    if (pos >= trimmed.size()) {
        return 0;
    }
    int value = 0;
    for (; pos < trimmed.size(); ++pos) {
        if (!std::isdigit(static_cast<unsigned char>(trimmed[pos]))) {
            return 0;
        }
        value = value * 10 + (trimmed[pos] - '0');
    }
    if (value > 14) {
        return 0;
    }
    return sign * value;
}

bool southern_hemisphere()
{
    const int mode = app_settings().user_hemisphere;
    if (mode == 1) {
        return false;
    }
    if (mode == 2) {
        return true;
    }
    std::string country = app_settings().user_country;
    for (char& c : country) {
        c = static_cast<char>(std::toupper(static_cast<unsigned char>(c)));
    }
    static const char* southern[] = {
        "AO", "AR", "AU", "BO", "BR", "BW", "CL", "EC", "FJ", "ID", "MG", "MZ", "NA",
        "NZ", "PE", "PG", "PY", "TZ", "UY", "ZA", "ZM", "ZW"
    };
    for (const char* code : southern) {
        if (country == code) {
            return true;
        }
    }
    return false;
}

std::string user_name()
{
    const std::string text = app_settings().user_name;
    size_t start = 0;
    size_t end = text.size();
    while (start < end && std::isspace(static_cast<unsigned char>(text[start]))) {
        ++start;
    }
    while (end > start && std::isspace(static_cast<unsigned char>(text[end - 1]))) {
        --end;
    }
    return text.substr(start, end - start);
}

Clock read_clock()
{
    std::time_t now = std::time(nullptr);
    const int offset = timezone_offset_hours();
    if (offset != 0) {
        now += static_cast<std::time_t>(offset) * 3600;
    }
    std::tm tm{};
#ifdef _WIN32
    localtime_s(&tm, &now);
#else
    localtime_r(&now, &tm);
#endif

    Clock c;
    c.year = tm.tm_year + 1900;
    c.month = tm.tm_mon + 1;
    c.day = tm.tm_mday;
    c.weekday = tm.tm_wday;
    c.hour = tm.tm_hour;
    c.minute = tm.tm_min;
    c.day_of_year = tm.tm_yday + 1;
    return c;
}

const char* day_name(int weekday)
{
    static const char* names[] = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };
    return names[weekday % 7];
}

std::string time_of_day(int hour)
{
    if (hour < 6) return "night";
    if (hour < 12) return "morning";
    if (hour < 17) return "afternoon";
    if (hour < 22) return "evening";
    return "night";
}

std::string season_of(int month)
{
    if (southern_hemisphere()) {
        if (month == 12 || month <= 2) return "summer";
        if (month <= 5) return "autumn";
        if (month <= 8) return "winter";
        return "spring";
    }
    if (month == 12 || month <= 2) return "winter";
    if (month <= 5) return "spring";
    if (month <= 8) return "summer";
    return "autumn";
}

// Approximate day of the month (UTC) of the June/December solstice, 2000-2099.
int solstice_day(int year, double base)
{
    const int y = year - 2000;
    return static_cast<int>(base + 0.24219 * y - y / 4);
}

std::string_view holiday_greeting(const Clock& c)
{
    int m = c.month;
    int d = c.day;
    if (m == 1 && d == 1) return "Happy New Year!";
    if (m == 12 && d == 31) return "Happy New Year's Eve!";
    if (m == 12 && d == 25) return "Merry Christmas!";
    if (m == 12 && d == 24) return "Happy Christmas Eve!";
    if (m == 12 && d == 26) return "Happy Kwanzaa!";
    if (m == 10 && d == 31) return "Happy Halloween!";
    if (m == 2 && d == 14) return "Happy Valentine's Day!";
    if (m == 4 && d == 1) return "Happy April Fools'! (Or is it?)";
    if (m == 3 && d == 8) return "Happy International Women's Day!";
    if (m == 4 && d == 22) return "Happy Earth Day!";
    if (m == 5 && d == 5) return "¡Feliz Cinco de Mayo!";
    if (m == 6 && d == 5) return "Happy World Environment Day!";
    if (m == 9 && d == 21) return "Happy International Day of Peace!";
    if (m == 12 && d == 10) return "Happy Human Rights Day!";
    if (m == 10 && d == 29) return "Happy World Coding Day! Keep building something great.";
    if (m == 2 && d == 29) return "Leap Day! Enjoy the extra day - it only comes around every 4 years.";
    if (m == 3 && d == 14) return "Happy Pi Day! 3.14159265...";
    if (m == 3 && d == 17) return "Happy St. Patrick's Day!";
    if (m == 3 && d == 31) return "World Backup Day! Have you pushed your work?";
    if (m == 5 && d == 1) return "Happy May Day!";
    if (m == 5 && d == 4) return "May the 4th be with you!";
    if (m == 9 && d == 19) return "Ahoy! It's Talk Like a Pirate Day!";
    if (m == 10 && d == 5) return "Happy World Teachers' Day!";
    if (m == 11 && d == 30) return "Computer Security Day! Time to check those passwords.";
    // Easter eggs
    if (m == 9 && d == 8) return "Psst... it's one of Kodo's devs' birthday today! 🎂";
    if (m == 7 && d == 29) return "Psst... it's one of Kodo's devs' birthday today! 🎂";
    return "";
}

void add(std::vector<std::string_view>& messages, std::string_view text, int weight)
{
    messages.insert(messages.end(), weight, text);
}

bool is_kodo_birthday(const Clock& c)
{
    return c.month == 4 && c.day == 18;
}

int kodo_age(const Clock& c)
{
    int age = c.year - 2026;
    if (c.month < 4 || (c.month == 4 && c.day < 18)) {
        age--;
    }
    return age < 0 ? 0 : age;
}

std::string birthday_line(const Clock& c)
{
    return "Kodo turns " + std::to_string(kodo_age(c)) + " today! 🎂";
}

}

bool kodo_birthday()
{
    return is_kodo_birthday(read_clock());
}

int kodo_birthday_age()
{
    return kodo_age(read_clock());
}

std::string kodo_birthday_line()
{
    return birthday_line(read_clock());
}

WelcomeMessage make_welcome_message()
{
    const Clock c = read_clock();
    const std::string dow = day_name(c.weekday);
    const std::string tod = time_of_day(c.hour);
    const std::string season = season_of(c.month);
    const bool birthday = is_kodo_birthday(c);

    const std::string age_line = birthday ? birthday_line(c) : std::string();
    const std::string good = "Good " + tod;
    const std::string hello = good + "!";
    const std::string hello_build = good + ", ready to build?";
    const std::string hello_go = good + ", let's get to it!";
    const std::string great_time = "It's a great " + tod + " to code!";
    const std::string happy_day = "Happy " + dow + "!";
    const std::string name = user_name();
    const std::string name_good = (!name.empty() && tod != "night") ? ("Good " + tod + ", " + name + "!") : std::string();
    const std::string name_ready = name.empty() ? std::string() : ("Hey " + name + "! Ready to build?");
    const std::string name_welcome = name.empty() ? std::string() : ("Welcome back, " + name + "!");
    const std::string name_go = name.empty() ? std::string() : ("Let's go, " + name + "!");
    const std::string name_great = name.empty() ? std::string() : ("Great to see you again, " + name + "!");
    const std::string name_session = name.empty() ? std::string() : ("Ready for another session, " + name + "?");
    const std::string name_build = name.empty() ? std::string() : ("Time to build something great, " + name + "!");
    const std::string name_workspace = name.empty() ? std::string() : ("Your workspace is ready, " + name + ".");

    static thread_local std::mt19937 rng(std::random_device{}());

    std::vector<std::string_view> messages;
    messages.reserve(64);

    const std::string_view holiday = holiday_greeting(c);
    if (!holiday.empty()) {
        add(messages, holiday, 8);
    }

    if (birthday) {
        add(messages, age_line, 5);
        messages.insert(messages.end(), {
            "Happy birthday, Kodo! Thanks for coding with us 🎉",
            "It's Kodo's birthday! Let's celebrate with some great code 🎂",
        });
    }

    if (!name.empty()) {
        if (!name_good.empty()) {
            messages.push_back(name_good);
        }
        messages.insert(messages.end(), { name_ready, name_welcome, name_go, name_great, name_session, name_build, name_workspace });
    }

    if (c.minute == 11 && (c.hour == 11 || c.hour == 23)) {
        add(messages, "11:11! Make a wish!", 8);
    }

    if (c.weekday == 5 && c.day == 13) {
        add(messages, "Friday the 13th... may your builds stay bug-free!", 8);
        messages.push_back("Unlucky for some, lucky for your commit history?");
    }

    if (c.day_of_year == 256) {
        add(messages, "Happy Programmer's Day! Day 256 of the year - fitting, isn't it?", 8);
    }

    // Northern Hemisphere seasons
    if (c.month == 6 && c.day == solstice_day(c.year, 21.075)) {
        add(messages, "Happy Summer Solstice! The longest day of the year.", 8);
        messages.insert(messages.end(), {
            "Maximum daylight today. Plenty of time to ship.",
            "The sun's working overtime. You don't have to.",
        });
    }

    if (c.month == 12 && c.day == solstice_day(c.year, 21.567)) {
        add(messages, "Happy Winter Solstice! The longest night of the year.", 8);
        messages.insert(messages.end(), {
            "Longest night of the year - perfect for a long coding session.",
            "From here on, the days get longer. Keep going!",
        });
    }

    if (c.month == 12 && c.day == 31 && c.hour == 23) {
        add(messages, "Almost midnight - one more commit before the new year?", 8);
        messages.push_back("The countdown's on. Ship it before the ball drops!");
    }

    static const char* weekday_messages[] = {
        "Sunday coding session - the quiet grind.",
        "Monday? Let's make it count.",
        "Tuesday momentum - keep it going!",
        "Midweek check-in - still crushing it?",
        "Almost Friday - don't stop now!",
        "Happy Friday! Let's finish strong.",
        "Coding on a Saturday - respect.",
    };
    messages.push_back(weekday_messages[c.weekday % 7]);

    if (c.weekday == 5) {
        messages.insert(messages.end(), {
            "It's Friday - let's ship something before the weekend!",
            "Friday energy. Let's make the most of it.",
        });
    }
    if (c.weekday == 0 || c.weekday == 6) {
        messages.insert(messages.end(), {
            "Weekend warrior mode: activated.",
            "No meetings on weekends. Just code.",
        });
    }
    if (c.weekday == 1) {
        messages.insert(messages.end(), {
            "New week, new bugs to squash.",
            "Monday's for the brave. Welcome back.",
        });
    }

    if (tod != "night") {
        messages.insert(messages.end(), {
            hello,
            hello_build,
            hello_go,
            great_time,
        });
    }

    if (tod == "morning") {
        messages.insert(messages.end(), {
            "Hey there, early bird!",
            "Rise and shine, let's code!",
            "Coffee in hand, let's ship something!",
            "A fresh day, a fresh start.",
            "Morning focus is unmatched.",
        });
    }
    if (tod == "afternoon") {
        messages.insert(messages.end(), {
            "Afternoon grind, let's go!",
            "Hope the day's treating you well!",
            "Halfway through the day, keep it up!",
            "Afternoon slump? Not here.",
        });
    }
    if (tod == "evening") {
        messages.insert(messages.end(), {
            "Fancy coding over a cup of tea?",
            "Winding down or just getting started?",
            "Evening sessions hit different.",
            "The day's winding down, but the code isn't.",
        });
    }
    if (tod == "night") {
        messages.insert(messages.end(), {
            "Hey there, night owl!",
            "Burning the midnight oil?",
            "The best code gets written at night.",
            "Still at it? Respect.",
            "Late night, great code.",
            "The quieter the world, the clearer the code.",
            "Dark outside, bright ideas inside.",
            "Another late one? Worth it.",
        });
    }

    if (season == "winter") {
        messages.insert(messages.end(), {
            "Warm up your fingers - it's time to code.",
            "Snow outside, cozy code inside.",
            "Winter's here - perfect excuse to stay in and ship.",
        });
    }
    if (season == "spring") {
        messages.insert(messages.end(), {
            "Spring energy - let's build something fresh.",
            "Spring cleaning? Let's refactor something too.",
            "New blossoms, new builds.",
        });
    }
    if (season == "summer") {
        messages.insert(messages.end(), {
            "Hot outside, hotter code.",
            "Summer vibes, sharp code.",
            "Long days, long streaks - let's keep building.",
        });
    }
    if (season == "autumn") {
        messages.insert(messages.end(), {
            "Cozy season, perfect for shipping features.",
            "Leaves are falling, but your code's holding up.",
            "Sweater weather, solid code.",
        });
    }

    messages.insert(messages.end(), {
        "Welcome back!",
        "Great to see you!",
        "Ready to code?",
        "What are we building today?",
        "Back at it again!",
        "Let's get to work!",
        happy_day,
    });

    static const char* tagline = "Code fast. Stay light.";
    if (rng() % 10000 == 0) {
        messages.push_back(tagline);
    }

    std::uniform_int_distribution<size_t> pick(0, messages.size() - 1);
    const std::string_view chosen = messages[pick(rng)];

    WelcomeMessage out;
    if (chosen == tagline) {
        out.text = "Code fast. Stay ";
        out.accent = "light.";
    } else {
        out.text = chosen;
    }

    klog("welcome", "greeting: %s%s", out.text.c_str(), out.accent.c_str());
    return out;
}