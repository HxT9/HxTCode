#pragma once
#include <string>
#include <string_view>

// OSC 52: asks the terminal to put `utf8` on the system clipboard. Works over SSH too, in terminals that
// allow it (xterm, kitty, WezTerm, iTerm2, foot, tmux, Windows Terminal).
std::string osc52(std::string_view utf8);
