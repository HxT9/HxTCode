#pragma once
#include "ScreenBuffer.h"

#include <span>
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
//
// `resume`, when given, gets the last line where rendering can start over: rendering
// text[resume.source..] on its own and appending it to the first resume.output chars of this result
// gives the same as rendering all of `text`. Both stay 0 when there's no such line.
struct MarkdownResume {
    size_t source = 0;
    size_t output = 0;
};

void renderMarkdown(std::u32string_view text, std::span<const Style> styles,
    std::u32string& outText, std::vector<Style>& outStyles, MarkdownResume* resume = nullptr);
