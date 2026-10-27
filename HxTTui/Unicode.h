#pragma once
#include <string>
#include <string_view>

namespace Unicode {
    // Terminal columns a code point takes: 0 (control, combining, zero-width), 1, or 2 (wide/emoji).
    int width(char32_t cp);

    int width(std::u32string_view s);

    // Longest prefix of `s` that fits in `columns`.
    std::u32string_view fit(std::u32string_view s, int columns);
}
