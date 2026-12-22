// Licensed under GPL-v3.0

#pragma once

#include <cstdarg>
#include <cstdio>
#include <ctime>

inline void klog(const char* tag, const char* fmt, ...)
{
    std::time_t now = std::time(nullptr);
    std::tm tm{};
#ifdef _WIN32
    localtime_s(&tm, &now);
#else
    localtime_r(&now, &tm);
#endif

    char stamp[16];
    std::strftime(stamp, sizeof(stamp), "%H:%M:%S", &tm);

    char msg[1024];
    va_list args;
    va_start(args, fmt);
    std::vsnprintf(msg, sizeof(msg), fmt, args);
    va_end(args);

    std::printf("[%s] [%s] %s\n", stamp, tag, msg);
    std::fflush(stdout);
}
