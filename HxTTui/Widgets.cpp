#include "Widgets.h"
#include "Markdown.h"
#include "Unicode.h"
#include "Utf8.h"

#include <algorithm>

namespace {
    // Tabs become spaces and carriage returns go away, so text can be measured by width.
    std::u32string sanitize(std::string_view utf8, bool singleLine = false)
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

    UiEvent widgetEvent(UiEvent::Kind kind, long source)
    {
        UiEvent e;
        e.kind = kind;
        e.source = source;
        return e;
    }
}

Panel* Panel::add(std::unique_ptr<Panel> child)
{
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

    std::unique_ptr<Panel> owned = std::move(*it);
    childPanels.erase(it);
    owned->parentPanel = nullptr;
    return owned;
}

void Panel::layout(const Rect& r)
{
    area = r;
    Rect inner = contentRect();
    bool column = direction == Direction::Column;
    int total = column ? inner.height : inner.width;

    int fixedTotal = 0;
    int flexTotal = 0;
    for (const auto& child : childPanels) {
        if (!child->visible)
            continue;
        if (child->fixedSize > 0)
            fixedTotal += child->fixedSize;
        else
            flexTotal += std::max(0, child->flex);
    }

    int leftover = std::max(0, total - fixedTotal);
    int flexLeft = leftover;
    int flexWeightLeft = flexTotal;
    int offset = 0;

    for (const auto& child : childPanels) {
        if (!child->visible) {
            child->layout({ inner.x, inner.y, 0, 0 });
            continue;
        }

        int size;
        if (child->fixedSize > 0) {
            size = std::min(child->fixedSize, std::max(0, total - offset));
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

        Rect childRect = column
            ? Rect{ inner.x, inner.y + offset, inner.width, size }
            : Rect{ inner.x + offset, inner.y, size, inner.height };
        child->layout(childRect);
        offset += size;
    }
}

void Panel::draw(Painter& painter, bool focused) const
{
    painter.fill(area, U' ', style);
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
                int w = Unicode::width(text[i]);
                if (used + w > width)
                    break;
                if (text[i] == U' ')
                    lastSpace = i;
                used += w;
                ++i;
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
                    i = pos + 1;  // a single char wider than the line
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
    changed();
}

void TextView::append(std::string_view utf8, const Style& style)
{
    std::u32string text = sanitize(utf8);
    content += text;
    styles.insert(styles.end(), text.size(), style);
    changed();
}

void TextView::setMarkdown(bool enabled)
{
    if (markdownEnabled == enabled)
        return;
    markdownEnabled = enabled;
    changed();
}

const TextView::Rendered& TextView::rendered() const
{
    int width = contentRect().width;
    if (cacheVersion == version && cacheWidth == width)
        return cache;

    if (markdownEnabled) {
        renderMarkdown(content, styles, cache.text, cache.styles);
        cache.lines = wrapLines(cache.text, width);
    }
    else {
        // Plain text is drawn straight from `content`; no need to copy it.
        cache.text.clear();
        cache.styles.clear();
        cache.lines = wrapLines(content, width);
    }
    cacheVersion = version;
    cacheWidth = width;
    return cache;
}

int TextView::maxScroll() const
{
    int lines = static_cast<int>(rendered().lines.size());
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

void TextView::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    const Rendered& view = rendered();
    const std::u32string& text = markdownEnabled ? view.text : content;
    const std::vector<Style>& textStyles = markdownEnabled ? view.styles : styles;
    int top = scrollTop();

    Painter p = painter.clipped(inner);
    for (int row = 0; row < inner.height && top + row < static_cast<int>(view.lines.size()); ++row) {
        const LineSpan& line = view.lines[top + row];
        int x = inner.x;
        for (size_t i = line.start; i < line.end; ++i) {
            p.put(x, inner.y + row, text[i], layered(textStyles[i], style));
            x += Unicode::width(text[i]);
        }
    }
}

bool TextView::onKey(const TerminalEvent& event, UiEvents&)
{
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

bool TextView::onMouse(const TerminalEvent& event, UiEvents&)
{
    if (event.mouse != MouseAction::Wheel)
        return false;
    scrollBy(event.key == MouseButton::WheelUp ? -3 : 3);
    return true;
}

// --- TextBox ---

void TextBox::setText(std::string_view utf8)
{
    content = sanitize(utf8, true);
    caret = static_cast<int>(content.size());
}

std::string TextBox::text() const
{
    return Utf8::encode(content);
}

int TextBox::viewStart() const
{
    int width = contentRect().width;
    if (width <= 0)
        return 0;

    // Keep the caret inside the visible window, with room for it after the last char.
    if (caret < scrollX)
        scrollX = caret;
    while (scrollX < caret && Unicode::width(std::u32string_view(content).substr(scrollX, caret - scrollX)) > width - 1)
        ++scrollX;
    return scrollX;
}

void TextBox::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (inner.empty())
        return;

    std::u32string_view visible(content);
    visible = visible.substr(std::min<size_t>(viewStart(), visible.size()));
    painter.clipped(inner).text(inner.x, inner.y, Unicode::fit(visible, inner.width), style);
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
        scrollX = 0;
        return true;
    }
    case '\b':
        if (caret > 0) {
            content.erase(caret - 1, 1);
            --caret;
        }
        return true;
    case Key::Delete:
        if (caret < size)
            content.erase(caret, 1);
        return true;
    case Key::Left:
        caret = std::max(0, caret - 1);
        return true;
    case Key::Right:
        caret = std::min(size, caret + 1);
        return true;
    case Key::Home:
        caret = 0;
        return true;
    case Key::End:
        caret = size;
        return true;
    }

    // Printable text only; control chars and shortcuts go up to the app.
    if (isPrintable(event)) {
        content.insert(content.begin() + caret, static_cast<char32_t>(event.key));
        ++caret;
        return true;
    }
    return false;
}

bool TextBox::cursor(int& x, int& y) const
{
    Rect inner = contentRect();
    if (inner.empty())
        return false;

    int start = viewStart();
    x = inner.x + Unicode::width(std::u32string_view(content).substr(start, caret - start));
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

void TextArea::setText(std::string_view utf8)
{
    content = sanitize(utf8);
    caret = static_cast<int>(content.size());
}

std::string TextArea::text() const
{
    return Utf8::encode(content);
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

bool TextArea::moveVertical(int delta)
{
    auto lines = wrapLines(content, wrapWidth(contentRect()));
    int row = 0, column = 0;
    caretRowColumn(lines, row, column);

    int target = row + delta;
    if (target < 0 || target >= static_cast<int>(lines.size()))
        return false;

    const LineSpan& line = lines[target];
    size_t last = line.end;
    // On a hard-split row the end index already belongs to the next row.
    if (target + 1 < static_cast<int>(lines.size()) && lines[target + 1].start == line.end && line.end > line.start)
        last = line.end - 1;

    size_t index = line.start;
    int used = 0;
    while (index < last) {
        int w = Unicode::width(content[index]);
        if (used + w > column)
            break;
        used += w;
        ++index;
    }
    caret = static_cast<int>(index);
    return true;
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
    for (int r = 0; r < inner.height && top + r < static_cast<int>(lines.size()); ++r) {
        const LineSpan& line = lines[top + r];
        p.text(inner.x, inner.y + r, text.substr(line.start, line.end - line.start), style);
    }
}

bool TextArea::onKey(const TerminalEvent& event, UiEvents& out)
{
    int size = static_cast<int>(content.size());
    bool shift = event.modifiers & Modifier::Shift;

    // Ctrl+Enter arrives as a line feed on Windows.
    if ((event.key == '\r' && shift) || event.key == '\n') {
        content.insert(content.begin() + caret, U'\n');
        ++caret;
        return true;
    }

    switch (event.key) {
    case '\r': {
        if (content.empty())
            return true;
        UiEvent submit = widgetEvent(UiEvent::Kind::Submit, id());
        submit.text = text();
        out.push_back(std::move(submit));
        content.clear();
        caret = 0;
        scrollY = 0;
        return true;
    }
    case '\b':
        if (caret > 0) {
            content.erase(caret - 1, 1);
            --caret;
        }
        return true;
    case Key::Delete:
        if (caret < size)
            content.erase(caret, 1);
        return true;
    case Key::Left:
        caret = std::max(0, caret - 1);
        return true;
    case Key::Right:
        caret = std::min(size, caret + 1);
        return true;
    case Key::Home: {
        size_t lineStart = caret == 0 ? std::u32string::npos : content.rfind(U'\n', caret - 1);
        caret = lineStart == std::u32string::npos ? 0 : static_cast<int>(lineStart) + 1;
        return true;
    }
    case Key::End: {
        size_t lineEnd = content.find(U'\n', caret);
        caret = lineEnd == std::u32string::npos ? size : static_cast<int>(lineEnd);
        return true;
    }
    case Key::Up:
        return moveVertical(-1);
    case Key::Down:
        return moveVertical(1);
    }

    if (isPrintable(event)) {
        content.insert(content.begin() + caret, static_cast<char32_t>(event.key));
        ++caret;
        return true;
    }
    return false;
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
    int height = contentRect().height;
    if (height <= 0)
        return 0;

    if (selection >= 0) {
        if (selection < scroll)
            scroll = selection;
        else if (selection >= scroll + height)
            scroll = selection - height + 1;
    }
    scroll = std::clamp(scroll, 0, std::max(0, count() - height));
    return scroll;
}

void ListView::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    Painter p = painter.clipped(inner);
    int top = scrollTop();

    for (int row = 0; row < inner.height && top + row < count(); ++row) {
        int index = top + row;
        Style itemStyle = style;
        if (index == selection) {
            itemStyle.bg = focused ? Theme::Selection : 0x3A3A3A;
            p.fill({ inner.x, inner.y + row, inner.width, 1 }, U' ', itemStyle);
        }
        p.text(inner.x, inner.y + row, Unicode::fit(items[index], inner.width), itemStyle);
    }
}

bool ListView::onKey(const TerminalEvent& event, UiEvents& out)
{
    if (items.empty())
        return false;

    int page = std::max(1, contentRect().height - 1);
    switch (event.key) {
    case Key::Up:       select(selection - 1, &out); return true;
    case Key::Down:     select(selection + 1, &out); return true;
    case Key::PageUp:   select(selection - page, &out); return true;
    case Key::PageDown: select(selection + page, &out); return true;
    case Key::Home:     select(0, &out); return true;
    case Key::End:      select(count() - 1, &out); return true;
    case '\r': {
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

    int index = scrollTop() + (event.y - contentRect().y);
    if (!contentRect().contains(event.x, event.y) || index >= count())
        return false;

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

// --- Spinner ---

namespace {
    constexpr char32_t spinnerFrames[] = {
        U'\x280B', U'\x2819', U'\x2839', U'\x2838', U'\x283C',
        U'\x2834', U'\x2826', U'\x2827', U'\x2807', U'\x280F'
    };
    constexpr int spinnerFrameCount = static_cast<int>(std::size(spinnerFrames));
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
