#include "AgentWidgets.h"
#include "Unicode.h"
#include "WidgetHelpers.h"

#include <algorithm>
#include <cmath>
#include <cstdio>

using namespace WidgetHelpers;

// --- TodoList ---

int TodoList::addItem(std::string_view utf8, State state)
{
    items.push_back({ sanitize(utf8, true), state });
    return count() - 1;
}

void TodoList::setItem(int index, std::string_view utf8)
{
    if (index >= 0 && index < count())
        items[index].text = sanitize(utf8, true);
}

void TodoList::setState(int index, State state)
{
    if (index >= 0 && index < count())
        items[index].state = state;
}

int TodoList::measure(int width) const
{
    int textWidth = std::max(1, contentWidth(width) - 2);
    int rows = 0;
    for (const Item& item : items)
        rows += static_cast<int>(wrapLines(item.text, textWidth).size());
    return rows + frameHeight(width);
}

void TodoList::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (inner.empty())
        return;
    Painter p = painter.clipped(inner);

    int y = inner.y;
    for (const Item& item : items) {
        Style mark = style;
        Style text = style;
        char32_t glyph = U'\x2610';
        switch (item.state) {
        case State::Pending:
            break;
        case State::Active:
            glyph = U'\x25D0';
            mark.fg = Theme::Mark;
            text.attrs |= Attr::Bold;
            break;
        case State::Done:
            glyph = U'\x2612';
            mark.fg = Theme::Done;
            text.attrs |= Attr::Dim | Attr::Strike;
            break;
        }

        p.put(inner.x, y, glyph, mark);
        for (const std::u32string& line : wrapText(item.text, std::max(1, inner.width - 2)))
            p.text(inner.x + 2, y++, line, text);
    }
}

// --- ToolCard ---

bool ToolCard::animate(int64_t nowMs)
{
    int next = static_cast<int>((nowMs / Spinner::FrameMs) % Spinner::FrameCount);
    if (next == currentFrame)
        return false;
    currentFrame = next;
    return true;
}

void ToolCard::draw(Painter& painter, bool focused) const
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
    Painter p = painter.clipped({ head.x, head.y, head.width, 1 });
    int x = head.x;
    int y = head.y;

    // Only a card with output can fold open.
    if (!children().empty()) {
        Style mark = line;
        mark.fg = Theme::Mark;
        p.put(x, y, expanded() ? U'\x25BE' : U'\x25B8', mark);
    }
    x += 2;

    Style status = line;
    char32_t glyph = U'\x2714';
    switch (current) {
    case Status::Running:
        glyph = Spinner::glyph(currentFrame);
        status.fg = Theme::Spinner;
        break;
    case Status::Done:
        status.fg = Theme::Done;
        break;
    case Status::Failed:
        glyph = U'\x2718';
        status.fg = Theme::DiffRemoved;
        break;
    }
    p.put(x, y, glyph, status);
    x += 2;

    Style bold = line;
    bold.attrs |= Attr::Bold;
    Style dim = line;
    dim.attrs |= Attr::Dim;
    x += p.text(x, y, name, bold);
    if (!detail.empty()) {
        x += p.text(x, y, U"(", dim);
        x += p.text(x, y, detail, dim);
        x += p.text(x, y, U")", dim);
    }
    if (!summary.empty())
        p.text(x + 2, y, summary, dim);
}

// --- StatusBar ---

void StatusBar::setLeft(std::string_view utf8)
{
    leftText = sanitize(utf8, true);
}

void StatusBar::setRight(std::string_view utf8)
{
    rightText = sanitize(utf8, true);
}

void StatusBar::setTokens(int64_t used, int64_t limit)
{
    usedTokens = std::max<int64_t>(0, used);
    tokenLimit = std::max<int64_t>(0, limit);
}

std::u32string StatusBar::formatCount(int64_t count)
{
    auto widen = [](const std::string& s) { return std::u32string(s.begin(), s.end()); };
    auto decimal = [&](double value, const char* unit) {
        char buffer[32];
        std::snprintf(buffer, sizeof buffer, "%.1f", value);
        std::string s = buffer;
        if (s.size() > 2 && s.compare(s.size() - 2, 2, ".0") == 0)
            s.resize(s.size() - 2);
        return widen(s + unit);
    };

    count = std::max<int64_t>(0, count);
    if (count < 1000)
        return widen(std::to_string(count));
    if (count < 10'000)
        return decimal(count / 1000.0, "k");
    if (count < 999'500)
        return widen(std::to_string((count + 500) / 1000) + "k");
    if (count < 9'950'000)
        return decimal(count / 1e6, "M");
    return widen(std::to_string((count + 500'000) / 1'000'000) + "M");
}

std::u32string StatusBar::tokenText() const
{
    if (tokenLimit > 0) {
        std::string percent = std::to_string(usedTokens * 100 / tokenLimit);
        return formatCount(usedTokens) + U" / " + formatCount(tokenLimit)
            + U" (" + std::u32string(percent.begin(), percent.end()) + U"%)";
    }
    if (usedTokens > 0)
        return formatCount(usedTokens) + U" tokens";
    return {};
}

void StatusBar::draw(Painter& painter, bool focused) const
{
    Panel::draw(painter, focused);

    Rect inner = contentRect();
    if (inner.empty())
        return;
    Painter p = painter.clipped(inner);
    int y = inner.y;

    std::u32string tokens = tokenText();
    bool meter = tokenLimit > 0;
    int rightWidth = Unicode::width(rightText);
    int tokenWidth = tokens.empty() ? 0 : Unicode::width(tokens) + (meter ? BarWidth + 1 : 0);
    int gap = rightWidth > 0 && tokenWidth > 0 ? 2 : 0;
    int total = rightWidth + gap + tokenWidth;

    int x = inner.x + inner.width - total;
    p.text(x, y, rightText, style);
    x += rightWidth + gap;

    if (meter) {
        double ratio = std::clamp(static_cast<double>(usedTokens) / static_cast<double>(tokenLimit), 0.0, 1.0);
        Style bar = style;
        bar.fg = ratio < 0.5 ? Theme::Done : ratio < 0.8 ? Theme::Warning : Theme::DiffRemoved;
        bar.bg = Theme::Inactive;
        int eighths = static_cast<int>(std::lround(ratio * BarWidth * 8));
        for (int i = 0; i < BarWidth; ++i) {
            int filled = std::clamp(eighths - 8 * i, 0, 8);
            char32_t ch = filled == 8 ? U'\x2588' : filled > 0 ? static_cast<char32_t>(0x2590 - filled) : U' ';
            p.put(x + i, y, ch, bar);
        }
        x += BarWidth + 1;
    }
    p.text(x, y, tokens, style);

    Style left = style;
    if (leftColor != DefaultColor)
        left.fg = leftColor;
    p.text(inner.x, y, Unicode::fit(leftText, std::max(0, inner.width - total - 1)), left);
}
