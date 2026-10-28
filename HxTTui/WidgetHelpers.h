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

    // Backspace, Delete, Left and Right, one cluster at a time. Ctrl/Alt+Backspace deletes the word before the caret.
    void editAt(std::u32string& content, int& caret, int key, int modifiers = Modifier::None);

    UiEvent widgetEvent(UiEvent::Kind kind, long source);
}
