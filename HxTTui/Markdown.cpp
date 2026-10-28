#include "Markdown.h"
#include "Highlight.h"
#include "Unicode.h"
#include "Widgets.h"

#include <algorithm>

namespace {
    enum class Kind { Blank, Fence, Heading, Bullet, Ordered, Quote, Rule, Plain };

    struct Line {
        size_t begin;    // source range, newline excluded
        size_t end;
        Kind kind;
        size_t indent;   // leading spaces
        size_t content;  // where inline content starts
        size_t marker;   // numbered items: where the number ends ("12." included)
        int task;        // bullets: -1 no box, 0 "[ ]", 1 "[x]"
    };

    bool startsWith(std::u32string_view s, std::u32string_view prefix)
    {
        return s.substr(0, prefix.size()) == prefix;
    }

    bool isDigit(char32_t ch)
    {
        return ch >= U'0' && ch <= U'9';
    }

    bool isAlnum(char32_t ch)
    {
        return isDigit(ch) || (ch >= U'a' && ch <= U'z') || (ch >= U'A' && ch <= U'Z');
    }

    // "---", "***", "___", spaces allowed in between.
    bool isRule(std::u32string_view trimmed)
    {
        char32_t mark = trimmed[0];
        if (mark != U'-' && mark != U'*' && mark != U'_')
            return false;
        int count = 0;
        for (char32_t ch : trimmed) {
            if (ch == mark)
                ++count;
            else if (ch != U' ')
                return false;
        }
        return count >= 3;
    }

    Line classify(std::u32string_view text, size_t begin, size_t end)
    {
        Line line{ begin, end, Kind::Plain, 0, begin, begin, -1 };
        while (begin + line.indent < end && text[begin + line.indent] == U' ')
            ++line.indent;
        std::u32string_view trimmed = text.substr(begin + line.indent, end - begin - line.indent);
        size_t at = begin + line.indent;

        if (trimmed.empty()) {
            line.kind = Kind::Blank;
        }
        else if (startsWith(trimmed, U"```")) {
            line.kind = Kind::Fence;
            line.content = at + 3;
        }
        else if (size_t level = trimmed.find_first_not_of(U'#');
            level >= 1 && level <= 6 && level < trimmed.size() && trimmed[level] == U' ') {
            line.kind = Kind::Heading;
            line.content = at + level + 1;
        }
        else if (isRule(trimmed)) {
            line.kind = Kind::Rule;
        }
        else if (trimmed.size() >= 2 && (trimmed[0] == U'-' || trimmed[0] == U'*' || trimmed[0] == U'+') && trimmed[1] == U' ') {
            line.kind = Kind::Bullet;
            line.content = at + 2;
            std::u32string_view box = trimmed.substr(2, 3);
            bool boxEnds = trimmed.size() == 5 || (trimmed.size() > 5 && trimmed[5] == U' ');
            if (boxEnds && (box == U"[ ]" || box == U"[x]" || box == U"[X]")) {
                line.task = box[1] == U' ' ? 0 : 1;
                line.content = std::min(end, at + 6);
            }
        }
        else if (size_t digits = trimmed.find_first_not_of(U"0123456789");
            digits >= 1 && digits <= 9 && digits + 1 < trimmed.size()
            && (trimmed[digits] == U'.' || trimmed[digits] == U')') && trimmed[digits + 1] == U' ') {
            line.kind = Kind::Ordered;
            line.marker = at + digits + 1;
            line.content = at + digits + 2;
        }
        else if (trimmed[0] == U'>') {
            line.kind = Kind::Quote;
            line.content = at + 1 < end && text[at + 1] == U' ' ? at + 2 : at + 1;
        }
        return line;
    }

    bool isList(Kind kind)
    {
        return kind == Kind::Bullet || kind == Kind::Ordered;
    }

    // Lines after a paragraph's first one that keep it going (markdown "lazy continuation").
    bool continues(Kind group, Kind next)
    {
        switch (group) {
        case Kind::Quote:   return next == Kind::Quote || next == Kind::Plain;
        case Kind::Plain:
        case Kind::Bullet:
        case Kind::Ordered: return next == Kind::Plain;
        default:            return false;
        }
    }

    // --- Tables ---

    struct Range {
        size_t begin;
        size_t end;
    };

    Range trimmed(std::u32string_view text, size_t begin, size_t end)
    {
        while (begin < end && text[begin] == U' ')
            ++begin;
        while (end > begin && text[end - 1] == U' ')
            --end;
        return { begin, end };
    }

    // The cells of a "| a | b |" row; the outer pipes are optional, "\|" and pipes in `code` don't split.
    std::vector<Range> splitCells(std::u32string_view text, const Line& line)
    {
        Range row = trimmed(text, line.begin, line.end);
        size_t begin = row.begin;
        size_t end = row.end;
        if (begin < end && text[begin] == U'|')
            ++begin;
        if (end > begin && text[end - 1] == U'|' && !(end - 1 > begin && text[end - 2] == U'\\'))
            --end;

        std::vector<Range> cells;
        bool inCode = false;
        size_t start = begin;
        for (size_t k = begin; k < end; ++k) {
            if (text[k] == U'\\' && k + 1 < end && text[k + 1] == U'|')
                ++k;
            else if (text[k] == U'`')
                inCode = !inCode;
            else if (text[k] == U'|' && !inCode) {
                cells.push_back(trimmed(text, start, k));
                start = k + 1;
            }
        }
        cells.push_back(trimmed(text, start, end));
        return cells;
    }

    bool hasPipe(std::u32string_view text, const Line& line)
    {
        return text.substr(line.begin, line.end - line.begin).find(U'|') != std::u32string_view::npos;
    }

    enum class Align { Left, Center, Right };

    // "|:---|---:|" under a header: how each column aligns. Empty if the line isn't one.
    std::vector<Align> delimiterRow(std::u32string_view text, const Line& line)
    {
        std::vector<Align> aligns;
        if (line.kind == Kind::Blank || line.kind == Kind::Fence || !hasPipe(text, line))
            return aligns;
        for (const Range& cell : splitCells(text, line)) {
            std::u32string_view s = text.substr(cell.begin, cell.end - cell.begin);
            bool left = !s.empty() && s.front() == U':';
            bool right = s.size() > 1 && s.back() == U':';
            std::u32string_view dashes = s.substr(left ? 1 : 0, s.size() - (left ? 1 : 0) - (right ? 1 : 0));
            if (dashes.empty() || dashes.find_first_not_of(U'-') != std::u32string_view::npos)
                return {};
            aligns.push_back(left && right ? Align::Center : right ? Align::Right : Align::Left);
        }
        return aligns;
    }

    // A header row followed by a matching delimiter row.
    bool tableStartsAt(std::u32string_view text, const std::vector<Line>& lines, size_t li)
    {
        const Line& head = lines[li];
        if (head.kind == Kind::Blank || head.kind == Kind::Fence || li + 1 >= lines.size() || !hasPipe(text, head))
            return false;
        std::vector<Align> aligns = delimiterRow(text, lines[li + 1]);
        return !aligns.empty() && aligns.size() == splitCells(text, head).size();
    }

    int displayWidth(std::u32string_view s)
    {
        int width = 0;
        for (size_t i = 0; i < s.size();) {
            size_t next = Unicode::nextCluster(s, i);
            width += Unicode::clusterWidth(s.substr(i, next - i));
            i = next;
        }
        return width;
    }

    // Shrinks column widths so they add up to at most `room`, cutting the widest first.
    void fitColumns(std::vector<int>& widths, int room)
    {
        int total = 0;
        for (int w : widths)
            total += w;
        if (total <= room || room < static_cast<int>(widths.size()))
            return;

        // The largest cap that still fits, then the cells left over go to the capped columns.
        int low = 1;
        int high = *std::max_element(widths.begin(), widths.end());
        auto capped = [&](int cap) {
            int sum = 0;
            for (int w : widths)
                sum += std::min(w, cap);
            return sum;
        };
        while (low < high) {
            int mid = (low + high + 1) / 2;
            if (capped(mid) <= room)
                low = mid;
            else
                high = mid - 1;
        }
        int spare = room - capped(low);
        for (int& w : widths) {
            if (w > low) {
                w = low + (spare > 0 ? 1 : 0);
                spare = std::max(0, spare - 1);
            }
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
        void emit(char32_t ch, Style style, Color fg, uint8_t attrs, uint32_t link = 0)
        {
            if (style.fg == DefaultColor)
                style.fg = fg;
            style.attrs |= attrs;
            if (link)
                style.link = link;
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

        bool matches(size_t p, size_t end, std::u32string_view s) const
        {
            if (p + s.size() > end)
                return false;
            for (size_t k = 0; k < s.size(); ++k)
                if (at(p + k) != s[k])
                    return false;
            return true;
        }

        bool urlAt(size_t p, size_t end) const
        {
            return matches(p, end, U"https://") || matches(p, end, U"http://");
        }

        // End of a bare URL: up to a space, minus the punctuation a sentence puts after it.
        size_t urlEnd(size_t p, size_t end) const
        {
            size_t q = p;
            int parens = 0;
            while (q < end) {
                char32_t ch = at(q);
                if (ch == U' ' || ch == U'\n' || ch == U'<' || ch == U'>' || ch == U'"' || ch == U'`')
                    break;
                parens += ch == U'(' ? 1 : ch == U')' ? -1 : 0;
                ++q;
            }
            while (q > p) {
                char32_t last = at(q - 1);
                bool unmatched = last == U')' && parens < 0;
                if (!unmatched && std::u32string_view(U".,:;!?'*_").find(last) == std::u32string_view::npos)
                    break;
                parens += unmatched ? 1 : 0;
                --q;
            }
            return q;
        }

        uint32_t linkOf(size_t from, size_t to) const
        {
            std::u32string url;
            for (size_t k = from; k < to; ++k)
                if (at(k) != U'\n')
                    url += at(k);
            // [text](url "title"): the title isn't part of the target.
            url.erase(std::min(url.size(), url.find(U' ')));
            return linkId(url);
        }

        // Copies a paragraph char; a line break also draws the next line's prefix in its own style.
        void copy(size_t p, Color fg, uint8_t attrs, uint32_t link = 0)
        {
            emit(text[seq[p]], sourceStyle(seq[p]), fg, attrs, link);
            if (prefixAfter[p] >= 0)
                emitPrefix(prefixes[prefixAfter[p]]);
        }

        size_t findClosing(size_t from, size_t end, std::u32string_view marker) const
        {
            for (size_t p = from; p + marker.size() <= end; ++p)
                if (matches(p, end, marker))
                    return p;
            return end;
        }

        void inlineSpan(size_t begin, size_t end, Color fg, uint8_t attrs, uint32_t link = 0)
        {
            size_t p = begin;
            while (p < end) {
                char32_t ch = at(p);

                if (ch == U'`') {
                    size_t close = findClosing(p + 1, end, U"`");
                    if (close < end && close > p + 1) {
                        for (size_t k = p + 1; k < close; ++k)
                            copy(k, Theme::Code, attrs, link);
                        p = close + 1;
                        continue;
                    }
                }

                // Links don't nest.
                if (!link) {
                    if (ch == U'[') {
                        size_t close = findClosing(p + 1, end, U"]");
                        if (close + 1 < end && at(close + 1) == U'(') {
                            size_t target = close + 2;
                            size_t targetEnd = findClosing(target, end, U")");
                            if (targetEnd < end && targetEnd > target) {
                                uint32_t id = linkOf(target, targetEnd);
                                if (close > p + 1)
                                    inlineSpan(p + 1, close, Theme::Link, attrs | Attr::Underline, id);
                                else
                                    for (size_t k = target; k < targetEnd; ++k)
                                        copy(k, Theme::Link, attrs | Attr::Underline, id);
                                p = targetEnd + 1;
                                continue;
                            }
                        }
                    }
                    else if (ch == U'<' && urlAt(p + 1, end)) {
                        size_t close = urlEnd(p + 1, end);
                        if (close < end && at(close) == U'>') {
                            uint32_t id = linkOf(p + 1, close);
                            for (size_t k = p + 1; k < close; ++k)
                                copy(k, Theme::Link, attrs | Attr::Underline, id);
                            p = close + 1;
                            continue;
                        }
                    }
                    else if (urlAt(p, end) && (p == 0 || !isAlnum(at(p - 1)))) {
                        size_t close = urlEnd(p, end);
                        uint32_t id = linkOf(p, close);
                        for (size_t k = p; k < close; ++k)
                            copy(k, Theme::Link, attrs | Attr::Underline, id);
                        p = close;
                        continue;
                    }
                }

                bool doubleStar = ch == U'*' && p + 1 < end && at(p + 1) == U'*';
                bool doubleUnderscore = ch == U'_' && p + 1 < end && at(p + 1) == U'_';
                bool doubleTilde = ch == U'~' && p + 1 < end && at(p + 1) == U'~';
                if (doubleStar || doubleUnderscore || doubleTilde) {
                    std::u32string_view marker = doubleStar ? U"**" : doubleUnderscore ? U"__" : U"~~";
                    size_t close = findClosing(p + 2, end, marker);
                    if (close < end && close > p + 2) {
                        inlineSpan(p + 2, close, fg, attrs | (doubleTilde ? Attr::Strike : Attr::Bold), link);
                        p = close + 2;
                        continue;
                    }
                }
                else if (ch == U'*' && p + 1 < end && at(p + 1) != U' ' && at(p + 1) != U'\n') {
                    size_t close = findClosing(p + 1, end, U"*");
                    if (close < end && close > p + 1 && at(close - 1) != U' ') {
                        inlineSpan(p + 1, close, fg, attrs | Attr::Italic, link);
                        p = close + 1;
                        continue;
                    }
                }

                copy(p, fg, attrs, link);
                ++p;
            }
        }

        // What a list item starts with at nesting `level`: a bullet, a task box or its number.
        std::u32string listMarker(const Line& line, int level) const
        {
            if (line.kind == Kind::Ordered)
                return std::u32string(text.substr(line.begin + line.indent, line.marker - line.begin - line.indent));
            if (line.task >= 0)
                return line.task ? U"\x2612" : U"\x2610";
            static constexpr char32_t bullets[] = { U'\x2022', U'\x25E6', U'\x25AA' };
            return std::u32string(1, bullets[level % 3]);
        }

        Prefix linePrefix(Kind group, const Line& first, const Line& line, bool isFirst, int level) const
        {
            switch (group) {
            case Kind::Bullet:
            case Kind::Ordered: {
                std::u32string lead = std::u32string(2 * static_cast<size_t>(level), U' ') + listMarker(first, level) + U" ";
                if (isFirst)
                    return { lead, line.begin + line.indent, first.task == 1 ? Theme::Done : DefaultColor, Attr::None };
                return { std::u32string(static_cast<size_t>(displayWidth(lead)), U' '), line.begin, DefaultColor, Attr::None };
            }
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

        void paragraph(const std::vector<Line>& lines, size_t first, size_t last, int level)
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
            else if (lines[first].task == 1) {
                attrs = Attr::Dim;
            }

            seq.clear();
            prefixAfter.clear();
            prefixes.clear();

            for (size_t li = first; li <= last; ++li) {
                const Line& line = lines[li];
                bool isFirst = li == first;
                if (!isFirst) {
                    // The previous line's newline, followed by this line's prefix.
                    prefixes.push_back(linePrefix(group, lines[first], line, false, level));
                    seq.push_back(lines[li - 1].end);
                    prefixAfter.push_back(static_cast<int>(prefixes.size()) - 1);
                }
                for (size_t k = contentStart(group, line, isFirst); k < line.end; ++k) {
                    seq.push_back(k);
                    prefixAfter.push_back(-1);
                }
            }

            emitPrefix(linePrefix(group, lines[first], lines[first], true, level));
            inlineSpan(0, seq.size(), fg, attrs);
        }

        void rule(const Line& line, int width)
        {
            Style base = sourceStyle(line.begin);
            for (int i = 0; i < (width > 0 ? width : 3); ++i)
                emit(U'\x2500', base, Theme::Rule, Attr::None);
        }

        struct CellText {
            std::u32string text;
            std::vector<Style> styles;
        };

        // A cell's inline markdown, rendered on its own; "\|" shows as "|".
        CellText cell(const Range& range, uint8_t attrs) const
        {
            CellText out;
            Writer inner{ text, styles, out.text, out.styles };
            for (size_t k = range.begin; k < range.end; ++k) {
                if (text[k] == U'\\' && k + 1 < range.end && text[k + 1] == U'|')
                    continue;
                inner.seq.push_back(k);
                inner.prefixAfter.push_back(-1);
            }
            inner.inlineSpan(0, inner.seq.size(), DefaultColor, attrs);
            return out;
        }

        // Box-drawn table, columns cut down (and cells wrapped) to fit `width` when it's given.
        void table(const std::vector<Line>& lines, size_t first, size_t last, int width)
        {
            std::vector<Align> aligns = delimiterRow(text, lines[first + 1]);
            size_t columns = aligns.size();

            std::vector<std::vector<CellText>> rows;
            for (size_t li = first; li <= last; ++li) {
                if (li == first + 1)
                    continue;
                std::vector<Range> ranges = splitCells(text, lines[li]);
                std::vector<CellText>& row = rows.emplace_back(columns);
                for (size_t c = 0; c < columns && c < ranges.size(); ++c)
                    row[c] = cell(ranges[c], li == first ? Attr::Bold : Attr::None);
            }

            std::vector<int> widths(columns, 1);
            for (const auto& row : rows)
                for (size_t c = 0; c < columns; ++c)
                    widths[c] = std::max(widths[c], displayWidth(row[c].text));
            // Each column has a space on both sides and a bar on its left; one more bar closes the row.
            if (width > 0)
                fitColumns(widths, width - static_cast<int>(3 * columns + 1));

            Style base = sourceStyle(lines[first].begin);
            auto border = [&](char32_t ch) { emit(ch, base, Theme::Rule, Attr::None); };
            auto space = [&](int n) {
                for (int i = 0; i < n; ++i)
                    emit(U' ', base, DefaultColor, Attr::None);
            };
            auto separator = [&](char32_t left, char32_t middle, char32_t right) {
                border(left);
                for (size_t c = 0; c < columns; ++c) {
                    for (int i = 0; i < widths[c] + 2; ++i)
                        border(U'\x2500');
                    border(c + 1 < columns ? middle : right);
                }
            };
            auto newline = [&] { emit(U'\n', base, DefaultColor, Attr::None); };

            separator(U'\x250C', U'\x252C', U'\x2510');
            for (size_t r = 0; r < rows.size(); ++r) {
                std::vector<std::vector<LineSpan>> wrapped;
                size_t height = 1;
                for (size_t c = 0; c < columns; ++c) {
                    wrapped.push_back(wrapLines(rows[r][c].text, widths[c]));
                    height = std::max(height, wrapped.back().size());
                }
                for (size_t y = 0; y < height; ++y) {
                    newline();
                    border(U'\x2502');
                    for (size_t c = 0; c < columns; ++c) {
                        const CellText& cellText = rows[r][c];
                        LineSpan span = y < wrapped[c].size() ? wrapped[c][y] : LineSpan{ 0, 0 };
                        int used = displayWidth(std::u32string_view(cellText.text).substr(span.start, span.end - span.start));
                        int pad = std::max(0, widths[c] - used);
                        int before = aligns[c] == Align::Right ? pad : aligns[c] == Align::Center ? pad / 2 : 0;
                        space(1 + before);
                        for (size_t i = span.start; i < span.end; ++i) {
                            outText += cellText.text[i];
                            outStyles.push_back(cellText.styles[i]);
                        }
                        space(pad - before + 1);
                        border(U'\x2502');
                    }
                }
                if (r == 0) {
                    newline();
                    separator(U'\x251C', U'\x253C', U'\x2524');
                }
            }
            newline();
            separator(U'\x2514', U'\x2534', U'\x2518');
        }
    };
}

void renderMarkdown(std::u32string_view text, std::span<const Style> styles,
    std::u32string& outText, std::vector<Style>& outStyles, MarkdownResume* resume, int width, bool* usesWidth)
{
    outText.clear();
    outStyles.clear();
    outText.reserve(text.size());
    outStyles.reserve(text.size());
    if (usesWidth)
        *usesWidth = false;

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
    auto widthUsed = [&] {
        if (usesWidth)
            *usesWidth = true;
    };

    bool inFence = false;
    std::u32string language;
    HighlightState highlight;
    std::vector<Color> colors;
    // Indents of the open list levels, outermost first.
    std::vector<size_t> listIndents;

    size_t li = 0;
    while (li < lines.size()) {
        const Line& line = lines[li];

        // After a blank line or a closing fence nothing carries over: no paragraph, no open fence,
        // no list whose nesting the next items would need.
        bool fresh = li > 0 && (lines[li - 1].kind == Kind::Blank || lines[li - 1].kind == Kind::Fence);
        if (resume && fresh && !inFence && listIndents.empty())
            *resume = { line.begin, outText.size() };

        // Fences vanish, newline included. An opening one may name the language ("```cpp").
        if (line.kind == Kind::Fence) {
            if (!inFence) {
                std::u32string_view tag = text.substr(line.content, line.end - line.content);
                tag = tag.substr(0, std::min(tag.size(), tag.find(U' ')));
                language.assign(tag);
                highlight = {};
            }
            inFence = !inFence;
            ++li;
            continue;
        }

        if (inFence) {
            highlightLine(text.substr(line.begin, line.end - line.begin), language, highlight, colors);
            for (size_t k = line.begin; k < line.end; ++k)
                writer.copySource(k, colors.empty() ? Theme::Code : colors[k - line.begin], Attr::None);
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

        if (isList(line.kind)) {
            while (!listIndents.empty() && listIndents.back() > line.indent)
                listIndents.pop_back();
            if (listIndents.empty() || listIndents.back() < line.indent)
                listIndents.push_back(line.indent);
        }
        else if (line.indent == 0) {
            listIndents.clear();
        }

        if (tableStartsAt(text, lines, li)) {
            size_t last = li + 1;
            while (last + 1 < lines.size() && lines[last + 1].kind != Kind::Blank
                && lines[last + 1].kind != Kind::Fence && hasPipe(text, lines[last + 1]))
                ++last;
            writer.table(lines, li, last, width);
            widthUsed();
            newlineAfter(last);
            li = last + 1;
            continue;
        }

        if (line.kind == Kind::Rule) {
            writer.rule(line, width);
            widthUsed();
            newlineAfter(li);
            ++li;
            continue;
        }

        size_t last = li;
        while (last + 1 < lines.size() && continues(line.kind, lines[last + 1].kind) && !tableStartsAt(text, lines, last + 1))
            ++last;

        int level = isList(line.kind) ? static_cast<int>(listIndents.size()) - 1 : 0;
        writer.paragraph(lines, li, last, level);
        newlineAfter(last);
        li = last + 1;
    }
}
