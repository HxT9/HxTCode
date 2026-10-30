#pragma once
#include "Components.h"

#include <cstdint>

namespace Theme {
    constexpr Color Warning = 0xD7AF5F;
}

// A plan as a checklist: "[ ] to do", a half-filled circle for the step in progress (bold), and a
// ticked box for done ones (dimmed, struck through). Long items wrap under their text. Not focusable.
class TodoList : public Panel {
public:
    using Panel::Panel;

    enum class State { Pending, Active, Done };

    int addItem(std::string_view utf8, State state = State::Pending);
    void setItem(int index, std::string_view utf8);
    void setState(int index, State state);
    State state(int index) const { return items[index].state; }
    const std::u32string& item(int index) const { return items[index].text; }
    int count() const { return static_cast<int>(items.size()); }
    void clear() { items.clear(); }

    void draw(Painter& painter, bool focused) const override;
    int measure(int width) const override;

private:
    struct Item {
        std::u32string text;
        State state;
    };

    std::vector<Item> items;
};

// One tool call: a header "<status> Name(detail)  summary" that spins while the tool runs and turns
// into a green tick or a red cross. Its children (the tool's output) fold open like an Expander.
class ToolCard : public Expander {
public:
    using Expander::Expander;

    enum class Status { Running, Done, Failed };

    std::u32string name;
    std::u32string detail;
    std::u32string summary;

    void setStatus(Status value) { current = value; }
    Status status() const { return current; }
    int frame() const { return currentFrame; }

    void draw(Painter& painter, bool focused) const override;
    bool animating() const override { return current == Status::Running; }
    bool animate(int64_t nowMs) override;

private:
    Status current = Status::Running;
    int currentFrame = 0;
};

// One row: text on the left, text and a context meter on the right ("12.3k / 200k" and a small bar,
// green, then yellow past half, red past 80%). When space runs out the left text is cut first.
class StatusBar : public Panel {
public:
    using Panel::Panel;

    void setLeft(std::string_view utf8);
    void setRight(std::string_view utf8);
    // DefaultColor: the bar's own color.
    void setLeftColor(Color color) { leftColor = color; }
    const std::u32string& left() const { return leftText; }
    const std::u32string& right() const { return rightText; }

    // `limit` 0 shows only the count ("950 tokens"); `used` 0 too hides the meter.
    void setTokens(int64_t used, int64_t limit);
    // 950, 1.2k, 12k, 3.4M.
    static std::u32string formatCount(int64_t count);
    // What the meter shows, without the bar.
    std::u32string tokenText() const;

    void draw(Painter& painter, bool focused) const override;
    int measure(int width) const override { return 1 + frameHeight(width); }

    static constexpr int BarWidth = 8;

private:
    std::u32string leftText;
    std::u32string rightText;
    Color leftColor = DefaultColor;
    int64_t usedTokens = 0;
    int64_t tokenLimit = 0;
};
