#pragma once
#include "ScreenBuffer.h"

#include <string>
#include <string_view>
#include <vector>

namespace Theme {
    constexpr Color Heading = 0x5FAFFF;
    constexpr Color Code = 0xD7AF87;
    constexpr Color Quote = 0x8A8A8A;
}

// Renders a markdown subset into display text plus a style per char, with markers removed:
// # headings, ``` fenced blocks, `code`, **bold** / __bold__, *italic*, - / * / + bullets, > quotes.
// Unclosed inline markers stay literal, so half-streamed text renders sensibly.
// `styles` holds the caller's style per input char; markdown styling is layered on top.
void renderMarkdown(std::u32string_view text, const std::vector<Style>& styles,
    std::u32string& outText, std::vector<Style>& outStyles);
