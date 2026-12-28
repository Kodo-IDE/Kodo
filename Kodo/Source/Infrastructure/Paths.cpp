// Licensed under GPL-v3.0

#include "Infrastructure/Paths.h"

std::string path_to_utf8(const std::filesystem::path& path)
{
    std::u8string u8 = path.u8string();
    return std::string(reinterpret_cast<const char*>(u8.data()), u8.size());
}

std::filesystem::path path_from_utf8(const std::string& text)
{
    std::u8string u8;
    u8.reserve(text.size());
    for (char c : text) {
        u8.push_back(static_cast<char8_t>(static_cast<unsigned char>(c)));
    }
    return std::filesystem::path(u8);
}
