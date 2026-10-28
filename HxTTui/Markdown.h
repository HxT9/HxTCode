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
    constexpr Color Rule = 0x6C6C6C;
    constexpr Color Link = 0x6CB6FF;
    constexpr Color Done = 0x87D787;
}

// Renders a markdown subset into display text plus a style per char, with markers removed:
// # headings, ``` fenced blocks (colored when the language is known, see Highlight.h), `code`,
// **bold** / __bold__, *italic*, ~~strike~~, [links](url), <url> and bare http(s) URLs,
// - / * / + bullets and 1. / 1) numbered items (nested by indent), - [ ] / - [x] task boxes,
// > quotes, --- rules and | pipe | tables |.
// Unclosed inline markers stay literal, so half-streamed text renders sensibly.
// `styles` holds the caller's style per input char; markdown styling is layered on top.
//
// `width` > 0 fits tables and rules to that many columns; 0 draws them at their natural size.
// `usesWidth`, when given, is set to whether the result depends on `width`.
//
// `resume`, when given, gets the last line where rendering can start over: rendering
// text[resume.source..] on its own and appending it to the first resume.output chars of this result
// gives the same as rendering all of `text` (at the same width). Both stay 0 when there's no such line.
struct MarkdownResume {
    size_t source = 0;
    size_t output = 0;
};

void renderMarkdown(std::u32string_view text, std::span<const Style> styles,
    std::u32string& outText, std::vector<Style>& outStyles, MarkdownResume* resume = nullptr,
    int width = 0, bool* usesWidth = nullptr);
