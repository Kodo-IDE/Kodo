// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Welcome.h"

#include <ctime>
#include <random>
#include <string>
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

Clock read_clock()
{
    std::time_t now = std::time(nullptr);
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

std::string holiday_greeting(const Clock& c)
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

void add(std::vector<std::string>& messages, const std::string& text, int weight)
{
    for (int i = 0; i < weight; ++i) {
        messages.push_back(text);
    }
}

}

bool kodo_birthday()
{
    Clock c = read_clock();
    return c.month == 4 && c.day == 18;
}

int kodo_birthday_age()
{
    Clock c = read_clock();
    int age = c.year - 2026;
    if (c.month < 4 || (c.month == 4 && c.day < 18)) {
        age--;
    }
    if (age < 0) {
        age = 0;
    }
    return age;
}

std::string kodo_birthday_line()
{
    return "Kodo turns " + std::to_string(kodo_birthday_age()) + " today! 🎂";
}

WelcomeMessage make_welcome_message()
{
    const Clock c = read_clock();
    const std::string dow = day_name(c.weekday);
    const std::string tod = time_of_day(c.hour);
    const std::string season = season_of(c.month);
    const bool birthday = kodo_birthday();

    static thread_local std::mt19937 rng(std::random_device{}());

    std::vector<std::string> messages;
    messages.reserve(64);

    std::string holiday = holiday_greeting(c);
    if (!holiday.empty()) {
        add(messages, holiday, 8);
    }

    if (birthday) {
        add(messages, kodo_birthday_line(), 5);
        messages.push_back("Happy birthday, Kodo! Thanks for coding with us 🎉");
        messages.push_back("It's Kodo's birthday! Let's celebrate with some great code 🎂");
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
        messages.push_back("Maximum daylight today. Plenty of time to ship.");
        messages.push_back("The sun's working overtime. You don't have to.");
    }

    if (c.month == 12 && c.day == solstice_day(c.year, 21.567)) {
        add(messages, "Happy Winter Solstice! The longest night of the year.", 8);
        messages.push_back("Longest night of the year - perfect for a long coding session.");
        messages.push_back("From here on, the days get longer. Keep going!");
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
        messages.push_back("It's Friday - let's ship something before the weekend!");
        messages.push_back("Friday energy. Let's make the most of it.");
    }
    if (c.weekday == 0 || c.weekday == 6) {
        messages.push_back("Weekend warrior mode: activated.");
        messages.push_back("No meetings on weekends. Just code.");
    }
    if (c.weekday == 1) {
        messages.push_back("New week, new bugs to squash.");
        messages.push_back("Monday's for the brave. Welcome back.");
    }

    if (tod != "night") {
        messages.push_back("Good " + tod + "!");
        messages.push_back("Good " + tod + ", ready to build?");
        messages.push_back("Good " + tod + ", let's get to it!");
        messages.push_back("It's a great " + tod + " to code!");
    }

    if (tod == "morning") {
        messages.push_back("Hey there, early bird!");
        messages.push_back("Rise and shine, let's code!");
        messages.push_back("Coffee in hand, let's ship something!");
        messages.push_back("A fresh day, a fresh start.");
        messages.push_back("Morning focus is unmatched.");
    }
    if (tod == "afternoon") {
        messages.push_back("Afternoon grind, let's go!");
        messages.push_back("Hope the day's treating you well!");
        messages.push_back("Halfway through the day, keep it up!");
        messages.push_back("Afternoon slump? Not here.");
    }
    if (tod == "evening") {
        messages.push_back("Fancy coding over a cup of tea?");
        messages.push_back("Winding down or just getting started?");
        messages.push_back("Evening sessions hit different.");
        messages.push_back("The day's winding down, but the code isn't.");
    }
    if (tod == "night") {
        messages.push_back("Hey there, night owl!");
        messages.push_back("Burning the midnight oil?");
        messages.push_back("The best code gets written at night.");
        messages.push_back("Still at it? Respect.");
        messages.push_back("Late night, great code.");
        messages.push_back("The quieter the world, the clearer the code.");
        messages.push_back("Dark outside, bright ideas inside.");
        messages.push_back("Another late one? Worth it.");
    }

    if (season == "winter") {
        messages.push_back("Warm up your fingers - it's time to code.");
        messages.push_back("Snow outside, cozy code inside.");
        messages.push_back("Winter's here - perfect excuse to stay in and ship.");
    }
    if (season == "spring") {
        messages.push_back("Spring energy - let's build something fresh.");
        messages.push_back("Spring cleaning? Let's refactor something too.");
        messages.push_back("New blossoms, new builds.");
    }
    if (season == "summer") {
        messages.push_back("Hot outside, hotter code.");
        messages.push_back("Summer vibes, sharp code.");
        messages.push_back("Long days, long streaks - let's keep building.");
    }
    if (season == "autumn") {
        messages.push_back("Cozy season, perfect for shipping features.");
        messages.push_back("Leaves are falling, but your code's holding up.");
        messages.push_back("Sweater weather, solid code.");
    }

    messages.push_back("Welcome back!");
    messages.push_back("Great to see you!");
    messages.push_back("Ready to code?");
    messages.push_back("What are we building today?");
    messages.push_back("Back at it again!");
    messages.push_back("Let's get to work!");
    messages.push_back("Happy " + dow + "!");

    static const char* tagline = "Code fast. Stay light.";
    if (rng() % 10000 == 0) {
        messages.push_back(tagline);
    }

    std::uniform_int_distribution<size_t> pick(0, messages.size() - 1);
    const std::string chosen = messages[pick(rng)];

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