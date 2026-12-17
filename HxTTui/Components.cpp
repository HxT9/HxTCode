#include "Components.h"
#include "Unicode.h"
#include "Utf8.h"
#include "WidgetHelpers.h"

#include <cmath>
#include <cstdlib>

using namespace WidgetHelpers;

namespace {
    std::u32string widen(const std::string& ascii)
    {
        return std::u32string(ascii.begin(), ascii.end());
    }

    bool sameLetter(char32_t a, int key)
    {
        auto lower = [](int c) { return c >= 'A' && c <= 'Z' ? c + ('a' - 'A') : c; };
        return lower(static_cast<int>(a)) == lower(key);
    }
}

// --- ScrollView ---

Rect ScrollView::viewport() const
{
    Rect inner = contentRect();
    if (scrollbar)
        inner.width = std::max(0, inner.width - 1);
    return inner;
}

void ScrollView::layout(const Rect& r)
{
    setRect(r);
    Rect inner = contentRect();

    auto measureChildren = [&](int width, std::vector<int>& heights) {
        heights.clear();
        int total = 0;
        int shown = 0;
        for (const auto& child : children()) {
            int height = 0;
            if (child->visible) {
                height = child->heldHeight(width);
                total += height + (shown++ > 0 ? gap : 0);
            }
            heights.push_back(height);
        }
        return total;
    };

    // The scrollbar takes a column, which may wrap some text onto more rows. Measured first as the last
    // frame had it, so a steady chat is measured (and its texts wrapped) at one width only: texts keep
    // their wrapping for one width, and two would wrap the whole chat twice on every frame.
    std::vector<int> heights;
    bool bar = scrollbar && inner.width > 1;
    totalHeight = measureChildren(bar ? inner.width - 1 : inner.width, heights);
    // Narrower wraps to at least as many rows: what fits with the bar's column fits without it.
    bool needed = totalHeight > inner.height && inner.width > 1;
    if (bar && !needed)
        totalHeight = measureChildren(inner.width, heights);
    else if (!bar && needed)
        totalHeight = measureChildren(inner.width - 1, heights);
    scrollbar = needed;

    scroll = followTail ? maxScroll() : std::clamp(scroll, 0, maxScroll());

    // Only what's on screen is laid out inside: a long chat has thousands of cards, and each
    // key typed draws a frame. The rest just take their place.
    Rect view = viewport();
    Rect outerClip = layoutClip;
    layoutClip = layoutClip.intersect(view);
    int y = view.y - scroll;
    bool first = true;
    for (size_t i = 0; i < children().size(); ++i) {
        Panel& child = *children()[i];
        if (!child.visible) {
            place(child, { view.x, view.y, 0, 0 });
            continue;
        }
        if (!first)
            y += gap;
        first = false;
        place(child, { view.x, y, view.width, heights[i] });
        y += heights[i];
    }
    layoutClip = outerClip;
}

int ScrollView::measure(int width) const
{
    // At the width the children are laid out at: with last frame's scrollbar, its column off. A
    // second width would wrap and measure the whole chat again each frame (heights keep one width).
    int inner = contentWidth(width);
    if (scrollbar && inner > 1)
        --inner;
    int total = 0;
    int shown = 0;
    for (const auto& child : children())
        if (child->visible)
            total += child->heldHeight(inner) + (shown++ > 0 ? gap : 0);
    return total + frameHeight(width);
}

void ScrollView::scrollBy(int rows)
{
    int max = maxScroll();
    scroll = std::clamp(scroll + rows, 0, max);
    followTail = scroll >= max;
}

void ScrollView::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);
    if (!scrollbar)
        return;

    Rect inner = contentRect();
    int height = inner.height;
    int x = inner.x + inner.width - 1;
    int thumbTop, thumb;
    thumbRows(thumbTop, thumb);

    Style track = style;
    track.fg = Theme::Track;
    Style bar = style;
    bar.fg = Theme::Thumb;
    for (int row = 0; row < height; ++row) {
        bool onThumb = row >= thumbTop && row < thumbTop + thumb;
        painter.put(x, inner.y + row, onThumb ? U'\x2503' : U'\x2502', onThumb ? bar : track);
    }
}

bool ScrollView::onKey(const TerminalEvent& event, UiEvents&)
{
    if (maxScroll() == 0)
        return false;
    int page = std::max(1, contentRect().height - 1);
    switch (event.key) {
    case Key::Up:       scrollBy(-1); return true;
    case Key::Down:     scrollBy(1); return true;
    case Key::PageUp:   scrollBy(-page); return true;
    case Key::PageDown: scrollBy(page); return true;
    case Key::Home:     scrollBy(-totalHeight); return true;
    case Key::End:      scrollBy(totalHeight); return true;
    }
    return false;
}

bool ScrollView::onScrollbar(int x, int y) const
{
    Rect inner = contentRect();
    return scrollbar && x == inner.x + inner.width - 1 && y >= inner.y && y < inner.y + inner.height;
}

void ScrollView::thumbRows(int& top, int& size) const
{
    int height = contentRect().height;
    size = std::max(1, height * height / std::max(1, totalHeight));
    int max = maxScroll();
    top = max > 0 ? scroll * (height - size) / max : 0;
}

void ScrollView::dragThumb(int y)
{
    int top, size;
    thumbRows(top, size);
    int room = contentRect().height - size;
    int wanted = y - contentRect().y - grab;
    // Rounded up: draw() rounds the thumb's row down, so it lands right under the mouse.
    int target = room > 0 && wanted > 0 ? (wanted * maxScroll() + room - 1) / room : 0;
    scrollBy(std::clamp(target, 0, maxScroll()) - scroll);
}

bool ScrollView::onMouse(const TerminalEvent& event, UiEvents&)
{
    switch (event.mouse) {
    case MouseAction::Wheel:
        if (maxScroll() == 0)
            return false;
        scrollBy(event.key == MouseButton::WheelUp ? -3 : 3);
        return true;
    case MouseAction::Press:
        dragging = event.key == MouseButton::Left && onScrollbar(event.x, event.y);
        if (dragging) {
            // On the thumb it's held where it was pressed; on the track it jumps, held by its middle.
            int top, size;
            thumbRows(top, size);
            int row = event.y - contentRect().y;
            bool onThumb = row >= top && row < top + size;
            grab = onThumb ? row - top : size / 2;
            if (!onThumb)
                dragThumb(event.y);
        }
        return dragging;
    case MouseAction::Drag:
        if (dragging)
            dragThumb(event.y);
        return dragging;
    case MouseAction::Release: {
        bool was = dragging;
        dragging = false;
        return was;
    }
    default:
        return false;
    }
}

bool ScrollView::reveal(const Panel& descendant)
{
    Rect view = viewport();
    Rect target = descendant.rect();
    int shift = 0;
    if (target.y < view.y)
        shift = target.y - view.y;
    else if (target.y + target.height > view.y + view.height)
        // Show the bottom, but never push the top out of sight.
        shift = std::min(target.y + target.height - (view.y + view.height), target.y - view.y);
    if (shift == 0)
        return false;
    scrollBy(shift);
    return true;
}

// --- MessageView ---

MessageView::MessageView(long id)
    : TextView(id)
{
    setMarkdown(true);
    canFocus = false;
}

int MessageView::childRows(int width) const
{
    int inner = std::max(0, TextView::contentIn({ 0, 0, width, 1 }).width - 2);
    int rows = 0;
    for (const auto& child : children())
        if (child->visible)
            rows += child->heldHeight(inner);
    return rows;
}

Rect MessageView::contentIn(const Rect& outer) const
{
    Rect r = TextView::contentIn(outer);
    int top = (label.empty() ? 0 : 1) + childRows(outer.width);
    return { r.x + 2, r.y + top, std::max(0, r.width - 2), std::max(0, r.height - top) };
}

Rect MessageView::childArea() const
{
    Rect inner = TextView::contentIn(rect());
    int top = label.empty() ? 0 : 1;
    return { inner.x + 2, inner.y + top, std::max(0, inner.width - 2), std::max(0, inner.height - top) };
}

int MessageView::measure(int width) const
{
    // As contentIn has it, but the children measured once (contentIn measures them each call).
    constexpr int tall = 1 << 20;
    Rect text = TextView::contentIn({ 0, 0, width, tall });
    int rows = childRows(width);
    int frame = tall - text.height + (label.empty() ? 0 : 1) + rows;
    if (this->text().empty() && rows > 0)
        return frame;
    return linesAt(std::max(0, text.width - 2)) + frame;
}

void MessageView::layout(const Rect& r)
{
    // Takes the rect (not Panel::layout: that would lay every child out once more, in a column).
    setRect(r);
    Rect inner = TextView::contentIn(r);
    int x = inner.x + 2;
    int width = std::max(0, inner.width - 2);
    int y = inner.y + (label.empty() ? 0 : 1);
    // Hundreds of cards in one answer: those out of sight are parked (see Panel::place).
    for (const auto& child : children()) {
        if (!child->visible) {
            place(*child, { x, y, 0, 0 });
            continue;
        }
        int height = child->heldHeight(width);
        place(*child, { x, y, width, height });
        y += height;
    }
}

void MessageView::draw(Painter& painter, bool focused) const
{
    TextView::draw(painter, focused);

    Rect r = TextView::contentIn(rect());
    Style bar = style;
    bar.fg = accent;
    if (!mark.empty())
        painter.put(r.x, r.y, mark[0], bar);
    else
        for (int y = r.y; y < r.y + r.height; ++y)
            painter.put(r.x, y, U'\x258E', bar);

    if (!label.empty()) {
        Style heading = bar;
        heading.attrs |= Attr::Bold;
        painter.text(r.x + 2, r.y, Unicode::fit(label, std::max(0, r.width - 2)), heading);
    }
}

// --- Expander ---

void Expander::setExpanded(bool value, UiEvents* out)
{
    if (open == value)
        return;
    open = value;
    touch();
    if (out) {
        UiEvent e = widgetEvent(UiEvent::Kind::Toggle, id());
        e.index = open ? 1 : 0;
        out->push_back(std::move(e));
    }
}

Rect Expander::contentIn(const Rect& outer) const
{
    // Below the header, indented under the title; boxed: inside the frame, a column of room each side.
    Rect r = Panel::contentIn(outer);
    if (boxed)
        return { r.x + 4, r.y + 2, std::max(0, r.width - 6), std::max(0, r.height - 3) };
    return { r.x + 2, r.y + 1, std::max(0, r.width - 2), std::max(0, r.height - 1) };
}

void Expander::layout(const Rect& r)
{
    // Takes the rect; the children it laid out in flex shares are moved right after.
    Panel::layout(r);
    Rect inner = contentRect();
    int y = inner.y;
    int bottom = inner.y + inner.height;
    for (const auto& child : children()) {
        if (!child->visible) {
            child->layout({ inner.x, y, 0, 0 });
            continue;
        }
        int height = std::min(stackedHeight(*child, inner.width), std::max(0, bottom - y));
        child->layout({ inner.x, y, inner.width, height });
        y += height;
    }
}

int Expander::measure(int width) const
{
    if (open)
        return Panel::measure(width);
    // Only the header (and a border of the panel's own).
    constexpr int tall = 1 << 20;
    return tall - Panel::contentIn({ 0, 0, width, tall }).height + 1;
}

int Expander::headerRow() const
{
    return Panel::contentIn(rect()).y;
}

void Expander::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect head = Panel::contentIn(rect());
    if (head.empty())
        return;
    Style line = style;
    if (focused) {
        line.bg = Theme::Selection;
        painter.fill({ head.x, head.y, head.width, 1 }, U' ', line);
    }
    Style mark = line;
    mark.fg = markColor;
    painter.put(head.x, head.y, open ? U'\x25BE' : U'\x25B8', mark);

    Style heading = line;
    heading.attrs |= Attr::Bold;
    std::u32string shown(Unicode::fit(title, std::max(0, head.width - 2)));
    if (titleAccentChars > 0) {
        size_t split = std::min(shown.size(), static_cast<size_t>(titleAccentChars));
        Style verb = heading;
        verb.fg = titleAccent;
        painter.text(head.x + 2, head.y, shown.substr(0, split), verb);
        painter.text(head.x + 2 + Unicode::width(shown.substr(0, split)), head.y, shown.substr(split), line);
    }
    else
        painter.text(head.x + 2, head.y, shown, heading);

    Rect frame = { head.x + 2, head.y + 1, head.width - 2, Panel::contentIn(rect()).height - 1 };
    if (boxed && open && frame.width >= 2 && frame.height >= 2) {
        Style edge = style;
        edge.fg = Theme::Border;
        edge.attrs = 0;
        painter.box(frame, edge);
    }
}

bool Expander::onKey(const TerminalEvent& event, UiEvents& out)
{
    switch (event.key) {
    case '\r':
    case ' ':
        setExpanded(!open, &out);
        return true;
    case Key::Right:
        if (open)
            return false;
        setExpanded(true, &out);
        return true;
    case Key::Left:
        if (!open)
            return false;
        setExpanded(false, &out);
        return true;
    }
    return false;
}

bool Expander::onMouse(const TerminalEvent& event, UiEvents& out)
{
    if (event.mouse != MouseAction::Press || event.key != MouseButton::Left || event.y != headerRow())
        return false;
    // Only the arrow (and the gap after it) folds: the title stays free to click and select.
    int arrow = Panel::contentIn(rect()).x;
    if (event.x < arrow || event.x > arrow + 1)
        return false;
    setExpanded(!open, &out);
    return true;
}

// --- ChoiceList ---

int ChoiceList::addOption(std::string_view utf8)
{
    options.push_back(sanitize(utf8, true));
    marks.insert(marks.end() - 1, false);
    return count() - 1;
}

void ChoiceList::clearOptions()
{
    options.clear();
    marks.assign(1, marks.back());
    filter.clear();
    row = 0;
    scroll = 0;
}

std::vector<int> ChoiceList::shownRows() const
{
    std::vector<int> shown;
    for (int i = 0; i < count(); ++i)
        if (filter.empty() || containsFolded(options[i], filter))
            shown.push_back(i);
    if (hasCustom())
        shown.push_back(count());
    return shown;
}

int ChoiceList::current() const
{
    std::vector<int> shown = shownRows();
    return row >= 0 && row < static_cast<int>(shown.size()) ? shown[row] : -1;
}

void ChoiceList::setFilter(std::u32string text)
{
    // Without a filter, stay on the same option; with one, go to the first match.
    int was = current();
    filter = std::move(text);
    row = filter.empty() ? std::max(0, was) : 0;
    scroll = 0;
}

void ChoiceList::setCustom(std::string_view label, std::string_view hint)
{
    customLabel = sanitize(label, true);
    placeholder = sanitize(hint, true);
    if (!hasCustom()) {
        custom.clear();
        caret = 0;
        marks.back() = false;
        row = std::min(row, std::max(0, count() - 1));
    }
}

std::string ChoiceList::customText() const
{
    return Utf8::encode(custom);
}

void ChoiceList::setCustomText(std::string_view utf8)
{
    custom = sanitize(utf8, true);
    caret = static_cast<int>(custom.size());
    customEdited();
}

bool ChoiceList::checked(int index) const
{
    return index >= 0 && index < static_cast<int>(marks.size()) && marks[index];
}

void ChoiceList::setChecked(int index, bool value)
{
    if (index < 0 || index > count() || (index == count() && !hasCustom()))
        return;
    if (value && !multi)
        std::fill(marks.begin(), marks.end(), false);
    marks[index] = value;
}

void ChoiceList::pick(int index, UiEvents& out)
{
    if (index < 0 || index >= count())
        return;
    setChecked(index, multi ? !checked(index) : true);
    UiEvent e = widgetEvent(UiEvent::Kind::Select, id());
    e.index = index;
    out.push_back(std::move(e));
    if (!multi)
        setOpen(false);
}

void ChoiceList::setOpen(bool value)
{
    if (!dropdown || open == value)
        return;
    open = value;
    filter.clear();
    if (!open)
        return;
    // Open on the pick, so Enter right away keeps it.
    row = 0;
    for (int i = 0; i < rows(); ++i)
        if (checked(i)) {
            row = i;
            break;
        }
    if (onCustom())
        caret = static_cast<int>(custom.size());
}

int ChoiceList::measure(int width) const
{
    int shown = rows();
    if (dropdown)
        shown = open ? std::clamp(shownCount(), 1, std::max(1, maxOpenRows)) + filterRows() : 1;
    return shown + frameHeight(width);
}

bool ChoiceList::answered() const
{
    return std::find(marks.begin(), marks.end(), true) != marks.end();
}

void ChoiceList::customEdited()
{
    if (multi)
        marks.back() = !custom.empty();
    else if (!custom.empty())
        setChecked(count(), true);
    else
        marks.back() = false;
}

int ChoiceList::viewTop() const
{
    int height = contentRect().height - filterRows();
    if (height <= 0)
        return 0;
    if (row < scroll)
        scroll = row;
    else if (row >= scroll + height)
        scroll = row - height + 1;
    scroll = std::clamp(scroll, 0, std::max(0, shownCount() - height));
    return scroll;
}

std::u32string ChoiceList::prefix(int index) const
{
    if (multi)
        return checked(index) ? U"[x] " : U"[ ] ";
    return checked(index) ? U"(\x2022) " : U"( ) ";
}

void ChoiceList::drawClosed(Painter& p, const Rect& inner, bool focused) const
{
    Style line = style;
    if (focused) {
        line.bg = Theme::Selection;
        p.fill({ inner.x, inner.y, inner.width, 1 }, U' ', line);
    }
    std::u32string shown;
    for (int i = 0; i < count(); ++i)
        if (checked(i))
            shown += (shown.empty() ? U"" : U", ") + options[i];
    if (checked(count()))
        shown += (shown.empty() ? U"" : U", ") + custom;

    int x = inner.x;
    if (shown.empty()) {
        Style hint = line;
        hint.fg = Theme::Placeholder;
        hint.attrs |= Attr::Italic;
        x += p.text(x, inner.y, U"(none)", hint);
    }
    else {
        x += p.text(x, inner.y, shown, line);
    }
    Style mark = line;
    mark.fg = Theme::Mark;
    p.text(x, inner.y, U" \x25BE", mark);
}

void ChoiceList::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    Painter p = painter.clipped(inner);
    if (!listShown()) {
        drawClosed(p, inner, focused);
        return;
    }
    int top = viewTop();
    std::vector<int> shown = shownRows();
    int first = inner.y;
    if (!filter.empty()) {
        drawFilterLine(p, inner.x, first, filter, style);
        ++first;
        if (shown.empty())
            drawNoMatches(p, inner.x, first, style);
    }

    for (int r = 0; first + r < inner.y + inner.height && top + r < static_cast<int>(shown.size()); ++r) {
        int index = shown[top + r];
        int y = first + r;
        Style line = style;
        if (top + r == row) {
            line.bg = focused ? Theme::Selection : Theme::Inactive;
            p.fill({ inner.x, y, inner.width, 1 }, U' ', line);
        }
        Style mark = line;
        mark.fg = Theme::Mark;
        int x = inner.x + p.text(inner.x, y, prefix(index), mark);

        if (index < count()) {
            p.text(x, y, options[index], line);
            continue;
        }
        x += p.text(x, y, customLabel + U": ", line);
        if (custom.empty()) {
            Style hint = line;
            hint.fg = Theme::Placeholder;
            hint.attrs |= Attr::Italic;
            p.text(x, y, placeholder, hint);
        }
        else {
            p.text(x, y, custom, line);
        }
    }
}

bool ChoiceList::onKey(const TerminalEvent& event, UiEvents& out)
{
    if (!listShown()) {
        // Closed: only opening is ours, arrows move between fields. Typing opens it filtered.
        bool typed = filterable && isPrintable(event) && event.key != ' ';
        if (event.key != ' ' && event.key != '\r' && !typed)
            return false;
        setOpen(true);
        if (typed)
            setFilter(std::u32string(1, static_cast<char32_t>(event.key)));
        return true;
    }
    // First the filter goes, then the list.
    if (event.key == 0x1B && !filter.empty()) {
        setFilter(U"");
        return true;
    }
    if (isOpen() && event.key == 0x1B) {
        setOpen(false);
        return true;
    }

    // While filtering, typing and Backspace edit the filter, even with only the custom row left.
    if (!filter.empty()) {
        std::u32string edited = filter;
        if (editFilter(edited, event)) {
            setFilter(std::move(edited));
            return true;
        }
        // Enter on the custom row takes the filter as the answer when there's none yet.
        if (event.key == '\r' && onCustom() && custom.empty()) {
            custom = filter;
            caret = static_cast<int>(custom.size());
            customEdited();
        }
    }
    else if (onCustom()) {
        switch (event.key) {
        case '\b':
        case Key::Delete:
        case Key::Left:
        case Key::Right: {
            // No selection here: Shift moves like a plain arrow.
            int noAnchor = -1;
            editAt(custom, caret, noAnchor, event.key, event.modifiers & ~Modifier::Shift);
            customEdited();
            return true;
        }
        case Key::Home:
        case Key::End:
            // With nothing typed there is no text to move in: they move the row instead.
            if (custom.empty())
                break;
            caret = event.key == Key::Home ? 0 : static_cast<int>(custom.size());
            return true;
        }
        if (isPrintable(event)) {
            custom.insert(custom.begin() + caret, static_cast<char32_t>(event.key));
            ++caret;
            customEdited();
            return true;
        }
    }

    int last = shownCount() - 1;
    switch (event.key) {
    // At an end the arrows go on to the next field, but not out of an open dropdown.
    case Key::Up:
        if (row <= 0)
            return isOpen();
        --row;
        return true;
    case Key::Down:
        if (row >= last)
            return isOpen();
        ++row;
        if (onCustom())
            caret = static_cast<int>(custom.size());
        return true;
    case Key::Home:
        row = 0;
        return true;
    case Key::End:
        row = std::max(0, last);
        return true;
    case ' ':
    case '\r':
        // On the custom row the text already decides; options get checked.
        if (onCustom())
            setOpen(false);
        else if (current() >= 0)
            pick(current(), out);
        return true;
    }

    if (isPrintable(event)) {
        // Typing filters, when that's on.
        if (filterable && event.key != ' ') {
            setFilter(std::u32string(1, static_cast<char32_t>(event.key)));
            return true;
        }
        if (event.key >= '1' && event.key <= '9' && event.key - '1' < count()) {
            row = event.key - '1';
            pick(row, out);
            return true;
        }
        // Typing anywhere starts the custom answer.
        if (hasCustom()) {
            row = count();
            caret = static_cast<int>(custom.size());
            custom.insert(custom.begin() + caret, static_cast<char32_t>(event.key));
            ++caret;
            customEdited();
            return true;
        }
    }
    return false;
}

bool ChoiceList::onMouse(const TerminalEvent& event, UiEvents& out)
{
    Rect inner = contentRect();
    if (event.mouse != MouseAction::Press || event.key != MouseButton::Left || !inner.contains(event.x, event.y))
        return false;

    if (!listShown()) {
        setOpen(true);
        return true;
    }
    std::vector<int> shown = shownRows();
    int position = viewTop() + (event.y - inner.y - filterRows());
    if (position < 0)
        return true;
    if (position >= static_cast<int>(shown.size()))
        return false;
    row = position;
    if (shown[position] < count())
        pick(shown[position], out);
    else
        caret = static_cast<int>(custom.size());
    return true;
}

bool ChoiceList::onPaste(const std::string& utf8, UiEvents&)
{
    if (!hasCustom() || !listShown())
        return false;
    if (!onCustom()) {
        filter.clear();
        row = count();
        caret = static_cast<int>(custom.size());
    }
    std::u32string text = sanitize(utf8, true);
    custom.insert(caret, text);
    caret += static_cast<int>(text.size());
    customEdited();
    return true;
}

bool ChoiceList::cursor(int& x, int& y) const
{
    Rect inner = contentRect();
    if (!filter.empty() && listShown()) {
        x = inner.x + filterLineWidth(filter);
        y = inner.y;
        return true;
    }
    if (!onCustom() || !listShown())
        return false;
    x = inner.x + Unicode::width(prefix(count())) + Unicode::width(customLabel + U": ")
        + Unicode::width(std::u32string_view(custom).substr(0, caret));
    y = inner.y + row - viewTop();
    return true;
}

// --- ButtonRow ---

namespace {
    std::u32string buttonLabel(const std::u32string& item)
    {
        return U"[ " + item + U" ]";
    }

    constexpr int ButtonGap = 2;

    void activate(const ListView& list, UiEvents& out)
    {
        if (list.selected() < 0)
            return;
        UiEvent e = widgetEvent(UiEvent::Kind::Activate, list.id());
        e.index = list.selected();
        out.push_back(std::move(e));
    }
}

int ButtonRow::buttonAt(int x) const
{
    int pos = contentRect().x;
    for (int i = 0; i < count(); ++i) {
        int width = Unicode::width(buttonLabel(items[i]));
        if (x >= pos && x < pos + width)
            return i;
        pos += width + ButtonGap;
    }
    return -1;
}

void ButtonRow::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    Painter p = painter.clipped(inner);
    int x = inner.x;
    for (int i = 0; i < count(); ++i) {
        Style button = style;
        if (i == selection) {
            button.bg = focused ? Theme::Selection : Theme::Inactive;
            button.attrs |= Attr::Bold;
        }
        x += p.text(x, inner.y, buttonLabel(items[i]), button) + ButtonGap;
    }
}

bool ButtonRow::onKey(const TerminalEvent& event, UiEvents& out)
{
    if (items.empty())
        return false;

    switch (event.key) {
    case Key::Left:  select(selection - 1, &out); return true;
    case Key::Right: select(selection + 1, &out); return true;
    case Key::Home:  select(0, &out); return true;
    case Key::End:   select(count() - 1, &out); return true;
    case '\r':
    case ' ':
        activate(*this, out);
        return true;
    }

    if (isPrintable(event))
        for (int i = 0; i < count(); ++i)
            if (!items[i].empty() && sameLetter(items[i][0], event.key)) {
                select(i, &out);
                activate(*this, out);
                return true;
            }
    return false;
}

bool ButtonRow::onMouse(const TerminalEvent& event, UiEvents& out)
{
    if (event.mouse != MouseAction::Press || event.key != MouseButton::Left || event.y != contentRect().y)
        return false;
    int index = buttonAt(event.x);
    if (index < 0)
        return false;
    select(index, &out);
    activate(*this, out);
    return true;
}

// --- TabBar ---

namespace {
    std::u32string tabLabel(const std::u32string& item)
    {
        return U" " + item + U" ";
    }
}

int TabBar::tabAt(int x) const
{
    int pos = contentRect().x;
    for (int i = 0; i < count(); ++i) {
        int width = Unicode::width(tabLabel(items[i]));
        if (x >= pos && x < pos + width)
            return i;
        pos += width + 1;  // the separator
    }
    return -1;
}

void TabBar::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    Painter p = painter.clipped(inner);
    Style separator = style;
    separator.fg = Theme::Track;

    int x = inner.x;
    for (int i = 0; i < count(); ++i) {
        if (i > 0)
            p.put(x++, inner.y, U'\x2502', separator);
        Style tab = style;
        if (i == selection) {
            tab.fg = Theme::Mark;
            tab.attrs |= Attr::Bold | Attr::Underline;
            if (focused)
                tab.bg = Theme::Selection;
        }
        else {
            tab.attrs |= Attr::Dim;
        }
        x += p.text(x, inner.y, tabLabel(items[i]), tab);
    }
}

bool TabBar::onKey(const TerminalEvent& event, UiEvents& out)
{
    if (items.empty())
        return false;
    switch (event.key) {
    case Key::Left:  select(selection - 1, &out); return true;
    case Key::Right: select(selection + 1, &out); return true;
    case Key::Home:  select(0, &out); return true;
    case Key::End:   select(count() - 1, &out); return true;
    }
    return false;
}

bool TabBar::onMouse(const TerminalEvent& event, UiEvents& out)
{
    if (event.mouse != MouseAction::Press || event.key != MouseButton::Left || event.y != contentRect().y)
        return false;
    int index = tabAt(event.x);
    if (index < 0)
        return false;
    select(index, &out);
    return true;
}

// --- ProgressBar ---

void ProgressBar::setValue(double value)
{
    progress = std::isnan(value) ? 0 : std::clamp(value, 0.0, 1.0);
}

void ProgressBar::setLabel(std::string_view utf8)
{
    label = sanitize(utf8, true);
}

void ProgressBar::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (inner.empty())
        return;
    Painter p = painter.clipped(inner);

    std::u32string tail = U" " + widen(std::to_string(std::lround(progress * 100))) + U"%";
    if (!label.empty())
        tail += U" " + label;
    int barWidth = std::max(0, inner.width - Unicode::width(tail));

    // Eighths of a cell, so the bar moves smoothly.
    static constexpr char32_t partial[] = { U' ', U'\x258F', U'\x258E', U'\x258D', U'\x258C', U'\x258B', U'\x258A', U'\x2589' };
    long eighths = std::lround(progress * barWidth * 8);
    Style fill = style;
    fill.fg = Theme::Thumb;
    Style track = style;
    track.fg = Theme::Track;
    for (int c = 0; c < barWidth; ++c) {
        long cell = std::clamp(eighths - c * 8L, 0L, 8L);
        if (cell == 8)
            p.put(inner.x + c, inner.y, U'\x2588', fill);
        else if (cell == 0)
            p.put(inner.x + c, inner.y, U'\x2591', track);
        else
            p.put(inner.x + c, inner.y, partial[cell], fill);
    }
    p.text(inner.x + barWidth, inner.y, tail, style);
}

// --- TextView::setDiff ---

namespace {
    constexpr int GutterDigits = 4;

    std::string gutter(int line)
    {
        std::string number = line > 0 ? std::to_string(line) : "";
        if (number.size() < GutterDigits)
            number.insert(0, GutterDigits - number.size(), ' ');
        return number + " ";
    }

    // "@@ -12,3 +14,5 @@": first old and new line numbers.
    void parseHunk(std::string_view line, int& oldLine, int& newLine)
    {
        size_t minus = line.find('-');
        size_t plus = line.find('+');
        if (minus != std::string_view::npos)
            oldLine = std::atoi(std::string(line.substr(minus + 1)).c_str());
        if (plus != std::string_view::npos)
            newLine = std::atoi(std::string(line.substr(plus + 1)).c_str());
    }

    bool startsWith(std::string_view s, std::string_view prefix)
    {
        return s.substr(0, prefix.size()) == prefix;
    }
}

void TextView::setDiff(std::string_view diff)
{
    setText({});
    setMarkdown(false);

    const Style number{ Theme::DiffGutter };
    int oldLine = 0;
    int newLine = 0;
    bool firstLine = true;

    for (size_t start = 0; start < diff.size();) {
        size_t end = diff.find('\n', start);
        if (end == std::string_view::npos)
            end = diff.size();
        std::string_view line = diff.substr(start, end - start);
        start = end + 1;

        if (!firstLine)
            append("\n");
        firstLine = false;

        if (startsWith(line, "@@")) {
            parseHunk(line, oldLine, newLine);
            append(gutter(0), number);
            append(line, Style{ Theme::DiffHunk });
        }
        else if (startsWith(line, "diff ") || startsWith(line, "index ") || startsWith(line, "--- ") || startsWith(line, "+++ ")) {
            append(gutter(0), number);
            append(line, Style{ DefaultColor, DefaultColor, Attr::Bold });
        }
        else if (startsWith(line, "+")) {
            append(gutter(newLine), number);
            append(line, Style{ Theme::DiffAdded });
            if (newLine > 0)
                ++newLine;
        }
        else if (startsWith(line, "-")) {
            append(gutter(oldLine), number);
            append(line, Style{ Theme::DiffRemoved });
            if (oldLine > 0)
                ++oldLine;
        }
        else if (startsWith(line, "\\")) {
            // "\ No newline at end of file"
            append(gutter(0), number);
            append(line, Style{ Theme::DiffGutter });
        }
        else {
            append(gutter(newLine), number);
            append(line);
            if (newLine > 0)
                ++newLine;
            if (oldLine > 0)
                ++oldLine;
        }
    }
}

// --- QuestionForm ---

namespace {
    constexpr const char32_t* QuestionHint = U"\x2190/\x2192 questions \x00B7 \x2191/\x2193 move \x00B7 Enter pick \x00B7 Esc cancel";
    constexpr const char32_t* SubmitHint = U"\x2190/\x2192 questions \x00B7 \x2191/\x2193 move \x00B7 Enter confirm \x00B7 Esc cancel";
    constexpr const char32_t* SubmitOptions[] = { U"Submit answers", U"Cancel" };
    // Step bar and the blank row under it.
    constexpr int HeaderRows = 2;
    // Blank row and hint at the bottom.
    constexpr int FooterRows = 2;
}

int QuestionForm::addQuestion(std::string_view header, std::string_view question, bool multi)
{
    Page page{ sanitize(header, true), sanitize(question), std::make_unique<ChoiceList>(id()) };
    page.choices->multi = multi;
    pages.push_back(std::move(page));
    return count() - 1;
}

ChoiceList* QuestionForm::question(int index)
{
    return index >= 0 && index < count() ? pages[index].choices.get() : nullptr;
}

const ChoiceList* QuestionForm::question(int index) const
{
    return index >= 0 && index < count() ? pages[index].choices.get() : nullptr;
}

void QuestionForm::clear()
{
    pages.clear();
    current = 0;
    submitRow = 0;
}

void QuestionForm::setStep(int index)
{
    current = std::clamp(index, 0, count());
}

std::u32string QuestionForm::answerOf(int index) const
{
    const ChoiceList& list = *pages[index].choices;
    std::u32string answer;
    auto add = [&](const std::u32string& part) {
        if (!answer.empty())
            answer += U", ";
        answer += part;
    };
    for (int i = 0; i < list.count(); ++i)
        if (list.checked(i))
            add(list.option(i));
    if (list.checked(list.count()))
        add(Utf8::decode(list.customText()));
    return answer.empty() ? U"(no answer)" : answer;
}

std::string QuestionForm::recap() const
{
    std::u32string text;
    for (int i = 0; i < count(); ++i) {
        if (i > 0)
            text += U'\n';
        text += pages[i].header + U": " + answerOf(i);
    }
    return Utf8::encode(text);
}

int QuestionForm::textRows(int index, int width) const
{
    return std::max<int>(1, static_cast<int>(wrapLines(pages[index].text, std::max(1, width)).size()));
}

void QuestionForm::layout(const Rect& r)
{
    setRect(r);
    Rect inner = contentRect();
    for (int i = 0; i < count(); ++i) {
        ChoiceList& list = *pages[i].choices;
        int top = inner.y + HeaderRows + textRows(i, inner.width);
        list.layout({ inner.x, top, inner.width, list.measure(inner.width) });
    }
}

int QuestionForm::measure(int width) const
{
    // As tall as the tallest page, so switching pages doesn't move things around.
    int inner = contentWidth(width);
    int submitPage = HeaderRows + 1 + count() + 1 + 2 + FooterRows;
    int tallest = submitPage;
    for (int i = 0; i < count(); ++i)
        tallest = std::max(tallest, HeaderRows + textRows(i, inner) + pages[i].choices->measure(inner) + FooterRows);
    return tallest + frameHeight(width);
}

std::vector<std::u32string> QuestionForm::stepLabels() const
{
    std::vector<std::u32string> labels;
    for (const Page& page : pages)
        labels.push_back((page.choices->answered() ? U"\x2612 " : U"\x2610 ") + page.header);
    labels.push_back(U"\x2714 Submit");
    return labels;
}

int QuestionForm::stepAt(int x) const
{
    int pos = contentRect().x;
    std::vector<std::u32string> labels = stepLabels();
    for (int i = 0; i < static_cast<int>(labels.size()); ++i) {
        int width = Unicode::width(labels[i]) + 2;
        if (x >= pos && x < pos + width)
            return i;
        pos += width + 1;
    }
    return -1;
}

void QuestionForm::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (inner.empty())
        return;
    Painter p = painter.clipped(inner);

    std::vector<std::u32string> labels = stepLabels();
    int x = inner.x;
    for (int i = 0; i < static_cast<int>(labels.size()); ++i) {
        Style step = style;
        if (i == current) {
            step.bg = focused ? Theme::Selection : Theme::Inactive;
            step.attrs |= Attr::Bold;
        }
        else if (i < count() && !pages[i].choices->answered()) {
            step.attrs |= Attr::Dim;
        }
        x += p.text(x, inner.y, U" " + labels[i] + U" ", step) + 1;
    }

    Style bold = style;
    bold.attrs |= Attr::Bold;
    int y = inner.y + HeaderRows;
    if (!onSubmitPage()) {
        const Page& page = pages[current];
        for (const std::u32string& line : wrapText(page.text, inner.width))
            p.text(inner.x, y++, line, bold);
        page.choices->draw(p, focused);
    }
    else {
        p.text(inner.x, y++, U"Review your answers", bold);
        Style header = style;
        header.fg = Theme::Mark;
        for (int i = 0; i < count(); ++i) {
            int column = inner.x + 2 + p.text(inner.x + 2, y, pages[i].header + U": ", header);
            p.text(column, y++, answerOf(i), style);
        }
        ++y;
        for (int i = 0; i < 2; ++i, ++y) {
            Style line = style;
            if (i == submitRow) {
                line.bg = focused ? Theme::Selection : Theme::Inactive;
                p.fill({ inner.x, y, inner.width, 1 }, U' ', line);
            }
            p.text(inner.x, y, (i == submitRow ? U"\x203A " : U"  ") + std::u32string(SubmitOptions[i]), line);
        }
    }

    Style hint = style;
    hint.fg = Theme::Placeholder;
    p.text(inner.x, inner.y + inner.height - 1, onSubmitPage() ? SubmitHint : QuestionHint, hint);
}

void QuestionForm::finish(bool submit, UiEvents& out)
{
    UiEvent e = widgetEvent(submit ? UiEvent::Kind::Submit : UiEvent::Kind::Cancel, id());
    if (submit)
        e.text = recap();
    out.push_back(std::move(e));
}

bool QuestionForm::onKey(const TerminalEvent& event, UiEvents& out)
{
    bool plain = !(event.modifiers & (Modifier::Ctrl | Modifier::Alt));
    if (event.key == 0x1B && plain) {
        finish(false, out);
        return true;
    }
    if (event.key == '\t' && plain) {
        setStep(current + ((event.modifiers & Modifier::Shift) ? -1 : 1));
        return true;
    }

    ChoiceList* list = onSubmitPage() ? nullptr : pages[current].choices.get();
    // Left/Right move the caret while there's a custom answer to edit.
    bool editing = list && list->hasCustom() && list->cursorRow() == list->count() && !list->customText().empty();
    if (!editing && (event.key == Key::Left || event.key == Key::Right)) {
        setStep(current + (event.key == Key::Left ? -1 : 1));
        return true;
    }

    if (!list) {
        switch (event.key) {
        case Key::Up:   submitRow = 0; return true;
        case Key::Down: submitRow = 1; return true;
        case '1':       finish(true, out); return true;
        case '2':       finish(false, out); return true;
        case '\r':
        case ' ':
            finish(submitRow == 0, out);
            return true;
        }
        return false;
    }

    // The list's own Select events stay inside the form.
    UiEvents ignored;
    bool used = list->onKey(event, ignored);
    bool picks = event.key == '\r' || (event.key >= '1' && event.key <= '9');
    if (used && picks && !list->multi && list->answered())
        setStep(current + 1);
    return used;
}

bool QuestionForm::onMouse(const TerminalEvent& event, UiEvents& out)
{
    Rect inner = contentRect();
    if (event.mouse != MouseAction::Press || event.key != MouseButton::Left || !inner.contains(event.x, event.y))
        return false;

    if (event.y == inner.y) {
        int index = stepAt(event.x);
        if (index >= 0)
            setStep(index);
        return true;
    }

    if (onSubmitPage()) {
        int first = inner.y + HeaderRows + 1 + count() + 1;
        if (event.y == first || event.y == first + 1)
            finish(event.y == first, out);
        return true;
    }

    ChoiceList& list = *pages[current].choices;
    UiEvents ignored;
    bool used = list.onMouse(event, ignored);
    if (used && !ignored.empty() && !list.multi)
        setStep(current + 1);
    return used;
}

bool QuestionForm::onPaste(const std::string& utf8, UiEvents& out)
{
    return !onSubmitPage() && pages[current].choices->onPaste(utf8, out);
}

bool QuestionForm::cursor(int& x, int& y) const
{
    return !onSubmitPage() && pages[current].choices->cursor(x, y);
}
