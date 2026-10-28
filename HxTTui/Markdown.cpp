#include "Markdown.h"

namespace {
    enum class Kind { Blank, Fence, Heading, Bullet, Quote, Plain };

    struct Line {
        size_t begin;    // source range, newline excluded
        size_t end;
        Kind kind;
        size_t indent;   // leading spaces
        size_t content;  // where inline content starts
    };

    bool startsWith(std::u32string_view s, std::u32string_view prefix)
    {
        return s.substr(0, prefix.size()) == prefix;
    }

    Line classify(std::u32string_view text, size_t begin, size_t end)
    {
        Line line{ begin, end, Kind::Plain, 0, begin };
        while (begin + line.indent < end && text[begin + line.indent] == U' ')
            ++line.indent;
        std::u32string_view trimmed = text.substr(begin + line.indent, end - begin - line.indent);
        size_t at = begin + line.indent;

        if (trimmed.empty()) {
            line.kind = Kind::Blank;
        }
        else if (startsWith(trimmed, U"```")) {
            line.kind = Kind::Fence;
        }
        else if (size_t level = trimmed.find_first_not_of(U'#');
            level >= 1 && level <= 6 && level < trimmed.size() && trimmed[level] == U' ') {
            line.kind = Kind::Heading;
            line.content = at + level + 1;
        }
        else if (trimmed.size() >= 2 && (trimmed[0] == U'-' || trimmed[0] == U'*' || trimmed[0] == U'+') && trimmed[1] == U' ') {
            line.kind = Kind::Bullet;
            line.content = at + 2;
        }
        else if (trimmed[0] == U'>') {
            line.kind = Kind::Quote;
            line.content = at + 1 < end && text[at + 1] == U' ' ? at + 2 : at + 1;
        }
        return line;
    }

    // Lines after a paragraph's first one that keep it going (markdown "lazy continuation").
    bool continues(Kind group, Kind next)
    {
        switch (group) {
        case Kind::Quote:  return next == Kind::Quote || next == Kind::Plain;
        case Kind::Plain:
        case Kind::Bullet: return next == Kind::Plain;
        default:           return false;
        }
    }

    // Synthetic chars drawn at the start of a line (bullet, quote bar, continuation indent).
    struct Prefix {
        std::u32string chars;
        size_t styleFrom;  // source char whose caller style the prefix takes
        Color fg;
        uint8_t attrs;
    };

    struct Writer {
        std::u32string_view text;
        std::span<const Style> styles;
        std::u32string& outText;
        std::vector<Style>& outStyles;

        // The paragraph being rendered: source indices of its content, newlines between lines included,
        // and the prefix to draw after each of those newlines.
        std::vector<size_t> seq;
        std::vector<int> prefixAfter;
        std::vector<Prefix> prefixes;

        Style sourceStyle(size_t i) const
        {
            return i < styles.size() ? styles[i] : Style{};
        }

        // Markdown colors only apply where the caller didn't pick one.
        void emit(char32_t ch, Style style, Color fg, uint8_t attrs)
        {
            if (style.fg == DefaultColor)
                style.fg = fg;
            style.attrs |= attrs;
            outText += ch;
            outStyles.push_back(style);
        }

        void copySource(size_t i, Color fg, uint8_t attrs)
        {
            emit(text[i], sourceStyle(i), fg, attrs);
        }

        void emitPrefix(const Prefix& prefix)
        {
            for (char32_t ch : prefix.chars)
                emit(ch, sourceStyle(prefix.styleFrom), prefix.fg, prefix.attrs);
        }

        char32_t at(size_t p) const { return text[seq[p]]; }

        // Copies a paragraph char; a line break also draws the next line's prefix in its own style.
        void copy(size_t p, Color fg, uint8_t attrs)
        {
            copySource(seq[p], fg, attrs);
            if (prefixAfter[p] >= 0)
                emitPrefix(prefixes[prefixAfter[p]]);
        }

        size_t findClosing(size_t from, size_t end, std::u32string_view marker) const
        {
            for (size_t p = from; p + marker.size() <= end; ++p) {
                bool match = true;
                for (size_t k = 0; k < marker.size() && match; ++k)
                    match = at(p + k) == marker[k];
                if (match)
                    return p;
            }
            return end;
        }

        void inlineSpan(size_t begin, size_t end, Color fg, uint8_t attrs)
        {
            size_t p = begin;
            while (p < end) {
                char32_t ch = at(p);

                if (ch == U'`') {
                    size_t close = findClosing(p + 1, end, U"`");
                    if (close < end && close > p + 1) {
                        for (size_t k = p + 1; k < close; ++k)
                            copy(k, Theme::Code, attrs);
                        p = close + 1;
                        continue;
                    }
                }

                bool doubleStar = ch == U'*' && p + 1 < end && at(p + 1) == U'*';
                bool doubleUnderscore = ch == U'_' && p + 1 < end && at(p + 1) == U'_';
                if (doubleStar || doubleUnderscore) {
                    std::u32string_view marker = doubleStar ? U"**" : U"__";
                    size_t close = findClosing(p + 2, end, marker);
                    if (close < end && close > p + 2) {
                        inlineSpan(p + 2, close, fg, attrs | Attr::Bold);
                        p = close + 2;
                        continue;
                    }
                }
                else if (ch == U'*' && p + 1 < end && at(p + 1) != U' ' && at(p + 1) != U'\n') {
                    size_t close = findClosing(p + 1, end, U"*");
                    if (close < end && close > p + 1 && at(close - 1) != U' ') {
                        inlineSpan(p + 1, close, fg, attrs | Attr::Italic);
                        p = close + 1;
                        continue;
                    }
                }

                copy(p, fg, attrs);
                ++p;
            }
        }

        Prefix linePrefix(Kind group, const Line& first, const Line& line, bool isFirst) const
        {
            switch (group) {
            case Kind::Bullet:
                if (isFirst)
                    return { std::u32string(first.indent, U' ') + U"\x2022 ", line.begin + line.indent, DefaultColor, Attr::None };
                return { std::u32string(first.indent + 2, U' '), line.begin, DefaultColor, Attr::None };
            case Kind::Quote:
                return { U"\x2502 ", line.begin + line.indent, Theme::Quote, Attr::None };
            default:
                return { U"", line.begin, DefaultColor, Attr::None };
            }
        }

        // Where a line's inline content starts within its paragraph.
        size_t contentStart(Kind group, const Line& line, bool isFirst) const
        {
            if (isFirst || line.kind == Kind::Quote)
                return line.content;
            // Lazy lines: a plain paragraph keeps their spacing, other blocks re-indent them.
            return group == Kind::Plain ? line.begin : line.begin + line.indent;
        }

        void paragraph(const std::vector<Line>& lines, size_t first, size_t last)
        {
            Kind group = lines[first].kind;
            Color fg = DefaultColor;
            uint8_t attrs = Attr::None;
            if (group == Kind::Heading) {
                fg = Theme::Heading;
                attrs = Attr::Bold;
            }
            else if (group == Kind::Quote) {
                fg = Theme::Quote;
                attrs = Attr::Italic;
            }

            seq.clear();
            prefixAfter.clear();
            prefixes.clear();

            for (size_t li = first; li <= last; ++li) {
                const Line& line = lines[li];
                bool isFirst = li == first;
                if (!isFirst) {
                    // The previous line's newline, followed by this line's prefix.
                    prefixes.push_back(linePrefix(group, lines[first], line, false));
                    seq.push_back(lines[li - 1].end);
                    prefixAfter.push_back(static_cast<int>(prefixes.size()) - 1);
                }
                for (size_t k = contentStart(group, line, isFirst); k < line.end; ++k) {
                    seq.push_back(k);
                    prefixAfter.push_back(-1);
                }
            }

            emitPrefix(linePrefix(group, lines[first], lines[first], true));
            inlineSpan(0, seq.size(), fg, attrs);
        }
    };
}

void renderMarkdown(std::u32string_view text, std::span<const Style> styles,
    std::u32string& outText, std::vector<Style>& outStyles, MarkdownResume* resume)
{
    outText.clear();
    outStyles.clear();
    outText.reserve(text.size());
    outStyles.reserve(text.size());

    std::vector<Line> lines;
    for (size_t start = 0;;) {
        size_t end = text.find(U'\n', start);
        bool last = end == std::u32string_view::npos;
        lines.push_back(classify(text, start, last ? text.size() : end));
        if (last)
            break;
        start = end + 1;
    }

    Writer writer{ text, styles, outText, outStyles };
    auto newlineAfter = [&](size_t li) {
        if (li + 1 < lines.size())
            writer.copySource(lines[li].end, DefaultColor, Attr::None);
    };

    bool inFence = false;
    size_t li = 0;
    while (li < lines.size()) {
        const Line& line = lines[li];

        // After a blank line or a closing fence nothing carries over: no paragraph, no open fence.
        if (resume && li > 0 && !inFence && (lines[li - 1].kind == Kind::Blank || lines[li - 1].kind == Kind::Fence))
            *resume = { line.begin, outText.size() };

        // Fences vanish, newline included.
        if (line.kind == Kind::Fence) {
            inFence = !inFence;
            ++li;
            continue;
        }

        if (inFence) {
            for (size_t k = line.begin; k < line.end; ++k)
                writer.copySource(k, Theme::Code, Attr::None);
            newlineAfter(li);
            ++li;
            continue;
        }

        if (line.kind == Kind::Blank) {
            for (size_t k = line.begin; k < line.end; ++k)
                writer.copySource(k, DefaultColor, Attr::None);
            newlineAfter(li);
            ++li;
            continue;
        }

        size_t last = li;
        while (last + 1 < lines.size() && continues(line.kind, lines[last + 1].kind))
            ++last;

        writer.paragraph(lines, li, last);
        newlineAfter(last);
        li = last + 1;
    }
}
