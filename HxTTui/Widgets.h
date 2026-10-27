#pragma once
#include "ScreenBuffer.h"
#include "Terminal.h"

#include <memory>
#include <string>
#include <string_view>
#include <vector>

// What the UI hands to the app: a terminal event no widget used, or something a widget produced.
struct UiEvent {
    enum class Kind { Terminal, Submit };

    Kind kind = Kind::Terminal;
    long source = 0;
    TerminalEvent terminal{ TerminalEventType::Key };
    std::string text;
};

using UiEvents = std::vector<UiEvent>;

enum class Direction { Column, Row };

namespace Theme {
    constexpr Color BorderFocused = 0x5FAFFF;
    constexpr Color Border = 0x585858;
}

class Panel {
public:
    explicit Panel(long id) : panelId(id) {}
    virtual ~Panel() = default;

    long id() const { return panelId; }
    Panel* parent() const { return parentPanel; }
    const std::vector<std::unique_ptr<Panel>>& children() const { return childPanels; }
    Panel* add(std::unique_ptr<Panel> child);

    // Layout, set by the app. fixedSize > 0 takes that many cells along the parent's direction,
    // otherwise the panel shares the leftover space by flex weight.
    Direction direction = Direction::Column;
    int fixedSize = 0;
    int flex = 1;
    bool border = false;
    bool visible = true;
    // Lets the app opt a widget out of focus (e.g. a status bar).
    bool canFocus = true;
    std::u32string title;
    Style style;

    Rect rect() const { return area; }
    Rect contentRect() const { return border ? area.inset(1) : area; }
    void layout(const Rect& r);

    virtual bool focusable() const { return false; }
    virtual void draw(Painter& painter, bool focused) const;

    // Return true when the event was used. Widgets may push events for the app into `out`.
    virtual bool onKey(const TerminalEvent& event, UiEvents& out) { return false; }
    virtual bool onMouse(const TerminalEvent& event, UiEvents& out) { return false; }

    // Absolute cursor position while focused; false hides the cursor.
    virtual bool cursor(int& x, int& y) const { return false; }

private:
    long panelId;
    Panel* parentPanel = nullptr;
    std::vector<std::unique_ptr<Panel>> childPanels;
    Rect area;
};

// Word-wraps text to `width` columns. Words longer than a line are split.
std::vector<std::u32string> wrapText(std::u32string_view text, int width);

// Scrollable read-only text, sticks to the bottom while new text arrives (chat log style).
class TextView : public Panel {
public:
    using Panel::Panel;

    void setText(std::string_view utf8);
    void append(std::string_view utf8);
    const std::u32string& text() const { return content; }

    bool focusable() const override { return canFocus; }
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;

    // First visible wrapped line.
    int scrollTop() const;

private:
    void scrollBy(int lines);
    int maxScroll() const;

    std::u32string content;
    int scroll = 0;
    bool followTail = true;
};

// Single-line input. Enter submits the text and clears the box.
class TextBox : public Panel {
public:
    using Panel::Panel;

    void setText(std::string_view utf8);
    std::string text() const;
    int cursorPos() const { return caret; }

    bool focusable() const override { return canFocus; }
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool cursor(int& x, int& y) const override;

private:
    int viewStart() const;

    std::u32string content;
    int caret = 0;
    mutable int scrollX = 0;
};
