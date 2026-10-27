#include "Widgets.h"
#include "Utf8.h"

#include <algorithm>

Panel* Panel::add(std::unique_ptr<Panel> child)
{
    child->parentPanel = this;
    childPanels.push_back(std::move(child));
    return childPanels.back().get();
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
        label.resize(std::min<size_t>(label.size(), static_cast<size_t>(area.width - 4)));
        painter.text(area.x + 2, area.y, label, titleStyle);
    }
}

std::vector<std::u32string> wrapText(std::u32string_view text, int width)
{
    std::vector<std::u32string> lines;
    if (width <= 0)
        return lines;

    size_t start = 0;
    while (start <= text.size()) {
        size_t end = text.find(U'\n', start);
        if (end == std::u32string_view::npos)
            end = text.size();

        std::u32string line;
        for (char32_t ch : text.substr(start, end - start)) {
            if (ch == U'\r')
                continue;
            line += ch == U'\t' ? U' ' : ch;
        }

        if (line.empty())
            lines.emplace_back();

        size_t pos = 0;
        while (pos < line.size()) {
            size_t remaining = line.size() - pos;
            if (remaining <= static_cast<size_t>(width)) {
                lines.push_back(line.substr(pos));
                break;
            }

            // Break at the last space that fits, else split the word.
            size_t limit = pos + width;
            size_t space = line.rfind(U' ', limit);
            if (space != std::u32string::npos && space > pos) {
                lines.push_back(line.substr(pos, space - pos));
                pos = space + 1;
            }
            else {
                lines.push_back(line.substr(pos, width));
                pos = limit;
            }
        }

        if (end == text.size())
            break;
        start = end + 1;
    }
    return lines;
}

void TextView::setText(std::string_view utf8)
{
    content = Utf8::decode(utf8);
    scroll = 0;
    followTail = true;
}

void TextView::append(std::string_view utf8)
{
    content += Utf8::decode(utf8);
}

int TextView::maxScroll() const
{
    Rect inner = contentRect();
    int lines = static_cast<int>(wrapText(content, inner.width).size());
    return std::max(0, lines - inner.height);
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
    auto lines = wrapText(content, inner.width);
    int top = scrollTop();

    Painter p = painter.clipped(inner);
    for (int row = 0; row < inner.height && top + row < static_cast<int>(lines.size()); ++row)
        p.text(inner.x, inner.y + row, lines[top + row], style);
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
    if (event.key == MouseButton::WheelUp) {
        scrollBy(-3);
        return true;
    }
    if (event.key == MouseButton::WheelDown) {
        scrollBy(3);
        return true;
    }
    return false;
}

void TextBox::setText(std::string_view utf8)
{
    content = Utf8::decode(utf8);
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
    else if (caret >= scrollX + width)
        scrollX = caret - width + 1;
    return scrollX;
}

void TextBox::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (inner.empty())
        return;

    int start = viewStart();
    std::u32string_view visible(content);
    visible = visible.substr(std::min<size_t>(start, visible.size()));
    painter.clipped(inner).text(inner.x, inner.y, visible.substr(0, inner.width), style);
}

bool TextBox::onKey(const TerminalEvent& event, UiEvents& out)
{
    int key = event.key;
    bool ctrlOrAlt = event.modifiers & (Modifier::Ctrl | Modifier::Alt);
    int size = static_cast<int>(content.size());

    switch (key) {
    case '\r': {
        if (content.empty())
            return true;
        UiEvent submit;
        submit.kind = UiEvent::Kind::Submit;
        submit.source = id();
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
    if (key >= 0x20 && key != 0x7F && key < Key::Up && !ctrlOrAlt) {
        content.insert(content.begin() + caret, static_cast<char32_t>(key));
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

    x = inner.x + caret - viewStart();
    y = inner.y;
    return true;
}
