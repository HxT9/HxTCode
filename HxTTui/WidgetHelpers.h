#pragma once
#include "Widgets.h"

// Shared by the widget sources; not part of the library's interface.
namespace WidgetHelpers {
    // Tabs become spaces and carriage returns go away, so text can be measured by width.
    std::u32string sanitize(std::string_view utf8, bool singleLine = false);

    // The widget's own style fills in whatever the char's style leaves at default.
    Style layered(Style s, const Style& base);

    // A key that types a char (no Ctrl/Alt shortcut, no control char).
    bool isPrintable(const TerminalEvent& event);

    // Type-to-filter lists. `text` contains `needle`, ignoring the case of ASCII letters.
    bool containsFolded(std::u32string_view text, std::u32string_view needle);
    // Typing adds to the filter, Backspace takes from it; a space can't start one. False when the key isn't for it.
    bool editFilter(std::u32string& filter, const TerminalEvent& event);
    // The "Filter: ..." line on top of a filtered list, and where its cursor goes.
    void drawFilterLine(Painter& painter, int x, int y, const std::u32string& filter, const Style& style);
    int filterLineWidth(const std::u32string& filter);
    // In place of the rows when nothing matches.
    void drawNoMatches(Painter& painter, int x, int y, const Style& style);

    // Selections run between the caret and `anchor`; anchor -1 means none.
    // Moves the caret, keeping (`extend`) or dropping the selection.
    void moveCaret(int& caret, int& anchor, int to, bool extend);
    // Removes the selected text; false when nothing was selected.
    bool eraseSelection(std::u32string& content, int& caret, int& anchor);
    // Typing and pasting: the text replaces the selection.
    void insertText(std::u32string& content, int& caret, int& anchor, std::u32string_view text);

    // Backspace, Delete, Left and Right, one cluster at a time. Ctrl/Alt makes them go by word,
    // Shift makes Left/Right select. Backspace and Delete remove the selection when there is one.
    void editAt(std::u32string& content, int& caret, int& anchor, int key, int modifiers);

    // Paints content[from, to) of a row starting at rowStart (drawn at x) with the selection color.
    void drawSelected(Painter& painter, int x, int y, const std::u32string& content, size_t rowStart, size_t from, size_t to, Style style);

    // The text between the caret and the selection anchor (empty when anchor is -1).
    std::string selectedText(const std::u32string& content, int caret, int anchor);

    UiEvent widgetEvent(UiEvent::Kind kind, long source);
}
