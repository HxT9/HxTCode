#pragma once
#include "Highlight.h"
#include "Widgets.h"


// Stacks its children top to bottom, each as tall as it wants (Panel::measure), and scrolls them.
// Sticks to the bottom while it's there, like a chat. A scrollbar shows up when it overflows.
class ScrollView : public Panel {
public:
    using Panel::Panel;

    // Empty rows between children.
    int gap = 0;

    void layout(const Rect& r) override;
    int measure(int width) const override;
    bool focusable() const override { return canFocus; }
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    bool reveal(const Panel& descendant) override;
    bool selectsWithMouse(int x, int y) const override { return onScrollbar(x, y); }

    int scrollTop() const { return scroll; }
    int contentHeight() const { return totalHeight; }
    void scrollBy(int rows);

private:
    // Where the children show: the content rect minus the scrollbar column.
    Rect viewport() const;
    int maxScroll() const { return std::max(0, totalHeight - contentRect().height); }
    bool onScrollbar(int x, int y) const;
    // The thumb's first row (from the top of the bar) and its height.
    void thumbRows(int& top, int& size) const;
    // Scrolls so the thumb's grabbed row is at screen row `y`.
    void dragThumb(int y);

    int scroll = 0;
    // A left press on the scrollbar, until it's let go.
    bool dragging = false;
    // Which row of the thumb the mouse holds.
    int grab = 0;
    bool followTail = true;
    int totalHeight = 0;
    bool scrollbar = false;
};

// One chat message: a colored bar down the left side, a bold label on top, markdown text below.
// Not focusable, so Tab skips it; it can still be selected and copied with the mouse.
class MessageView : public TextView {
public:
    explicit MessageView(long id);

    std::u32string label;
    Color accent = Theme::BorderFocused;
    // Set: this glyph on the first row (in the accent) instead of the bar down the side.
    std::u32string mark;

    // Children (a thinking box, tool cards) stack under the label, above the text, inside the bar.
    Rect contentIn(const Rect& outer) const override;
    Rect childArea() const override;
    void layout(const Rect& r) override;
    // No empty text row under children while the text hasn't started.
    int measure(int width) const override;
    void draw(Painter& painter, bool focused) const override;

private:
    // Rows the children take at `width` (the message's full width).
    int childRows(int width) const;
};

// A header line ("> title") that shows or hides its children. Enter, Space or a click on the header
// toggles it; Right opens, Left closes. Raises Toggle.
class Expander : public Panel {
public:
    using Panel::Panel;

    // The fold arrow's color; the title uses the panel's style.
    Color markColor = Theme::Mark;
    // Open, the content sits in a rounded frame, indented under the title.
    bool boxed = false;
    // The title's first chars ("Ran" in "Ran npm test") in this color, bold; the rest plain.
    int titleAccentChars = 0;
    Color titleAccent = DefaultColor;

    bool expanded() const { return open; }
    // Emits Toggle into `out` when the state changes and `out` is given.
    void setExpanded(bool value, UiEvents* out = nullptr);

    bool focusable() const override { return canFocus; }
    bool showsChildren() const override { return open; }
    Rect contentIn(const Rect& outer) const override;
    // Children stack at their own heights (as measure() adds them up), not equal flex shares.
    void layout(const Rect& r) override;
    int measure(int width) const override;
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;

private:
    int headerRow() const;

    bool open = false;
};

// Options to pick one of ("( )" radio buttons) or many of ("[ ]" checkboxes).
// An optional last "Other" row takes typed text; typing into it picks it.
// Up/Down move; Enter, Space or an option's number checks it (flips it in multi mode).
// Each change raises Select with the row. QuestionForm puts several of these behind one Submit.
// As a dropdown it shows only the pick on one row; Enter, Space or a click opens the list, a pick,
// Enter on the custom row, Esc or leaving it closes it again.
class ChoiceList : public Panel {
public:
    using Panel::Panel;

    bool multi = false;
    bool dropdown = false;
    // Rows an open dropdown shows at most; more scroll.
    int maxOpenRows = 8;
    // Typing away from the custom row shows only the options containing it (see ListView::filterable).
    // A closed dropdown opens on the first key.
    bool filterable = false;

    bool isOpen() const { return dropdown && open; }
    void setOpen(bool value);

    int addOption(std::string_view utf8);
    void clearOptions();
    int count() const { return static_cast<int>(options.size()); }
    const std::u32string& option(int index) const { return options[index]; }
    // Something is checked (a non-empty custom answer counts).
    bool answered() const;

    // Turns on the custom row (an empty label turns it off).
    void setCustom(std::string_view label, std::string_view placeholder);
    bool hasCustom() const { return !customLabel.empty(); }
    std::string customText() const;
    void setCustomText(std::string_view utf8);

    // `index` == count() is the custom row. In single mode checking one unchecks the others.
    bool checked(int index) const;
    void setChecked(int index, bool value);

    // The option (or count() for the custom row) the cursor is on, -1 when a filter hides them all.
    int cursorRow() const { return current(); }

    bool focusable() const override { return canFocus; }
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    bool onPaste(const std::string& utf8, UiEvents& out) override;
    bool cursor(int& x, int& y) const override;
    int measure(int width) const override;
    void onBlur() override { setOpen(false); }

private:
    int rows() const { return count() + (hasCustom() ? 1 : 0); }
    // The rows on screen, as option indices: the ones containing the filter, then the custom row.
    std::vector<int> shownRows() const;
    int shownCount() const { return static_cast<int>(shownRows().size()); }
    int current() const;
    // An open dropdown being filtered shows what was typed on a line of its own.
    int filterRows() const { return filter.empty() ? 0 : 1; }
    void setFilter(std::u32string text);
    // Closed dropdowns show one summary row instead of the list.
    bool listShown() const { return !dropdown || open; }
    void drawClosed(Painter& painter, const Rect& inner, bool focused) const;
    bool onCustom() const { return hasCustom() && current() == count(); }
    // Checks the row (single) or flips it (multi), raising Select.
    void pick(int index, UiEvents& out);
    // The custom row is picked exactly when it holds text.
    void customEdited();
    int viewTop() const;
    std::u32string prefix(int index) const;

    std::vector<std::u32string> options;
    // One per option, plus one for the custom row.
    std::vector<bool> marks = { false };
    std::u32string customLabel;
    std::u32string placeholder;
    std::u32string custom;
    int caret = 0;
    // Position of the cursor among the shown rows.
    int row = 0;
    mutable int scroll = 0;
    bool open = false;
    // Typed in an open dropdown, away from the custom row: only options containing it are shown.
    std::u32string filter;
};

// A row of buttons ("[ Yes ]  [ No ]") on top of a list: the list API adds the labels.
// Left/Right move, Enter or Space activates, so does a click or a label's first letter. Raises Activate.
class ButtonRow : public ListView {
public:
    using ListView::ListView;

    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    int measure(int width) const override { return 1 + frameHeight(width); }

private:
    // Button under column x, -1 if none.
    int buttonAt(int x) const;
};

// Tabs in a row on top of a list. Left/Right or a click switch tabs; raises Select.
class TabBar : public ListView {
public:
    using ListView::ListView;

    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    int measure(int width) const override { return 1 + frameHeight(width); }

private:
    int tabAt(int x) const;
};

// A bar filled from 0 to 1, then the percentage and a label.
class ProgressBar : public Panel {
public:
    using Panel::Panel;

    void setValue(double value);
    double value() const { return progress; }
    void setLabel(std::string_view utf8);

    void draw(Painter& painter, bool focused) const override;
    int measure(int width) const override { return 1 + frameHeight(width); }

private:
    double progress = 0;
    std::u32string label;
};

// Several questions behind one Submit. A step bar on top lists them ("[ ] Language  [ ] Tests  Submit");
// each question is a page with a ChoiceList, the last page recaps the answers with Submit and Cancel.
// Left/Right or Tab switch pages; Enter checks an option and, for pick-one questions, moves on.
// Submit raises Submit with the recap in `text` (one "Header: answers" line per question);
// Cancel or Esc raises Cancel. Meant to stand in for the prompt box while it's up.
class QuestionForm : public Panel {
public:
    using Panel::Panel;

    int addQuestion(std::string_view header, std::string_view question, bool multi);
    // Null if `index` is out of range. Add options and the custom row through it.
    ChoiceList* question(int index);
    const ChoiceList* question(int index) const;
    int count() const { return static_cast<int>(pages.size()); }
    void clear();

    // count() is the submit page.
    int step() const { return current; }
    void setStep(int index);
    std::string recap() const;

    void layout(const Rect& r) override;
    int measure(int width) const override;
    bool focusable() const override { return canFocus; }
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    bool onPaste(const std::string& utf8, UiEvents& out) override;
    bool cursor(int& x, int& y) const override;

private:
    struct Page {
        std::u32string header;
        std::u32string text;
        std::unique_ptr<ChoiceList> choices;
    };

    bool onSubmitPage() const { return current == count(); }
    // Labels in the step bar, and the step under column x (-1 if none).
    std::vector<std::u32string> stepLabels() const;
    int stepAt(int x) const;
    std::u32string answerOf(int index) const;
    // Rows of the question text at the content width.
    int textRows(int index, int width) const;
    void finish(bool submit, UiEvents& out);

    std::vector<Page> pages;
    int current = 0;
    // Submit page: 0 Submit, 1 Cancel.
    int submitRow = 0;
};
