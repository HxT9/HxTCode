#pragma once
#include <string>
#include <string_view>

namespace Unicode {
    // Terminal columns a code point takes: 0 (control, combining, zero-width), 1, or 2 (wide/emoji).
    int width(char32_t cp);

    // A cluster is what the user sees as one character: a base plus combining marks, skin tones and
    // variation selectors, emoji joined by ZWJ, or a pair of regional indicators (a flag).
    // End of the cluster that starts at `i`.
    size_t nextCluster(std::u32string_view s, size_t i);
    // Start of the cluster that ends at `i`.
    size_t prevCluster(std::u32string_view s, size_t i);
    // Columns one cluster takes.
    int clusterWidth(std::u32string_view cluster);

    // Sum of the clusters' widths.
    int width(std::u32string_view s);

    // Longest prefix of `s` that fits in `columns`, never cutting a cluster.
    std::u32string_view fit(std::u32string_view s, int columns);
}
