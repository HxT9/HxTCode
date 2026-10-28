#pragma once
#include "ScreenBuffer.h"

#include <string_view>
#include <vector>

namespace Theme {
    constexpr Color CodeText = 0xD4D4D4;
    constexpr Color Keyword = 0xC586C0;
    constexpr Color String = 0xCE9178;
    constexpr Color Comment = 0x6A9955;
    constexpr Color Number = 0xB5CEA8;
    constexpr Color Function = 0xDCDCAA;
    constexpr Color Variable = 0x9CDCFE;
    constexpr Color DiffAdded = 0x87D787;
    constexpr Color DiffRemoved = 0xFF8787;
    constexpr Color DiffHunk = 0x5FD7D7;
}

// What a line leaves open for the next one: a block comment or a multi-line string.
struct HighlightState {
    int open = 0;
};

// True when highlightLine knows `language` (a fence tag such as "cpp", "py", "json", "bash", "diff").
bool knownLanguage(std::u32string_view language);

// One color per char of `line`, for code in `language`. Unknown languages get no colors (an empty result).
void highlightLine(std::u32string_view line, std::u32string_view language, HighlightState& state, std::vector<Color>& out);
