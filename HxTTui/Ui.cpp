#include "Ui.h"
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
    if (focused != panel)
        markDirty();
    focused = panel;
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
    if (!panel.showsChildren())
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
        resize(event.width, event.height);
        break;

    case TerminalEventType::Key: {
        // A hidden panel can't keep focus.
        if (focused && !isShown(focused))
            focused = nullptr;

        for (Panel* p = focused; p; p = p->parent())
            if (p->onKey(event, out)) {
                markDirty();
                return;
            }

        bool plainTab = event.key == '\t' && !(event.modifiers & (Modifier::Ctrl | Modifier::Alt));
        if (plainTab) {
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
                markDirty();
                return;
            }
        passThrough.source = focused ? focused->id() : 0;
        break;

    case TerminalEventType::Mouse: {
        Panel* target = hitTest(*rootPanel, event.x, event.y);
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
        }

        for (Panel* p = target; p; p = p->parent())
            if (p->onMouse(event, out)) {
                markDirty();
                return;
            }
        passThrough.source = target ? target->id() : 0;
        break;
    }

    case TerminalEventType::Quit:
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

    Rect inner = area.intersect(panel.contentRect());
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

    rootPanel->layout({ 0, 0, width, height });
    // A newly focused widget inside a scroll view is scrolled into sight.
    if (focused != revealed) {
        revealed = focused;
        if (focused && isShown(focused))
            for (Panel* p = focused->parent(); p; p = p->parent())
                if (p->reveal(*focused))
                    rootPanel->layout({ 0, 0, width, height });
    }
    drawTree(*rootPanel, { 0, 0, width, height });
    drawToasts();

    std::string out = renderDiff(front, back);

    int x = 0, y = 0;
    if (focused && isShown(focused) && focused->cursor(x, y) && focused->contentRect().contains(x, y))
        out += "\x1b[" + std::to_string(y + 1) + ";" + std::to_string(x + 1) + "H\x1b[?25h";
    else
        out += "\x1b[?25l";

    front = back;
    dirty = false;
    return out;
}
