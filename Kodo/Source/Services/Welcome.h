// Licensed under GPL-v3.0

#pragma once

#include <string>

struct WelcomeMessage {
    std::string text;
    std::string accent;
};

WelcomeMessage make_welcome_message();
bool kodo_birthday();
int kodo_birthday_age();
std::string kodo_birthday_line();
