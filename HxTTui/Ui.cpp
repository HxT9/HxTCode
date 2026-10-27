#include "Ui.h"

#include <algorithm>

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
    for (; panel; panel = panel->parent())
        if (!panel->visible)
            return false;
    return true;
}

Panel* Ui::hitTest(Panel& panel, int x, int y)
{
    if (!panel.visible || !panel.rect().contains(x, y))
        return nullptr;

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
        passThrough.source = focused ? focused->id() : 0;
        break;
    }

    case TerminalEventType::Mouse: {
        Panel* target = hitTest(*rootPanel, event.x, event.y);
        bool press = event.key & (MouseButton::Left | MouseButton::Right | MouseButton::Middle);
        if (press && target) {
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
    drawTree(*rootPanel, { 0, 0, width, height });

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
