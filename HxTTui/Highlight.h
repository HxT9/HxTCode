#pragma once
#include "ScreenBuffer.h"
#include "Theme.h"

#include <string_view>
#include <vector>


// What a line leaves open for the next one: a block comment or a multi-line string.
struct HighlightState {
    int open = 0;
};

// True when highlightLine knows `language` (a fence tag such as "cpp", "py", "json", "bash", "diff").
bool knownLanguage(std::u32string_view language);

// One color per char of `line`, for code in `language`. Unknown languages get no colors (an empty result).
void highlightLine(std::u32string_view line, std::u32string_view language, HighlightState& state, std::vector<Color>& out);
