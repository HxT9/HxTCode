#pragma once
#include "CppUnitTest.h"
#include "Terminal.h"
#include "Utf8.h"

#include <string>

namespace Microsoft::VisualStudio::CppUnitTestFramework {
    template <>
    inline std::wstring ToString<std::u32string>(const std::u32string& s)
    {
        std::string utf8 = Utf8::encode(s);
        return std::wstring(utf8.begin(), utf8.end());
    }
}

inline TerminalEvent keyEvent(int key, int modifiers = Modifier::None)
{
    TerminalEvent e{ TerminalEventType::Key };
    e.key = key;
    e.modifiers = modifiers;
    return e;
}

// Wheel values get the Wheel action, anything else defaults to a press.
inline TerminalEvent mouseEvent(int buttons, int x, int y, MouseAction action = MouseAction::Press)
{
    TerminalEvent e{ TerminalEventType::Mouse };
    e.key = buttons;
    e.x = x;
    e.y = y;
    bool wheel = buttons == MouseButton::WheelUp || buttons == MouseButton::WheelDown;
    e.mouse = wheel ? MouseAction::Wheel : action;
    return e;
}

inline TerminalEvent resizeEvent(int width, int height)
{
    TerminalEvent e{ TerminalEventType::Resize };
    e.width = width;
    e.height = height;
    return e;
}

// Drops trailing spaces so tests can compare screen rows to short strings.
inline std::u32string trimRight(std::u32string s)
{
    while (!s.empty() && s.back() == U' ')
        s.pop_back();
    return s;
}
