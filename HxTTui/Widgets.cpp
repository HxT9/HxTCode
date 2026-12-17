#include "Widgets.h"
#include "WidgetHelpers.h"
#include "Markdown.h"
#include "Unicode.h"
#include "Utf8.h"

#include <algorithm>

namespace WidgetHelpers {
    // Tabs become spaces and carriage returns go away, so text can be measured by width.
    std::u32string sanitize(std::string_view utf8, bool singleLine)
    {
        std::u32string out;
        for (char32_t ch : Utf8::decode(utf8)) {
            if (ch == U'\r')
                continue;
            if (ch == U'\t')
                out += U"    ";
            else if (ch == U'\n' && singleLine)
                out += U' ';
            else
                out += ch;
        }
        return out;
    }

    // The widget's own style fills in whatever the char's style leaves at default.
    Style layered(Style s, const Style& base)
    {
        if (s.fg == DefaultColor)
            s.fg = base.fg;
        if (s.bg == DefaultColor)
            s.bg = base.bg;
        s.attrs |= base.attrs;
        return s;
    }

    bool isPrintable(const TerminalEvent& event)
    {
        bool ctrlOrAlt = event.modifiers & (Modifier::Ctrl | Modifier::Alt);
        return event.key >= 0x20 && event.key != 0x7F && event.key < Key::Up && !ctrlOrAlt;
    }

    bool containsFolded(std::u32string_view text, std::u32string_view needle)
    {
        auto fold = [](char32_t ch) { return ch >= U'A' && ch <= U'Z' ? ch + (U'a' - U'A') : ch; };
        if (needle.size() > text.size())
            return false;
        for (size_t at = 0; at + needle.size() <= text.size(); ++at) {
            size_t k = 0;
            while (k < needle.size() && fold(text[at + k]) == fold(needle[k]))
                ++k;
            if (k == needle.size())
                return true;
        }
        return false;
    }

    bool editFilter(std::u32string& filter, const TerminalEvent& event)
    {
        if (event.key == '\b' && !filter.empty()) {
            filter.pop_back();
            return true;
        }
        if (isPrintable(event) && !(event.key == ' ' && filter.empty())) {
            filter += static_cast<char32_t>(event.key);
            return true;
        }
        return false;
    }

    constexpr std::u32string_view FilterLabel = U"Filter: ";

    void drawFilterLine(Painter& painter, int x, int y, const std::u32string& filter, const Style& style)
    {
        Style label = style;
        label.fg = Theme::Mark;
        painter.text(x + painter.text(x, y, FilterLabel, label), y, filter, style);
    }

    int filterLineWidth(const std::u32string& filter)
    {
        return Unicode::width(FilterLabel) + Unicode::width(filter);
    }

    void drawNoMatches(Painter& painter, int x, int y, const Style& style)
    {
        Style hint = style;
        hint.fg = Theme::Placeholder;
        hint.attrs |= Attr::Italic;
        painter.text(x, y, U"(no matches)", hint);
    }

    enum class CharClass { Space, Word, Other };

    CharClass classOf(char32_t ch)
    {
        if (ch == U' ' || ch == U'\t')
            return CharClass::Space;
        // Anything past ASCII counts as a letter: accents, CJK, emoji stay whole.
        if (ch >= 0x80 || ch == U'_' || (ch >= U'0' && ch <= U'9') || (ch >= U'a' && ch <= U'z') || (ch >= U'A' && ch <= U'Z'))
            return CharClass::Word;
        return CharClass::Other;
    }

    // Where the word before `at` starts: spaces first, then a run of letters or a run of punctuation.
    // Deleting (`stopAtBreak`) treats a line break as a word of its own; moving steps over it like a space.
    size_t wordStartBefore(const std::u32string& content, size_t at, bool stopAtBreak)
    {
        if (at == 0)
            return 0;
        if (stopAtBreak && content[at - 1] == U'\n')
            return at - 1;
        auto blank = [&](size_t i) { return classOf(content[i]) == CharClass::Space || (!stopAtBreak && content[i] == U'\n'); };
        size_t start = at;
        while (start > 0 && blank(start - 1))
            --start;
        if (start == 0 || content[start - 1] == U'\n')
            return start;
        CharClass run = classOf(content[start - 1]);
        while (start > 0 && content[start - 1] != U'\n' && classOf(content[start - 1]) == run)
            --start;
        return start;
    }

    // Mirror of wordStartBefore: where the word after `at` ends.
    size_t wordEndAfter(const std::u32string& content, size_t at, bool stopAtBreak)
    {
        size_t size = content.size();
        if (at >= size)
            return size;
        if (stopAtBreak && content[at] == U'\n')
            return at + 1;
        auto blank = [&](size_t i) { return classOf(content[i]) == CharClass::Space || (!stopAtBreak && content[i] == U'\n'); };
        size_t end = at;
        while (end < size && blank(end))
            ++end;
        if (end == size || content[end] == U'\n')
            return end;
        CharClass run = classOf(content[end]);
        while (end < size && content[end] != U'\n' && classOf(content[end]) == run)
            ++end;
        return end;
    }

    bool hasSelection(int caret, int anchor)
    {
        return anchor >= 0 && anchor != caret;
    }

    void moveCaret(int& caret, int& anchor, int to, bool extend)
    {
        if (!extend)
            anchor = -1;
        else if (anchor < 0)
            anchor = caret;
        caret = to;
        if (anchor == caret)
            anchor = -1;
    }

    bool eraseSelection(std::u32string& content, int& caret, int& anchor)
    {
        if (!hasSelection(caret, anchor)) {
            anchor = -1;
            return false;
        }
        int from = std::min(caret, anchor);
        content.erase(from, std::abs(caret - anchor));
        caret = from;
        anchor = -1;
        return true;
    }

    void insertText(std::u32string& content, int& caret, int& anchor, std::u32string_view text)
    {
        eraseSelection(content, caret, anchor);
        content.insert(caret, text);
        caret += static_cast<int>(text.size());
    }

    void editAt(std::u32string& content, int& caret, int& anchor, int key, int modifiers)
    {
        size_t at = static_cast<size_t>(caret);
        bool word = modifiers & (Modifier::Ctrl | Modifier::Alt);
        bool extend = modifiers & Modifier::Shift;
        switch (key) {
        case '\b': {
            if (eraseSelection(content, caret, anchor))
                break;
            size_t start = word ? wordStartBefore(content, at, true) : Unicode::prevCluster(content, at);
            content.erase(start, at - start);
            caret = static_cast<int>(start);
            break;
        }
        case Key::Delete: {
            if (eraseSelection(content, caret, anchor))
                break;
            size_t end = word ? wordEndAfter(content, at, true) : Unicode::nextCluster(content, at);
            content.erase(at, end - at);
            break;
        }
        case Key::Left:
            // A plain arrow first drops the selection at its edge.
            if (!extend && !word && hasSelection(caret, anchor))
                moveCaret(caret, anchor, std::min(caret, anchor), false);
            else
                moveCaret(caret, anchor, static_cast<int>(word ? wordStartBefore(content, at, false) : Unicode::prevCluster(content, at)), extend);
            break;
        case Key::Right:
            if (!extend && !word && hasSelection(caret, anchor))
                moveCaret(caret, anchor, std::max(caret, anchor), false);
            else
                moveCaret(caret, anchor, static_cast<int>(word ? wordEndAfter(content, at, false) : Unicode::nextCluster(content, at)), extend);
            break;
        }
    }

    // Index of the cluster at `column` cells into content[start, end): the last one starting at or before it.
    size_t indexAtColumn(const std::u32string& content, size_t start, size_t end, int column)
    {
        size_t index = start;
        int used = 0;
        while (index < end) {
            size_t next = Unicode::nextCluster(content, index);
            int w = Unicode::clusterWidth(std::u32string_view(content).substr(index, next - index));
            if (used + w > column)
                break;
            used += w;
            index = next;
        }
        return index;
    }

    // Ctrl+A marks everything, the caret at the end.
    void selectAll(const std::u32string& content, int& caret, int& anchor)
    {
        caret = static_cast<int>(content.size());
        anchor = content.empty() ? -1 : 0;
    }

    // Left press/drag at text index `to`. False for other mouse events.
    bool mouseCaret(const TerminalEvent& event, int& caret, int& anchor, int to)
    {
        if (!(event.key & MouseButton::Left))
            return false;
        if (event.mouse == MouseAction::Press)
            moveCaret(caret, anchor, to, event.modifiers & Modifier::Shift);
        else if (event.mouse == MouseAction::Drag)
            moveCaret(caret, anchor, to, true);
        else if (event.mouse != MouseAction::Release)
            return false;
        return true;
    }

    void drawSelected(Painter& painter, int x, int y, const std::u32string& content, size_t rowStart, size_t from, size_t to, Style style)
    {
        if (to <= from)
            return;
        style.bg = Theme::Selection;
        std::u32string_view text(content);
        painter.text(x + Unicode::width(text.substr(rowStart, from - rowStart)), y, text.substr(from, to - from), style);
    }

    std::string selectedText(const std::u32string& content, int caret, int anchor)
    {
        if (anchor < 0 || anchor == caret)
            return {};
        size_t from = static_cast<size_t>(std::min(caret, anchor));
        size_t to = std::min(content.size(), static_cast<size_t>(std::max(caret, anchor)));
        return Utf8::encode(std::u32string_view(content).substr(from, to - from));
    }

    UiEvent widgetEvent(UiEvent::Kind kind, long source)
    {
        UiEvent e;
        e.kind = kind;
        e.source = source;
        return e;
    }
}

using namespace WidgetHelpers;

Panel* Panel::add(std::unique_ptr<Panel> child)
{
    touch();
    child->parentPanel = this;
    childPanels.push_back(std::move(child));
    return childPanels.back().get();
}

std::unique_ptr<Panel> Panel::remove(Panel* child)
{
    auto it = std::find_if(childPanels.begin(), childPanels.end(),
        [child](const std::unique_ptr<Panel>& p) { return p.get() == child; });
    if (it == childPanels.end())
        return nullptr;

    touch();
    std::unique_ptr<Panel> owned = std::move(*it);
    childPanels.erase(it);
    owned->parentPanel = nullptr;
    return owned;
}

std::vector<int> Panel::childSizes(int total, int cross, bool* overflow) const
{
    // Fitted children only make sense along a column: measure() gives a height.
    bool column = direction == Direction::Column;
    auto fixedOf = [&](const Panel& child) {
        if (child.fixedSize > 0)
            return child.fixedSize;
        return child.fixedSize == FitContent && column ? child.cappedMeasure(cross) : 0;
    };

    // Measured once: fitted children can be costly to measure.
    std::vector<int> fixedSizes;
    int fixedTotal = 0;
    int flexTotal = 0;
    for (const auto& child : childPanels) {
        int fixed = child->visible ? fixedOf(*child) : 0;
        fixedSizes.push_back(fixed);
        if (!child->visible)
            continue;
        if (fixed > 0 || child->fixedSize == FitContent)
            fixedTotal += fixed;
        else
            flexTotal += std::max(0, child->flex);
    }
    // Too tall: shrinking children give up what's missing, the last ones first.
    for (size_t i = childPanels.size(); i-- > 0 && fixedTotal > total;) {
        const Panel& child = *childPanels[i];
        if (!child.visible || !child.shrinks || child.fixedSize != FitContent)
            continue;
        int give = std::min(fixedSizes[i], fixedTotal - total);
        fixedSizes[i] -= give;
        fixedTotal -= give;
    }
    // Still too tall: nobody is squeezed, the column scrolls (see layout).
    if (overflow)
        *overflow = column && fixedTotal > total;
    if (overflow && *overflow) {
        std::vector<int> sizes;
        for (size_t i = 0; i < childPanels.size(); ++i) {
            const Panel& child = *childPanels[i];
            bool flexes = child.fixedSize <= 0 && child.fixedSize != FitContent;
            sizes.push_back(!child.visible ? 0 : !flexes ? fixedSizes[i] : child.flex > 0 ? std::min(child.cappedMeasure(cross), total) : 0);
        }
        return sizes;
    }

    int leftover = std::max(0, total - fixedTotal);
    int flexLeft = leftover;
    int flexWeightLeft = flexTotal;
    int offset = 0;

    std::vector<int> sizes;
    for (size_t i = 0; i < childPanels.size(); ++i) {
        const auto& child = childPanels[i];
        if (!child->visible) {
            sizes.push_back(0);
            continue;
        }

        int size;
        if (int fixed = fixedSizes[i]; fixed > 0 || child->fixedSize == FitContent) {
            size = std::min(fixed, std::max(0, total - offset));
        }
        else {
            int weight = std::max(0, child->flex);
            // The last flex child takes the rounding remainder.
            if (weight == 0)
                size = 0;
            else
                size = weight == flexWeightLeft ? flexLeft : leftover * weight / flexTotal;
            flexLeft -= size;
            flexWeightLeft -= weight;
        }
        size = std::min(size, std::max(0, total - offset));
        sizes.push_back(size);
        offset += size;
    }
    return sizes;
}

void Panel::layout(const Rect& r)
{
    setRect(r);
    Rect inner = contentRect();
    bool column = direction == Direction::Column;
    bool overflow = false;
    std::vector<int> sizes = column ? childSizes(inner.height, inner.width, &overflow) : childSizes(inner.width, inner.height);

    // Too tall: the children keep their heights and slide up by the scroll; drawing cuts the rest.
    overflowRows = 0;
    if (overflow)
        for (int size : sizes)
            overflowRows += size;
    scrollRows = std::clamp(scrollRows, 0, std::max(0, overflowRows - inner.height));

    int offset = overflow ? -scrollRows : 0;
    for (size_t i = 0; i < childPanels.size(); ++i) {
        Panel& child = *childPanels[i];
        if (!child.visible) {
            child.layout({ inner.x, inner.y, 0, 0 });
            continue;
        }
        Rect childRect = column
            ? Rect{ inner.x, inner.y + offset, inner.width, sizes[i] }
            : Rect{ inner.x + offset, inner.y, sizes[i], inner.height };
        child.layout(childRect);
        offset += sizes[i];
    }
}

bool Panel::scrollColumn(int rows)
{
    int max = std::max(0, overflowRows - contentRect().height);
    int next = std::clamp(scrollRows + rows, 0, max);
    if (next == scrollRows)
        return false;
    scrollRows = next;
    return true;
}

bool Panel::reveal(const Panel& descendant)
{
    if (overflowRows == 0)
        return false;
    Rect view = contentRect();
    Rect target = descendant.rect();
    int shift = 0;
    if (target.y < view.y)
        shift = target.y - view.y;
    else if (target.y + target.height > view.y + view.height)
        // Show the bottom, but never push the top out of sight.
        shift = std::min(target.y + target.height - (view.y + view.height), target.y - view.y);
    return shift != 0 && scrollColumn(shift);
}

bool Panel::onMouse(const TerminalEvent& event, UiEvents&)
{
    if (overflowRows == 0 || event.mouse != MouseAction::Wheel)
        return false;
    return scrollColumn(event.key == MouseButton::WheelUp ? -3 : 3);
}

namespace {
    // Tall enough that no frame or content ever runs out of rows.
    constexpr int MeasureHeight = 1 << 20;
}

int Panel::frameHeight(int width) const
{
    return MeasureHeight - contentIn({ 0, 0, width, MeasureHeight }).height;
}

int Panel::contentWidth(int width) const
{
    return contentIn({ 0, 0, width, MeasureHeight }).width;
}

int Panel::stackedHeight(const Panel& child, int width)
{
    // No size and no flex share: no rows (as childSizes gives it).
    if (child.fixedSize == 0 && child.flex == 0)
        return 0;
    return child.fixedSize > 0 ? child.fixedSize : child.cappedMeasure(width);
}

void Panel::place(Panel& child, const Rect& r)
{
    bool full = layoutAll || (child.visible && !r.intersect(layoutClip).empty());
    for (const Panel* p = layoutFocus; p && !full; p = p->parent())
        full = p == &child;
    if (full)
        child.layout(r);
    else
        child.park(r);
}

int Panel::heldHeight(int width) const
{
    if (heldWidth != width) {
        held = stackedHeight(*this, width);
        heldWidth = width;
    }
    return held;
}

void Panel::touch()
{
    for (Panel* p = this; p; p = p->parentPanel)
        p->heldWidth = -1;
}

int Panel::cappedMeasure(int width) const
{
    int height = measure(width);
    return maxSize > 0 ? std::min(height, maxSize) : height;
}

int Panel::measure(int width) const
{
    int inner = contentWidth(width);
    int total = 0;
    if (direction == Direction::Column) {
        for (const auto& child : childPanels)
            if (child->visible)
                total += stackedHeight(*child, inner);
    }
    else {
        std::vector<int> widths = childSizes(inner, 0);
        for (size_t i = 0; i < childPanels.size(); ++i)
            if (childPanels[i]->visible)
                total = std::max(total, childPanels[i]->measure(widths[i]));
    }
    return total + frameHeight(width);
}

bool Panel::animate(int64_t nowMs)
{
    if (effect == Effect::None)
        return false;
    int64_t frame = nowMs / Effects::frameMs(effect);
    if (frame == effectFrame)
        return false;
    effectFrame = frame;
    return true;
}

void Panel::draw(Painter& painter, bool focused) const
{
    painter.fill(area, U' ', style);
    Effects::draw(effect, painter, area, style, effectFrame * Effects::frameMs(effect));
    if (!border)
        return;

    Style frame = style;
    frame.fg = focused ? Theme::BorderFocused : Theme::Border;
    painter.box(area, frame);

    if (!title.empty() && area.width > 4) {
        Style titleStyle = frame;
        titleStyle.attrs |= Attr::Bold;
        std::u32string label = U" " + title + U" ";
        painter.text(area.x + 2, area.y, Unicode::fit(label, area.width - 4), titleStyle);
    }
}

std::vector<LineSpan> wrapLines(std::u32string_view text, int width)
{
    std::vector<LineSpan> lines;
    if (width <= 0)
        return lines;

    size_t start = 0;
    while (true) {
        size_t end = text.find(U'\n', start);
        bool last = end == std::u32string_view::npos;
        if (last)
            end = text.size();

        if (start == end)
            lines.push_back({ start, start });

        size_t pos = start;
        while (pos < end) {
            int used = 0;
            size_t i = pos;
            size_t lastSpace = std::u32string_view::npos;
            while (i < end) {
                size_t next = Unicode::nextCluster(text, i);
                int w = Unicode::clusterWidth(text.substr(i, next - i));
                if (used + w > width)
                    break;
                if (text[i] == U' ')
                    lastSpace = i;
                used += w;
                i = next;
            }

            if (i == end) {
                lines.push_back({ pos, end });
                break;
            }
            // Break at a space if possible (the space itself is dropped), else split the word.
            if (text[i] == U' ') {
                lines.push_back({ pos, i });
                pos = i + 1;
            }
            else if (lastSpace != std::u32string_view::npos && lastSpace > pos) {
                lines.push_back({ pos, lastSpace });
                pos = lastSpace + 1;
            }
            else {
                if (i == pos)
                    i = Unicode::nextCluster(text, pos);  // a single cluster wider than the line
                lines.push_back({ pos, i });
                pos = i;
            }
        }

        if (last)
            break;
        start = end + 1;
    }
    return lines;
}

std::vector<std::u32string> wrapText(std::u32string_view text, int width)
{
    std::vector<std::u32string> out;
    for (const LineSpan& line : wrapLines(text, width))
        out.emplace_back(text.substr(line.start, line.end - line.start));
    return out;
}

// --- TextView ---

void TextView::setText(std::string_view utf8)
{
    content = sanitize(utf8);
    styles.assign(content.size(), Style{});
    scroll = 0;
    followTail = true;
    pressed = false;
    changed(0);
}

void TextView::append(std::string_view utf8, const Style& style)
{
    std::u32string text = sanitize(utf8);
    changed(content.size());
    content += text;
    styles.insert(styles.end(), text.size(), style);
}

void TextView::setMarkdown(bool enabled)
{
    if (markdownEnabled == enabled)
        return;
    markdownEnabled = enabled;
    changed(0);
}

const TextView::Rendered& TextView::rendered(int width) const
{
    constexpr size_t Clean = SIZE_MAX;
    if (dirtyFrom == Clean && cacheWidth == width)
        return cache;

    // Display text from here on is new and gets wrapped again. Always a line start.
    size_t rewrapFrom = 0;
    if (markdownEnabled) {
        // Tables and rules are laid out for the width, so a new width renders everything again.
        if (cacheWidth != width && markdownUsesWidth)
            dirtyFrom = 0;
        if (dirtyFrom != Clean) {
            if (dirtyFrom < resume.source)
                resume = {};
            MarkdownResume next;
            bool usesWidth = false;
            renderMarkdown(std::u32string_view(content).substr(resume.source), std::span(styles).subspan(resume.source),
                scratch.text, scratch.styles, &next, width, &usesWidth);
            markdownUsesWidth = usesWidth || (resume.source > 0 && markdownUsesWidth);

            cache.text.resize(resume.output);
            cache.styles.resize(resume.output);
            cache.text += scratch.text;
            cache.styles.insert(cache.styles.end(), scratch.styles.begin(), scratch.styles.end());

            rewrapFrom = resume.output;
            if (next.source > 0)
                resume = { resume.source + next.source, resume.output + next.output };
        }
    }
    else {
        // Plain text is drawn straight from `content`; no need to copy it.
        cache.text.clear();
        cache.styles.clear();
        if (dirtyFrom != Clean) {
            size_t newline = dirtyFrom == 0 ? std::u32string::npos : content.rfind(U'\n', dirtyFrom - 1);
            rewrapFrom = newline == std::u32string::npos ? 0 : newline + 1;
        }
    }
    if (cacheWidth != width)
        rewrapFrom = 0;

    std::u32string_view display = markdownEnabled ? std::u32string_view(cache.text) : std::u32string_view(content);
    auto firstStale = std::lower_bound(cache.lines.begin(), cache.lines.end(), rewrapFrom,
        [](const LineSpan& line, size_t from) { return line.start < from; });
    cache.lines.erase(firstStale, cache.lines.end());
    for (const LineSpan& line : wrapLines(display.substr(rewrapFrom), width))
        cache.lines.push_back({ line.start + rewrapFrom, line.end + rewrapFrom });

    dirtyFrom = Clean;
    cacheWidth = width;
    return cache;
}

int TextView::measure(int width) const
{
    return static_cast<int>(rendered(contentWidth(width)).lines.size()) + frameHeight(width);
}

int TextView::maxScroll() const
{
    // No text, nothing to scroll: a message whose text is in its children has no rows of its own.
    if (content.empty())
        return 0;
    int lines = static_cast<int>(rendered(contentRect().width).lines.size());
    return std::max(0, lines - contentRect().height);
}

int TextView::scrollTop() const
{
    int max = maxScroll();
    return followTail ? max : std::min(scroll, max);
}

void TextView::scrollBy(int lines)
{
    int max = maxScroll();
    scroll = std::clamp(scrollTop() + lines, 0, max);
    followTail = scroll >= max;
}

Rect TextView::contentIn(const Rect& outer) const
{
    Rect r = Panel::contentIn(outer);
    if (scrollbar)
        r.width = std::max(0, r.width - 1);
    return r;
}

void TextView::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (int max = maxScroll(); scrollbar && max > 0 && inner.height > 0) {
        int lines = inner.height + max;
        int thumb = std::max(1, inner.height * inner.height / lines);
        int thumbTop = scrollTop() * (inner.height - thumb) / max;
        Style track = style;
        track.fg = Theme::Track;
        Style bar = style;
        bar.fg = Theme::Thumb;
        int x = inner.x + inner.width;
        for (int row = 0; row < inner.height; ++row) {
            bool onThumb = row >= thumbTop && row < thumbTop + thumb;
            painter.put(x, inner.y + row, onThumb ? U'\x2503' : U'\x2502', onThumb ? bar : track);
        }
    }
    const Rendered& view = rendered(inner.width);
    const std::u32string& text = markdownEnabled ? view.text : content;
    const std::vector<Style>& textStyles = markdownEnabled ? view.styles : styles;
    int top = scrollTop();

    Painter p = painter.clipped(inner);
    for (int row = 0; row < inner.height && top + row < static_cast<int>(view.lines.size()); ++row) {
        const LineSpan& line = view.lines[top + row];
        int x = inner.x;
        for (size_t i = line.start; i < line.end;) {
            // A cluster takes the style of its first code point.
            size_t next = std::min(Unicode::nextCluster(text, i), line.end);
            std::u32string_view cluster = std::u32string_view(text).substr(i, next - i);
            p.put(x, inner.y + row, cluster, layered(textStyles[i], style));
            x += Unicode::clusterWidth(cluster);
            i = next;
        }
    }
}

bool TextView::onKey(const TerminalEvent& event, UiEvents&)
{
    if (maxScroll() == 0)
        return false;
    int page = std::max(1, contentRect().height - 1);
    switch (event.key) {
    case Key::Up:       scrollBy(-1); return true;
    case Key::Down:     scrollBy(1); return true;
    case Key::PageUp:   scrollBy(-page); return true;
    case Key::PageDown: scrollBy(page); return true;
    case Key::Home:     scrollBy(-maxScroll()); return true;
    case Key::End:      scrollBy(maxScroll()); return true;
    }
    return false;
}

bool TextView::onMouse(const TerminalEvent& event, UiEvents& out)
{
    Rect inner = contentRect();
    switch (event.mouse) {
    case MouseAction::Wheel:
        if (maxScroll() == 0)
            return false;
        scrollBy(event.key == MouseButton::WheelUp ? -3 : 3);
        return true;

    case MouseAction::Press:
        pressed = event.key == MouseButton::Left && inner.contains(event.x, event.y);
        // Clicks still reach the app.
        return false;

    case MouseAction::Release: {
        // A click without a drag on a link opens it (the Ui keeps drags for itself).
        if (!pressed)
            return false;
        pressed = false;
        uint32_t link = inner.contains(event.x, event.y) ? linkAt(event.x, event.y) : 0;
        if (!link)
            return false;
        UiEvent open = widgetEvent(UiEvent::Kind::Link, id());
        open.text = linkUrl(link);
        out.push_back(std::move(open));
        return true;
    }

    default:
        return false;
    }
    return false;
}

std::u32string_view TextView::displayText() const
{
    const Rendered& view = rendered(contentRect().width);
    return markdownEnabled ? std::u32string_view(view.text) : std::u32string_view(content);
}

size_t TextView::indexAt(int x, int y) const
{
    const Rendered& view = rendered(contentRect().width);
    std::u32string_view text = displayText();
    Rect inner = contentRect();
    if (view.lines.empty())
        return 0;

    // Above or below the view counts as its first or last row.
    size_t row = static_cast<size_t>(scrollTop() + std::clamp(y - inner.y, 0, std::max(0, inner.height - 1)));
    if (row >= view.lines.size())
        return text.size();

    const LineSpan& line = view.lines[row];
    int column = x - inner.x;
    int used = 0;
    for (size_t i = line.start; i < line.end;) {
        size_t next = std::min(Unicode::nextCluster(text, i), line.end);
        used += Unicode::clusterWidth(text.substr(i, next - i));
        if (column < used)
            return i;
        i = next;
    }
    // Past the end: the line break (or the space a wrap dropped).
    return line.end;
}

uint32_t TextView::linkAt(int x, int y) const
{
    size_t index = indexAt(x, y);
    const std::vector<Style>& textStyles = markdownEnabled ? rendered(contentRect().width).styles : styles;
    return index < textStyles.size() ? textStyles[index].link : 0;
}

// --- TextBox ---

void TextBox::setText(std::string_view utf8)
{
    content = sanitize(utf8, true);
    caret = static_cast<int>(content.size());
    anchor = -1;
}

std::string TextBox::text() const
{
    return Utf8::encode(content);
}

std::string TextBox::selectedText() const
{
    return WidgetHelpers::selectedText(content, caret, anchor);
}

const std::u32string& TextBox::shown() const
{
    if (!hidden)
        return content;
    dots.assign(content.size(), U'\x2022');
    return dots;
}

int TextBox::viewStart() const
{
    int width = contentRect().width;
    if (width <= 0)
        return 0;

    // Keep the caret inside the visible window, with room for it after the last char.
    const std::u32string& text = shown();
    if (caret < scrollX)
        scrollX = caret;
    while (scrollX < caret && Unicode::width(std::u32string_view(text).substr(scrollX, caret - scrollX)) > width - 1)
        scrollX = static_cast<int>(Unicode::nextCluster(text, scrollX));
    return scrollX;
}

void TextBox::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (inner.empty())
        return;

    const std::u32string& text = shown();
    size_t start = std::min<size_t>(viewStart(), text.size());
    std::u32string_view visible = std::u32string_view(text).substr(start);
    Painter p = painter.clipped(inner);
    p.text(inner.x, inner.y, Unicode::fit(visible, inner.width), style);
    if (focused && anchor >= 0) {
        size_t from = std::max(start, static_cast<size_t>(std::min(caret, anchor)));
        drawSelected(p, inner.x, inner.y, text, start, from, static_cast<size_t>(std::max(caret, anchor)), style);
    }
}

bool TextBox::onKey(const TerminalEvent& event, UiEvents& out)
{
    int size = static_cast<int>(content.size());

    switch (event.key) {
    case '\r': {
        if (content.empty())
            return true;
        UiEvent submit = widgetEvent(UiEvent::Kind::Submit, id());
        submit.text = text();
        out.push_back(std::move(submit));
        content.clear();
        caret = 0;
        anchor = -1;
        scrollX = 0;
        return true;
    }
    case '\b':
    case Key::Delete:
    case Key::Left:
    case Key::Right:
        editAt(content, caret, anchor, event.key, event.modifiers);
        return true;
    case Key::Home:
        moveCaret(caret, anchor, 0, event.modifiers & Modifier::Shift);
        return true;
    case Key::End:
        moveCaret(caret, anchor, size, event.modifiers & Modifier::Shift);
        return true;
    case 0x01:
        selectAll(content, caret, anchor);
        return true;
    }

    // Printable text only; control chars and shortcuts go up to the app.
    if (isPrintable(event)) {
        char32_t ch = static_cast<char32_t>(event.key);
        insertText(content, caret, anchor, std::u32string_view(&ch, 1));
        return true;
    }
    return false;
}

bool TextBox::onPaste(const std::string& utf8, UiEvents&)
{
    insertText(content, caret, anchor, sanitize(utf8, true));
    return true;
}

bool TextBox::onMouse(const TerminalEvent& event, UiEvents&)
{
    Rect inner = contentRect();
    const std::u32string& text = shown();
    size_t start = std::min<size_t>(viewStart(), text.size());
    size_t to = indexAtColumn(text, start, text.size(), std::max(0, event.x - inner.x));
    return mouseCaret(event, caret, anchor, static_cast<int>(to));
}

bool TextBox::cursor(int& x, int& y) const
{
    Rect inner = contentRect();
    if (inner.empty())
        return false;

    int start = viewStart();
    x = inner.x + Unicode::width(std::u32string_view(shown()).substr(start, caret - start));
    y = inner.y;
    return true;
}

// --- TextArea ---

namespace {
    // One column is kept free so the caret always fits after the last char of a row.
    int wrapWidth(const Rect& inner)
    {
        return std::max(1, inner.width - 1);
    }
}

TextArea::~TextArea()
{
    for (Completer* completer : completers)
        completer->owner = nullptr;
}

void TextArea::setText(std::string_view utf8)
{
    content = sanitize(utf8);
    caret = static_cast<int>(content.size());
    anchor = -1;
    completersQuiet = true;
    updateCompleters(nullptr);
}

void TextArea::addCompleter(Completer* completer)
{
    if (!completer || completer->owner == this)
        return;
    if (completer->owner)
        completer->owner->removeCompleter(completer);
    completer->owner = this;
    completers.push_back(completer);
    updateCompleters(nullptr);
}

void TextArea::removeCompleter(Completer* completer)
{
    auto it = std::find(completers.begin(), completers.end(), completer);
    if (it == completers.end())
        return;
    completers.erase(it);
    completer->owner = nullptr;
    completer->active = false;
    completer->visible = false;
}

size_t TextArea::tokenStart(const Completer& completer) const
{
    size_t end = static_cast<size_t>(caret);
    size_t start = end;
    while (start > 0 && content[start - 1] != U' ' && content[start - 1] != U'\n')
        --start;
    if (start == end || content[start] != completer.trigger || (completer.startOnly && start != 0))
        return std::u32string::npos;
    return start;
}

void TextArea::updateCompleters(UiEvents* out)
{
    for (Completer* completer : completers) {
        if (completersQuiet) {
            completer->active = false;
            completer->visible = false;
            continue;
        }
        size_t start = tokenStart(*completer);
        int entry = -1;
        size_t wordStart = 0;
        bool first = false;
        if (start == std::u32string::npos && argumentsAt(*completer, entry, wordStart, first)) {
            completer->dismissedAt = std::u32string::npos;
            if (completer->argumentsDismissed) {
                completer->active = false;
                completer->visible = false;
                continue;
            }
            completer->active = true;
            completer->showArguments(entry, std::u32string_view(content).substr(wordStart, caret - wordStart), first);
            continue;
        }
        completer->argumentsDismissed = false;
        bool wasArguments = completer->argumentEntry >= 0;
        completer->argumentEntry = -1;
        completer->hinting = false;
        if (start == std::u32string::npos || start == completer->dismissedAt) {
            if (start == std::u32string::npos)
                completer->dismissedAt = std::u32string::npos;
            completer->active = false;
            completer->visible = false;
            continue;
        }

        std::u32string query = content.substr(start + 1, caret - start - 1);
        bool changed = !completer->active || wasArguments || query != completer->query();
        completer->active = true;
        if (!changed)
            continue;
        completer->filter(query);
        if (out) {
            UiEvent e = widgetEvent(UiEvent::Kind::Query, completer->id());
            e.text = Utf8::encode(query);
            out->push_back(std::move(e));
        }
    }
}

bool TextArea::argumentsAt(const Completer& completer, int& entry, size_t& wordStart, bool& first) const
{
    if (!completer.startOnly || content.empty() || content[0] != completer.trigger)
        return false;
    size_t end = static_cast<size_t>(caret);
    size_t space = content.find(U' ');
    if (space == std::u32string::npos || space >= end || content.find(U'\n') < end)
        return false;
    entry = completer.argumentsOf(std::u32string_view(content).substr(1, space - 1));
    if (entry < 0)
        return false;
    wordStart = end;
    while (wordStart > space + 1 && content[wordStart - 1] != U' ')
        --wordStart;
    first = content.find_first_not_of(U' ', space) >= wordStart;
    return true;
}

bool TextArea::completerKey(const TerminalEvent& event, UiEvents& out)
{
    Completer* open = nullptr;
    for (Completer* completer : completers)
        if (completer->visible)
            open = completer;
    if (!open || (event.modifiers & (Modifier::Ctrl | Modifier::Alt)))
        return false;
    // Open with no matches: only Esc is the list's (it closes it); the rest is the prompt's.
    if (open->count() == 0 && event.key != 0x1B)
        return false;

    // A command's arguments: Up/Down/Tab pick among its choices (the hint row is only to read),
    // Enter sends what's typed.
    if (open->argumentEntry >= 0) {
        switch (event.key) {
        case Key::Up:
        case Key::Down:
            if (open->hinting)
                return false;
            open->select(open->selected() + (event.key == Key::Up ? -1 : 1));
            return true;
        case '\t':
            accept(*open, false, out);
            return true;
        case 0x1B:
            open->argumentsDismissed = true;
            open->active = false;
            open->visible = false;
            return true;
        }
        return false;
    }

    switch (event.key) {
    case Key::Up:
        open->select(open->selected() - 1);
        return true;
    case Key::Down:
        open->select(open->selected() + 1);
        return true;
    case '\t':
        accept(*open, false, out);
        return true;
    case '\r':
        if (event.modifiers & Modifier::Shift)
            return false;
        accept(*open, open->submitOnAccept, out);
        return true;
    case 0x1B:
        open->dismissedAt = tokenStart(*open);
        open->active = false;
        open->visible = false;
        return true;
    }
    return false;
}

void TextArea::accept(Completer& completer, bool andSubmit, UiEvents& out)
{
    if (completer.argumentEntry >= 0) {
        int entry = -1;
        size_t wordStart = 0;
        bool first = false;
        std::u32string choice = completer.hinting ? std::u32string() : completer.selectedLabel();
        if (choice.empty() || !argumentsAt(completer, entry, wordStart, first))
            return;
        choice += U' ';
        anchor = -1;
        content.replace(wordStart, caret - wordStart, choice);
        caret = static_cast<int>(wordStart + choice.size());
        updateCompleters(&out);
        return;
    }
    size_t start = tokenStart(completer);
    std::u32string label = completer.selectedLabel();
    if (start == std::u32string::npos || label.empty())
        return;

    std::u32string replacement = std::u32string(1, completer.trigger) + label + U" ";
    anchor = -1;
    content.replace(start, caret - start, replacement);
    caret = static_cast<int>(start + replacement.size());
    if (andSubmit) {
        content.erase(caret - 1, 1);
        caret -= 1;
        submit(out);
    }
    updateCompleters(&out);
}

void TextArea::submit(UiEvents& out)
{
    UiEvent e = widgetEvent(UiEvent::Kind::Submit, id());
    e.text = text();
    out.push_back(std::move(e));
    content.clear();
    caret = 0;
    anchor = -1;
    scrollY = 0;
}

std::string TextArea::text() const
{
    return Utf8::encode(content);
}

std::string TextArea::selectedText() const
{
    return WidgetHelpers::selectedText(content, caret, anchor);
}

void TextArea::caretRowColumn(const std::vector<LineSpan>& lines, int& row, int& column) const
{
    row = 0;
    column = 0;
    if (lines.empty())
        return;

    // The caret belongs to the last row starting at or before it.
    for (size_t r = 0; r < lines.size(); ++r)
        if (lines[r].start <= static_cast<size_t>(caret))
            row = static_cast<int>(r);

    const LineSpan& line = lines[row];
    size_t end = std::min(static_cast<size_t>(caret), line.end);
    column = Unicode::width(std::u32string_view(content).substr(line.start, end - line.start));
    if (static_cast<size_t>(caret) > line.end)
        column += 1;  // just past a dropped wrap space
}

bool TextArea::moveVertical(int delta, bool extend)
{
    auto lines = wrapLines(content, wrapWidth(contentRect()));
    int row = 0, column = 0;
    caretRowColumn(lines, row, column);

    int target = row + delta;
    if (target < 0 || target >= static_cast<int>(lines.size())) {
        // Past the first/last row Shift selects to the very edge; plain arrows go to the app, and so
        // does Shift once the caret is at the edge (nothing more to select).
        int edge = delta < 0 ? 0 : static_cast<int>(content.size());
        if (!extend || caret == edge)
            return false;
        moveCaret(caret, anchor, edge, true);
        return true;
    }

    moveCaret(caret, anchor, static_cast<int>(indexAt(lines, target, column)), extend);
    return true;
}

size_t TextArea::indexAt(const std::vector<LineSpan>& lines, int row, int column) const
{
    if (lines.empty())
        return 0;
    const LineSpan& line = lines[row];
    size_t last = line.end;
    // On a hard-split row the end index already belongs to the next row.
    if (row + 1 < static_cast<int>(lines.size()) && lines[row + 1].start == line.end && line.end > line.start)
        last = line.end - 1;
    return indexAtColumn(content, line.start, last, column);
}

int TextArea::viewTop(int caretRow) const
{
    int height = contentRect().height;
    if (height <= 0)
        return 0;
    if (caretRow < scrollY)
        scrollY = caretRow;
    else if (caretRow >= scrollY + height)
        scrollY = caretRow - height + 1;
    return scrollY;
}

void TextArea::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (inner.empty())
        return;

    auto lines = wrapLines(content, wrapWidth(inner));
    int row = 0, column = 0;
    caretRowColumn(lines, row, column);
    int top = viewTop(row);

    Painter p = painter.clipped(inner);
    std::u32string_view text(content);
    bool selecting = focused && anchor >= 0;
    size_t from = static_cast<size_t>(std::min(caret, anchor));
    size_t to = static_cast<size_t>(std::max(caret, anchor));
    for (int r = 0; r < inner.height && top + r < static_cast<int>(lines.size()); ++r) {
        const LineSpan& line = lines[top + r];
        int y = inner.y + r;
        p.text(inner.x, y, text.substr(line.start, line.end - line.start), style);
        if (!selecting)
            continue;
        drawSelected(p, inner.x, y, content, line.start, std::max(from, line.start), std::min(to, line.end), style);
        // A selected line break shows as one highlighted cell after the row.
        if (line.end < content.size() && content[line.end] == U'\n' && from <= line.end && line.end < to) {
            Style mark = style;
            mark.bg = Theme::Selection;
            p.put(inner.x + Unicode::width(text.substr(line.start, line.end - line.start)), y, U' ', mark);
        }
    }
}

bool TextArea::onKey(const TerminalEvent& event, UiEvents& out)
{
    std::u32string before = content;
    if (completerKey(event, out)) {
        if (content != before)
            changed(out);
        return true;
    }
    bool used = editKey(event, out);
    if (content != before) {
        completersQuiet = false;
        changed(out);
    }
    updateCompleters(&out);
    return used;
}

namespace {
    // The length of a "[Pasted Text #N]" marker ending at `at` (`before`) or starting there; 0 when there's none.
    int pasteMarkerAt(const std::u32string& content, int at, bool before)
    {
        static const std::u32string_view head = U"[Pasted Text #";
        if (before) {
            if (at < 1 || content[at - 1] != U']')
                return 0;
            int digits = at - 1;
            while (digits > 0 && content[digits - 1] >= U'0' && content[digits - 1] <= U'9')
                --digits;
            int start = digits - static_cast<int>(head.size());
            if (digits == at - 1 || start < 0 || std::u32string_view(content).substr(start, head.size()) != head)
                return 0;
            return at - start;
        }
        if (std::u32string_view(content).substr(at, head.size()) != head)
            return 0;
        size_t end = at + head.size();
        while (end < content.size() && content[end] >= U'0' && content[end] <= U'9')
            ++end;
        if (end == at + head.size() || end >= content.size() || content[end] != U']')
            return 0;
        return static_cast<int>(end + 1) - at;
    }
}

bool TextArea::editKey(const TerminalEvent& event, UiEvents& out)
{
    int size = static_cast<int>(content.size());
    bool shift = event.modifiers & Modifier::Shift;
    bool ctrl = event.modifiers & Modifier::Ctrl;

    // Ctrl+Enter arrives as a line feed on Windows.
    if ((event.key == '\r' && shift) || event.key == '\n') {
        insertText(content, caret, anchor, U"\n");
        return true;
    }

    switch (event.key) {
    case '\r':
        if (!content.empty())
            submit(out);
        return true;
    case '\b':
    case Key::Delete:
        // A "[Pasted Text #N]" marker goes in one press, from its end or start.
        if (anchor < 0 && !(event.modifiers & (Modifier::Ctrl | Modifier::Alt))) {
            int length = pasteMarkerAt(content, caret, event.key == '\b');
            if (length > 0) {
                int from = event.key == '\b' ? caret - length : caret;
                content.erase(from, length);
                caret = from;
                return true;
            }
        }
        editAt(content, caret, anchor, event.key, event.modifiers);
        return true;
    case Key::Left:
    case Key::Right:
        editAt(content, caret, anchor, event.key, event.modifiers);
        return true;
    // Home/End go to the line's edges, with Ctrl to the text's.
    case Key::Home: {
        size_t lineStart = caret == 0 ? std::u32string::npos : content.rfind(U'\n', caret - 1);
        int to = ctrl || lineStart == std::u32string::npos ? 0 : static_cast<int>(lineStart) + 1;
        moveCaret(caret, anchor, to, shift);
        return true;
    }
    case Key::End: {
        size_t lineEnd = content.find(U'\n', caret);
        int to = ctrl || lineEnd == std::u32string::npos ? size : static_cast<int>(lineEnd);
        moveCaret(caret, anchor, to, shift);
        return true;
    }
    case Key::Up:
        return moveVertical(-1, shift);
    case Key::Down:
        return moveVertical(1, shift);
    case 0x01:
        selectAll(content, caret, anchor);
        return true;
    }

    if (isPrintable(event)) {
        char32_t ch = static_cast<char32_t>(event.key);
        insertText(content, caret, anchor, std::u32string_view(&ch, 1));
        return true;
    }
    return false;
}

void TextArea::insert(std::string_view utf8)
{
    insertText(content, caret, anchor, sanitize(utf8));
}

bool TextArea::onPaste(const std::string& utf8, UiEvents& out)
{
    std::u32string text = sanitize(utf8);
    if (foldPastesOver > 0) {
        std::u32string_view body(text);
        if (!body.empty() && body.back() == U'\n')
            body.remove_suffix(1);
        if (std::count(body.begin(), body.end(), U'\n') + 1 > foldPastesOver) {
            UiEvent e = widgetEvent(UiEvent::Kind::Paste, id());
            e.text = Utf8::encode(text);
            out.push_back(std::move(e));
            return true;
        }
    }
    insertText(content, caret, anchor, text);
    completersQuiet = false;
    changed(out);
    updateCompleters(&out);
    return true;
}

void TextArea::changed(UiEvents& out) const
{
    UiEvent e = widgetEvent(UiEvent::Kind::Change, id());
    e.text = Utf8::encode(content);
    out.push_back(std::move(e));
}

bool TextArea::onMouse(const TerminalEvent& event, UiEvents& out)
{
    Rect inner = contentRect();
    auto lines = wrapLines(content, wrapWidth(inner));
    int last = std::max(0, static_cast<int>(lines.size()) - 1);
    int row = std::clamp(scrollY + event.y - inner.y, 0, last);
    size_t to = indexAt(lines, row, std::max(0, event.x - inner.x));
    if (!mouseCaret(event, caret, anchor, static_cast<int>(to)))
        return false;
    updateCompleters(&out);
    return true;
}

int TextArea::measure(int width) const
{
    int lines = static_cast<int>(wrapLines(content, std::max(1, contentWidth(width) - 1)).size());
    return std::max(1, lines) + frameHeight(width);
}

bool TextArea::cursor(int& x, int& y) const
{
    Rect inner = contentRect();
    if (inner.empty())
        return false;

    auto lines = wrapLines(content, wrapWidth(inner));
    int row = 0, column = 0;
    caretRowColumn(lines, row, column);

    x = inner.x + std::min(column, inner.width - 1);
    y = inner.y + row - viewTop(row);
    return true;
}

// --- ListView ---

int ListView::addItem(std::string_view utf8)
{
    items.push_back(sanitize(utf8, true));
    if (selection < 0)
        selection = 0;
    return count() - 1;
}

void ListView::setItem(int index, std::string_view utf8)
{
    if (index >= 0 && index < count())
        items[index] = sanitize(utf8, true);
}

void ListView::removeItem(int index)
{
    if (index < 0 || index >= count())
        return;
    items.erase(items.begin() + index);
    if (selection >= count())
        selection = count() - 1;
}

void ListView::clear()
{
    items.clear();
    selection = -1;
    scroll = 0;
    filter.clear();
}

std::vector<int> ListView::shownItems() const
{
    std::vector<int> shown;
    for (int i = 0; i < count(); ++i)
        if (filter.empty() || containsFolded(items[i], filter))
            shown.push_back(i);
    return shown;
}

void ListView::setFilter(std::u32string text, UiEvents* out)
{
    filter = std::move(text);
    scroll = 0;
    std::vector<int> shown = shownItems();
    if (!filter.empty() && !shown.empty())
        select(shown.front(), out);
}

int ListView::measure(int width) const
{
    return static_cast<int>(shownItems().size()) + filterRows() + frameHeight(width);
}

void ListView::select(int index, UiEvents* out)
{
    int target = items.empty() ? -1 : std::clamp(index, 0, count() - 1);
    if (target == selection)
        return;

    selection = target;
    if (out) {
        UiEvent e = widgetEvent(UiEvent::Kind::Select, id());
        e.index = selection;
        out->push_back(std::move(e));
    }
}

int ListView::scrollTop() const
{
    int height = contentRect().height - filterRows();
    if (height <= 0)
        return 0;

    // Scrolling counts shown rows, not items.
    std::vector<int> shown = shownItems();
    int at = static_cast<int>(std::find(shown.begin(), shown.end(), selection) - shown.begin());
    if (at < static_cast<int>(shown.size())) {
        if (at < scroll)
            scroll = at;
        else if (at >= scroll + height)
            scroll = at - height + 1;
    }
    scroll = std::clamp(scroll, 0, std::max(0, static_cast<int>(shown.size()) - height));
    return scroll;
}

void ListView::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    Painter p = painter.clipped(inner);
    int top = scrollTop();
    std::vector<int> shown = shownItems();
    int first = inner.y + filterRows();
    if (!filter.empty()) {
        drawFilterLine(p, inner.x, inner.y, filter, style);
        if (shown.empty())
            drawNoMatches(p, inner.x, first, style);
    }

    for (int row = 0; first + row < inner.y + inner.height && top + row < static_cast<int>(shown.size()); ++row) {
        int index = shown[top + row];
        int y = first + row;
        Style itemStyle = style;
        if (index == selection) {
            itemStyle.bg = focused ? Theme::Selection : Theme::Inactive;
            p.fill({ inner.x, y, inner.width, 1 }, U' ', itemStyle);
        }
        p.text(inner.x, y, Unicode::fit(items[index], inner.width), itemStyle);
    }
}

bool ListView::onKey(const TerminalEvent& event, UiEvents& out)
{
    if (filterable) {
        if (event.key == 0x1B && !filter.empty()) {
            setFilter(U"", &out);
            return true;
        }
        std::u32string edited = filter;
        if (editFilter(edited, event)) {
            setFilter(std::move(edited), &out);
            return true;
        }
    }
    if (items.empty())
        return false;

    // Moves go by shown rows, so filtered-out items are skipped.
    std::vector<int> shown = shownItems();
    int last = static_cast<int>(shown.size()) - 1;
    int at = static_cast<int>(std::find(shown.begin(), shown.end(), selection) - shown.begin());
    auto moveTo = [&](int position) {
        if (last >= 0)
            select(shown[std::clamp(position, 0, last)], &out);
        return true;
    };
    int page = std::max(1, contentRect().height - filterRows() - 1);
    switch (event.key) {
    case Key::Up:       return moveTo(at - 1);
    case Key::Down:     return moveTo(at > last ? 0 : at + 1);
    case Key::PageUp:   return moveTo(at - page);
    case Key::PageDown: return moveTo(at > last ? page : at + page);
    case Key::Home:     return moveTo(0);
    case Key::End:      return moveTo(last);
    case '\r': {
        // Nothing to open while the filter hides the selection.
        if (at > last)
            return true;
        UiEvent e = widgetEvent(UiEvent::Kind::Activate, id());
        e.index = selection;
        out.push_back(std::move(e));
        return true;
    }
    }
    return false;
}

bool ListView::onMouse(const TerminalEvent& event, UiEvents& out)
{
    if (items.empty())
        return false;

    if (event.mouse == MouseAction::Wheel) {
        select(selection + (event.key == MouseButton::WheelUp ? -3 : 3), &out);
        return true;
    }

    if (event.mouse != MouseAction::Press || event.key != MouseButton::Left)
        return false;

    std::vector<int> shown = shownItems();
    int position = scrollTop() + (event.y - contentRect().y - filterRows());
    if (!contentRect().contains(event.x, event.y) || position >= static_cast<int>(shown.size()))
        return false;
    if (position < 0)
        return true;
    int index = shown[position];

    if (index == selection) {
        UiEvent e = widgetEvent(UiEvent::Kind::Activate, id());
        e.index = index;
        out.push_back(std::move(e));
    }
    else {
        select(index, &out);
    }
    return true;
}

// --- Completer ---

namespace {
    char32_t folded(char32_t ch)
    {
        return ch >= U'A' && ch <= U'Z' ? ch + (U'a' - U'A') : ch;
    }

    // How well `label` matches `query`, ignoring case: 0 starts with it, 1 contains it, 2 has its
    // letters in order, -1 not at all. `hits` gets the label positions that matched.
    int matchRank(std::u32string_view label, std::u32string_view query, std::vector<size_t>* hits = nullptr)
    {
        if (hits)
            hits->clear();
        if (query.empty())
            return 0;

        auto equalAt = [&](size_t at) {
            for (size_t k = 0; k < query.size(); ++k)
                if (folded(label[at + k]) != folded(query[k]))
                    return false;
            return true;
        };
        for (size_t at = 0; at + query.size() <= label.size(); ++at) {
            if (!equalAt(at))
                continue;
            if (hits)
                for (size_t k = 0; k < query.size(); ++k)
                    hits->push_back(at + k);
            return at == 0 ? 0 : 1;
        }

        std::vector<size_t> found;
        size_t q = 0;
        for (size_t i = 0; i < label.size() && q < query.size(); ++i)
            if (folded(label[i]) == folded(query[q])) {
                found.push_back(i);
                ++q;
            }
        if (q < query.size())
            return -1;
        if (hits)
            *hits = std::move(found);
        return 2;
    }
}

Completer::Completer(long id)
    : ListView(id)
{
    visible = false;
    canFocus = false;
}

Completer::~Completer()
{
    if (owner)
        owner->removeCompleter(this);
}

void Completer::addEntry(std::string_view label, std::string_view description, std::string_view arguments)
{
    entries.push_back({ sanitize(label, true), sanitize(description, true), sanitize(arguments, true) });
    filter(currentQuery);
}

void Completer::setChoices(std::string_view label, const std::vector<std::string>& choices)
{
    std::u32string name = sanitize(label, true);
    for (Entry& entry : entries)
        if (entry.label == name) {
            entry.choices.clear();
            for (const std::string& choice : choices)
                entry.choices.push_back(sanitize(choice, true));
        }
}

int Completer::argumentsOf(std::u32string_view label) const
{
    for (int i = 0; i < entryCount(); ++i) {
        const Entry& entry = entries[i];
        if (entry.label.size() != label.size() || (entry.arguments.empty() && entry.choices.empty()))
            continue;
        bool same = true;
        for (size_t k = 0; k < label.size() && same; ++k)
            same = folded(entry.label[k]) == folded(label[k]);
        if (same)
            return i;
    }
    return -1;
}

void Completer::showArguments(int entry, std::u32string_view word, bool first)
{
    argumentEntry = entry;
    currentQuery = word;
    shown.clear();
    items.clear();
    std::vector<std::pair<int, size_t>> ranked;
    const std::vector<std::u32string>& choices = entries[entry].choices;
    if (first)
        for (size_t i = 0; i < choices.size(); ++i)
            if (int rank = matchRank(choices[i], word); rank >= 0)
                ranked.push_back({ rank, i });
    std::stable_sort(ranked.begin(), ranked.end(),
        [](const auto& a, const auto& b) { return a.first < b.first; });
    for (const auto& [rank, index] : ranked) {
        shown.push_back(entry);
        items.push_back(choices[index]);
    }
    hinting = items.empty();
    if (hinting) {
        shown.push_back(entry);
        items.push_back(entries[entry].label);
    }
    selection = hinting ? -1 : 0;
    scroll = 0;
    visible = active;
}

void Completer::clearEntries()
{
    entries.clear();
    filter(currentQuery);
}

void Completer::filter(std::u32string_view query)
{
    if (argumentEntry >= 0 && argumentEntry < entryCount()) {
        showArguments(argumentEntry, query, true);
        return;
    }
    argumentEntry = -1;
    currentQuery = query;
    // Label matches by rank. Only when no label matches, descriptions that contain the query.
    std::vector<std::pair<int, int>> ranked;
    for (int i = 0; i < entryCount(); ++i)
        if (int rank = matchRank(entries[i].label, query); rank >= 0)
            ranked.push_back({ rank, i });
    if (ranked.empty())
        for (int i = 0; i < entryCount(); ++i)
            if (int rank = matchRank(entries[i].description, query); rank == 0 || rank == 1)
                ranked.push_back({ rank, i });
    std::stable_sort(ranked.begin(), ranked.end(),
        [](const auto& a, const auto& b) { return a.first < b.first; });

    shown.clear();
    items.clear();
    for (const auto& [rank, index] : ranked) {
        shown.push_back(index);
        items.push_back(entries[index].label);
    }
    selection = items.empty() ? -1 : 0;
    scroll = 0;
    // Open with no matches too ("No matches"): hiding it moved the prompt on every key.
    visible = active;
}

std::u32string Completer::selectedLabel() const
{
    return selection >= 0 && selection < count() ? items[selection] : std::u32string();
}

void Completer::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    Painter p = painter.clipped(inner);
    int top = scrollTop();

    // Descriptions line up after the longest label (with its arguments) shown, but leave them half
    // the row at least.
    // A command's choices show after its name ("/mcp reload"); its hint row like any entry.
    bool choiceRows = argumentEntry >= 0 && !hinting;
    int labelWidth = 0;
    for (int index = 0; index < count(); ++index) {
        const Entry& entry = entries[shown[index]];
        const std::u32string& after = choiceRows ? items[index] : entry.arguments;
        labelWidth = std::max(labelWidth, 1 + Unicode::width(entry.label) + (after.empty() ? 0 : 1 + Unicode::width(after)));
    }
    int descriptionX = inner.x + 1 + std::min(labelWidth, inner.width / 2) + 2;

    if (count() == 0 && inner.height > 0) {
        Style dim = style;
        dim.attrs |= Attr::Dim;
        p.text(inner.x + 2, inner.y, Unicode::fit(U"No matches", std::max(0, inner.width - 2)), dim);
    }

    std::vector<size_t> hits;
    for (int row = 0; row < inner.height && top + row < count(); ++row) {
        int index = top + row;
        int y = inner.y + row;
        Style line = style;
        if (index == selection) {
            line.bg = Theme::Selection;
            p.fill({ inner.x, y, inner.width, 1 }, U' ', line);
        }

        Style mark = line;
        mark.fg = Theme::BorderFocused;
        mark.attrs |= Attr::Bold;
        p.put(inner.x + 1, y, trigger, mark);

        // The matched letters stand out: the label's, or a choice's after it.
        auto putMatched = [&](std::u32string_view text, int x, bool marked) {
            if (marked)
                matchRank(text, currentQuery, &hits);
            else
                hits.clear();
            for (size_t i = 0; i < text.size();) {
                size_t next = Unicode::nextCluster(text, i);
                bool hit = std::find(hits.begin(), hits.end(), i) != hits.end();
                std::u32string_view cluster = text.substr(i, next - i);
                p.put(x, y, cluster, hit ? mark : line);
                x += Unicode::clusterWidth(cluster);
                i = next;
            }
            return x;
        };
        int x = putMatched(entries[shown[index]].label, inner.x + 2, argumentEntry < 0);
        if (choiceRows)
            x = putMatched(items[index], x + 1, true);

        if (const std::u32string& arguments = entries[shown[index]].arguments;
            !choiceRows && !arguments.empty() && x + 1 < inner.x + inner.width) {
            Style dim = line;
            dim.attrs |= Attr::Dim;
            p.text(x + 1, y, Unicode::fit(arguments, inner.x + inner.width - x - 1), dim);
            x += 1 + Unicode::width(arguments);
        }

        const std::u32string& description = entries[shown[index]].description;
        if (!description.empty() && descriptionX < inner.x + inner.width) {
            Style dim = line;
            dim.attrs |= Attr::Dim;
            int from = std::max(descriptionX, x + 2);
            p.text(from, y, Unicode::fit(description, inner.x + inner.width - from), dim);
        }
    }
}

bool Completer::onMouse(const TerminalEvent& event, UiEvents& out)
{
    if (event.mouse == MouseAction::Wheel) {
        select(selection + (event.key == MouseButton::WheelUp ? -1 : 1));
        return true;
    }
    if (event.mouse != MouseAction::Press || event.key != MouseButton::Left || !contentRect().contains(event.x, event.y))
        return false;
    int index = scrollTop() + (event.y - contentRect().y);
    if (index >= count())
        return false;
    select(index);
    if (owner)
        owner->accept(*this, false, out);
    return true;
}

// --- Spinner ---

namespace {
    constexpr char32_t spinnerFrames[] = {
        U'\x280B', U'\x2819', U'\x2839', U'\x2838', U'\x283C',
        U'\x2834', U'\x2826', U'\x2827', U'\x2807', U'\x280F'
    };
    constexpr int spinnerFrameCount = static_cast<int>(std::size(spinnerFrames));
    static_assert(spinnerFrameCount == Spinner::FrameCount);
}

char32_t Spinner::glyph(int frame)
{
    return spinnerFrames[((frame % spinnerFrameCount) + spinnerFrameCount) % spinnerFrameCount];
}

void Spinner::setLabel(std::string_view utf8)
{
    label = sanitize(utf8, true);
}

void Spinner::setActive(bool active)
{
    running = active;
}

bool Spinner::animate(int64_t nowMs)
{
    int next = static_cast<int>((nowMs / FrameMs) % spinnerFrameCount);
    if (next == currentFrame)
        return false;
    currentFrame = next;
    return true;
}

void Spinner::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    Painter p = painter.clipped(inner);
    int x = inner.x;
    if (running) {
        Style frameStyle = style;
        if (frameStyle.fg == DefaultColor)
            frameStyle.fg = Theme::Spinner;
        p.put(x, inner.y, spinnerFrames[currentFrame], frameStyle);
        x += 2;
    }
    p.text(x, inner.y, label, style);
}
