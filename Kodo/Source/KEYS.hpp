#pragma once
#ifndef KODO_CORE
    #error "Access denied: plugins aren't allowed to use Kodo's keys."
#endif
#if __has_include("KEYS.private.hpp")
    #include "KEYS.private.hpp"
#else
#include <string>

namespace Kodo::KEYS
{
    inline std::string AptabaseKey() { return "PLACEHOLDER"; }
}
#endif