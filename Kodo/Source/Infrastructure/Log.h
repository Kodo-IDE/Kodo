// Licensed under GPL-v3.0

#pragma once

#include <cstdarg>
#include <cstdio>
#include <ctime>

#if defined(__GNUC__) || defined(__clang__)
__attribute__((format(printf, 2, 3)))
#endif
inline void klog(const char* tag, const char* fmt, ...)
{
    const std::time_t now = std::time(nullptr);
    std::tm tm{};
#ifdef _WIN32
    localtime_s(&tm, &now);
#else
    localtime_r(&now, &tm);
#endif

    char line[1280];
    constexpr int cap = sizeof(line) - 1;

    int len = std::snprintf(line, cap, "[%02d:%02d:%02d] [%s] ",
                            tm.tm_hour, tm.tm_min, tm.tm_sec, tag);
    if (len < 0) return;
    if (len >= cap) len = cap - 1;

    va_list args;
    va_start(args, fmt);
    const int n = std::vsnprintf(line + len, cap - len, fmt, args);
    va_end(args);

    if (n > 0) len += (n < cap - len) ? n : cap - len - 1;
    line[len++] = '\n';

    std::fwrite(line, 1, static_cast<std::size_t>(len), stdout);
    std::fflush(stdout);
}