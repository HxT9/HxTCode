#include "Ui.h"

#include <chrono>
#include "Unicode.h"
#include "Utf8.h"

#include <algorithm>
#include <cstdlib>
#include <tuple>

Ui::Ui()
    : rootPanel(std::make_unique<Panel>(RootId))
{
    panels[RootId] = rootPanel.get();
}

Panel* Ui::find(long id) const
{
    auto it = panels.find(id);
    return it == panels.end() ? nullptr : it->second;
}

void Ui::unregister(Panel& panel)
{
    if (focused == &panel)
        focused = nullptr;
    if (captured == &panel)
        captured = nullptr;
    if (wheeled == &panel)
        wheeled = nullptr;
    if (revealed == &panel)
        revealed = nullptr;
    panels.erase(panel.id());
    for (const auto& child : panel.children())
        unregister(*child);
}

bool Ui::destroy(long id)
{
    Panel* panel = find(id);
    if (!panel || panel == rootPanel.get())
        return false;

    unregister(*panel);
    panel->parent()->remove(panel);
    markDirty();
    return true;
}

bool Ui::anyAnimating(const Panel& panel)
{
    if (!panel.visible)
        return false;
    if (panel.animating())
        return true;
    if (!panel.showsChildren())
        return false;
    for (const auto& child : panel.children())
        if (anyAnimating(*child))
            return true;
    return false;
}

bool Ui::animating() const
{
    return !toasts.empty() || anyAnimating(*rootPanel);
}

bool Ui::tickTree(Panel& panel, int64_t nowMs)
{
    if (!panel.visible)
        return false;
    bool changed = panel.animating() && panel.animate(nowMs);
    if (changed)
        panel.touch();
    if (!panel.showsChildren())
        return changed;
    for (const auto& child : panel.children())
        changed |= tickTree(*child, nowMs);
    return changed;
}

void Ui::tick(int64_t nowMs)
{
    if (tickTree(*rootPanel, nowMs))
        markDirty();

    for (Toast& t : toasts)
        if (t.until == 0)
            t.until = nowMs + t.durationMs;
    size_t before = toasts.size();
    std::erase_if(toasts, [nowMs](const Toast& t) { return nowMs >= t.until; });
    if (toasts.size() != before)
        markDirty();
}

void Ui::toast(std::string_view utf8, int durationMs, Color accent)
{
    std::u32string text;
    for (char32_t ch : Utf8::decode(utf8))
        if (ch != U'\r')
            text += ch == U'\t' ? U' ' : ch;
    if (static_cast<int>(toasts.size()) >= MaxToasts)
        toasts.erase(toasts.begin());
    toasts.push_back({ std::move(text), accent, std::max(1, durationMs) });
    markDirty();
}

void Ui::drawToasts()
{
    // Boxes hug the right edge, one row from the top, stacked down.
    int maxWidth = std::min(48, width - 2);
    if (maxWidth < 5)
        return;

    Painter painter(back, { 0, 0, width, height });
    int y = 1;
    for (const Toast& t : toasts) {
        std::vector<std::u32string> lines = wrapText(t.text, maxWidth - 4);
        int textWidth = 0;
        for (const std::u32string& line : lines)
            textWidth = std::max(textWidth, Unicode::width(line));
        Rect box{ width - 1 - (textWidth + 4), y, textWidth + 4, static_cast<int>(lines.size()) + 2 };
        if (box.y + box.height > height)
            break;

        painter.fill(box, U' ', Style{});
        painter.box(box, Style{ t.accent });
        for (size_t i = 0; i < lines.size(); ++i)
            painter.text(box.x + 2, box.y + 1 + static_cast<int>(i), lines[i], Style{});
        y += box.height;
    }
}

void Ui::setFocus(Panel* panel)
{
    if (panel && !panel->focusable())
        return;
    if (modal && isShown(modal)) {
        bool inside = false;
        for (Panel* p = panel; p && !inside; p = p->parent())
            inside = p == modal;
        if (!inside)
            return;
    }
    if (focused == panel)
        return;
    markDirty();
    Panel* left = focused;
    focused = panel;
    if (left) {
        left->onBlur();
        left->touch();
    }
    if (panel)
        panel->touch();
}

void Ui::clearSelection()
{
    if (selected)
        markDirty();
    selecting = false;
    selected = false;
}

std::pair<int, int> Ui::selectionSpan() const
{
    int from = selectFromY * width + selectFromX;
    int to = selectToY * width + selectToX;
    return { std::min(from, to), std::max(from, to) };
}

void Ui::drawSelection()
{
    if (!selected)
        return;
    auto [first, last] = selectionSpan();
    last = std::min(last, width * height - 1);
    for (int i = first; i <= last; ++i) {
        int x = i % width, y = i / width;
        Cell cell = back.at(x, y);
        if (cell.ch == Cell::WideTail)
            continue;
        cell.style.bg = Theme::Selection;
        back.set(x, y, back.text(x, y), cell.style);
    }
}

std::string Ui::selectedText() const
{
    if (!selected || front.width() != width || front.height() != height)
        return {};
    auto [first, last] = selectionSpan();
    std::u32string text;
    for (int y = first / width; y <= last / width && y < height; ++y) {
        int from = y == first / width ? first % width : 0;
        int to = y == last / width ? last % width : width - 1;
        // Starting on the right half of a wide char takes the whole char.
        if (from > 0 && front.at(from, y).ch == Cell::WideTail)
            --from;
        std::u32string line;
        for (int x = from; x <= to; ++x)
            if (front.at(x, y).ch != Cell::WideTail)
                line += front.text(x, y);
        while (!line.empty() && line.back() == U' ')
            line.pop_back();
        if (y != first / width)
            text += U'\n';
        text += line;
    }
    while (!text.empty() && text.back() == U'\n')
        text.pop_back();
    return Utf8::encode(text);
}

void Ui::collectFocusable(Panel& panel, std::vector<Panel*>& out)
{
    if (!panel.visible)
        return;
    if (panel.focusable())
        out.push_back(&panel);
    if (!panel.showsChildren())
        return;
    for (const auto& child : panel.children())
        collectFocusable(*child, out);
}

void Ui::focusNext(bool backwards)
{
    std::vector<Panel*> order;
    collectFocusable(*rootPanel, order);
    if (order.empty())
        return;

    auto it = std::find(order.begin(), order.end(), focused);
    if (it == order.end()) {
        setFocus(backwards ? order.back() : order.front());
        return;
    }

    size_t index = static_cast<size_t>(it - order.begin());
    size_t count = order.size();
    setFocus(order[backwards ? (index + count - 1) % count : (index + 1) % count]);
}

bool Ui::focusToward(int arrow)
{
    if (!focused)
        return false;
    bool vertical = arrow == Key::Up || arrow == Key::Down;
    bool forward = arrow == Key::Down || arrow == Key::Right;
    // Parked panels keep old rects: the moves are measured on a full layout.
    Panel::layoutAll = true;
    rootPanel->layout({ 0, 0, width, height });
    Panel::layoutAll = false;
    markDirty();
    Rect from = focused->rect();

    std::vector<Panel*> candidates;
    collectFocusable(*rootPanel, candidates);

    // Best: overlapping across the move, then nearest along it, then nearest across, then most aligned.
    Panel* best = nullptr;
    std::tuple<bool, int, int, int> bestScore;
    for (Panel* panel : candidates) {
        Rect to = panel->rect();
        if (panel == focused || to.empty())
            continue;
        int gap = vertical
            ? (forward ? to.y - (from.y + from.height) : from.y - (to.y + to.height))
            : (forward ? to.x - (from.x + from.width) : from.x - (to.x + to.width));
        if (gap < 0)
            continue;
        int fromStart = vertical ? from.x : from.y;
        int fromEnd = fromStart + (vertical ? from.width : from.height);
        int toStart = vertical ? to.x : to.y;
        int toEnd = toStart + (vertical ? to.width : to.height);
        int apart = std::max(0, std::max(fromStart, toStart) - std::min(fromEnd, toEnd));
        std::tuple<bool, int, int, int> score{ apart > 0, gap, apart, std::abs(toStart - fromStart) };
        if (!best || score < bestScore) {
            best = panel;
            bestScore = score;
        }
    }
    if (!best)
        return false;
    setFocus(best);
    return true;
}

void Ui::resize(int w, int h)
{
    if (w == width && h == height)
        return;
    width = std::max(0, w);
    height = std::max(0, h);
    markDirty();
}

bool Ui::isShown(const Panel* panel) const
{
    for (const Panel* p = panel; p; p = p->parent())
        if (!p->visible || (p != panel && !p->showsChildren()))
            return false;
    return true;
}

Panel* Ui::hitTest(Panel& panel, int x, int y)
{
    if (!panel.visible || !panel.rect().contains(x, y))
        return nullptr;
    // Children only show inside the child area (a scrolled column's are cut there).
    if (!panel.showsChildren() || !panel.childArea().contains(x, y))
        return &panel;

    // Later children draw on top, so test them first.
    const auto& children = panel.children();
    for (auto it = children.rbegin(); it != children.rend(); ++it)
        if (Panel* hit = hitTest(**it, x, y))
            return hit;
    return &panel;
}

void Ui::dispatch(const TerminalEvent& event, UiEvents& out)
{
    UiEvent passThrough;
    passThrough.terminal = event;

    switch (event.type) {
    case TerminalEventType::Resize:
        clearSelection();
        resize(event.width, event.height);
        break;

    case TerminalEventType::Key: {
        // A hidden panel can't keep focus.
        if (focused && !isShown(focused))
            focused = nullptr;

        // Ctrl+C: the focused input's marked text first, else the screen selection.
        if (event.key == 0x03) {
            bool marked = focused && !focused->copyText().empty();
            if (marked || selected) {
                UiEvent copy;
                copy.kind = UiEvent::Kind::Copy;
                copy.source = marked ? focused->id() : 0;
                copy.text = marked ? focused->copyText() : selectedText();
                out.push_back(std::move(copy));
                if (!marked)
                    clearSelection();
                return;
            }
        }

        for (Panel* p = focused; p; p = p->parent())
            if (p->onKey(event, out)) {
                p->touch();
                markDirty();
                return;
            }

        bool plainTab = event.key == '\t' && !(event.modifiers & (Modifier::Ctrl | Modifier::Alt));
        bool appShiftTab = plainTab && (event.modifiers & Modifier::Shift) && focused && focused->shiftTabToApp;
        if (plainTab && !appShiftTab) {
            focusNext(event.modifiers & Modifier::Shift);
            return;
        }

        bool arrow = event.key == Key::Up || event.key == Key::Down || event.key == Key::Left || event.key == Key::Right;
        if (arrow && event.modifiers == Modifier::None && focused && focused->arrowsMoveFocus() && focusToward(event.key))
            return;
        passThrough.source = focused ? focused->id() : 0;
        break;
    }

    case TerminalEventType::Paste:
        if (focused && !isShown(focused))
            focused = nullptr;
        for (Panel* p = focused; p; p = p->parent())
            if (p->onPaste(event.text, out)) {
                p->touch();
                markDirty();
                return;
            }
        passThrough.source = focused ? focused->id() : 0;
        break;

    case TerminalEventType::Mouse: {
        // The screen selection owns a left drag from its press to its release.
        if (event.mouse == MouseAction::Drag && selecting) {
            selectToX = std::clamp(event.x, 0, std::max(0, width - 1));
            selectToY = std::clamp(event.y, 0, std::max(0, height - 1));
            selected = true;
            markDirty();
            return;
        }
        if (event.mouse == MouseAction::Release && selecting) {
            selecting = false;
            if (selected) {
                captured = nullptr;
                return;
            }
        }
        // A right click over a selection copies it, like Ctrl+C.
        if (event.mouse == MouseAction::Press && event.key == MouseButton::Right && selected) {
            UiEvent copy;
            copy.kind = UiEvent::Kind::Copy;
            copy.text = selectedText();
            out.push_back(std::move(copy));
            clearSelection();
            return;
        }
        if (event.mouse == MouseAction::Press || event.mouse == MouseAction::Wheel)
            clearSelection();
        Panel* target = hitTest(*rootPanel, event.x, event.y);
        if (event.mouse == MouseAction::Press && event.key == MouseButton::Left && !(target && target->selectsWithMouse(event.x, event.y))) {
            selecting = true;
            selectFromX = selectToX = event.x;
            selectFromY = selectToY = event.y;
        }

        bool continuesPress = event.mouse == MouseAction::Drag || event.mouse == MouseAction::Release;
        if (continuesPress && captured)
            target = captured;
        if (event.mouse == MouseAction::Release)
            captured = nullptr;

        if (event.mouse == MouseAction::Press) {
            captured = target;
            // A press may clear a selection even when nobody handles it.
            markDirty();
            Panel* focusTarget = target;
            while (focusTarget && !focusTarget->focusable())
                focusTarget = focusTarget->parent();
            if (focusTarget)
                setFocus(focusTarget);
            // Anywhere else it pastes into the focused input, so a click on the messages fills the prompt.
            if (event.key == MouseButton::Right && focused && isShown(focused) && focused->pastesOnRightClick() && readClipboard) {
                std::string text = readClipboard();
                if (!text.empty()) {
                    focused->onPaste(text, out);
                    focused->touch();
                }
                return;
            }
        }

        // A turn of the wheel goes on scrolling what the last one did, unless it paused or the mouse moved.
        if (event.mouse == MouseAction::Wheel) {
            int64_t at = now();
            bool goesOn = wheeled && at - wheelAt < WheelPauseMs
                && std::abs(event.x - wheelX) < WheelMove && std::abs(event.y - wheelY) < WheelMove;
            wheelAt = at;
            if (!goesOn) {
                wheeled = nullptr;
                wheelX = event.x;
                wheelY = event.y;
            }
            for (Panel* p = goesOn ? wheeled : target; p; p = p->parent())
                if (p->onMouse(event, out)) {
                    wheeled = p;
                    p->touch();
                    markDirty();
                    return;
                }
            passThrough.source = target ? target->id() : 0;
            break;
        }

        for (Panel* p = target; p; p = p->parent())
            if (p->onMouse(event, out)) {
                p->touch();
                markDirty();
                return;
            }
        passThrough.source = target ? target->id() : 0;
        break;
    }

    case TerminalEventType::Quit:
    case TerminalEventType::Focus:
        break;

    case TerminalEventType::Tick:
        return;
    }

    out.push_back(std::move(passThrough));
}

void Ui::drawTree(const Panel& panel, const Rect& clip)
{
    if (!panel.visible)
        return;

    Rect area = clip.intersect(panel.rect());
    if (area.empty())
        return;

    Painter painter(back, area);
    panel.draw(painter, &panel == focused);
    if (!panel.showsChildren())
        return;

    Rect inner = area.intersect(panel.childArea());
    for (const auto& child : panel.children())
        drawTree(*child, inner);
}

std::string Ui::render()
{
    if (!dirty)
        return {};

    if (back.width() != width || back.height() != height)
        back.resize(width, height);
    else
        back.clear();

    using Clock = std::chrono::steady_clock;
    auto ms = [](Clock::time_point from) { return std::chrono::duration<double, std::milli>(Clock::now() - from).count(); };
    Clock::time_point start = Clock::now();
    Panel::layoutFocus = focused;
    Panel::layoutClip = { 0, 0, width, height };
    rootPanel->layout({ 0, 0, width, height });
    // A newly focused widget inside a scroll view is scrolled into sight.
    if (focused != revealed) {
        revealed = focused;
        if (focused && isShown(focused))
            for (Panel* p = focused->parent(); p; p = p->parent())
                if (p->reveal(*focused))
                    rootPanel->layout({ 0, 0, width, height });
    }
    Panel::layoutFocus = nullptr;
    times.layout = ms(start);
    start = Clock::now();
    drawTree(*rootPanel, { 0, 0, width, height });
    drawSelection();
    drawToasts();
    // A theme with its own text and background colors paints every cell, whatever the terminal's are.
    if (Theme::Text != DefaultColor || Theme::Background != DefaultColor)
        back.fillDefaults(Theme::Text, Theme::Background);

    times.draw = ms(start);
    start = Clock::now();
    std::string out = renderDiff(front, back);
    times.diff = ms(start);

    int x = 0, y = 0;
    if (focused && isShown(focused) && focused->cursor(x, y) && focused->contentRect().contains(x, y))
        out += "\x1b[" + std::to_string(y + 1) + ";" + std::to_string(x + 1) + "H\x1b[?25h";
    else
        out += "\x1b[?25l";

    front = back;
    dirty = false;
    return out;
}
