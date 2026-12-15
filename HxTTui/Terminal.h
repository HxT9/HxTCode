#pragma once
#include <string>

struct TerminalSize {
    int width;
    int height;
};

enum class TerminalEventType {
    Key,
    Mouse,
    Resize,
    Quit,
    // readEvent's timeout ran out with no input.
    Tick,
    // Pasted text, newlines as \n, in `text`.
    Paste,
    // The terminal window got (`key` 1) or lost (`key` 0) the focus.
    Focus
};

// Non-character keys live above the Unicode range so they never clash with a code point.
namespace Key {
    enum : int {
        Up = 0x110000,
        Down,
        Left,
        Right,
        Home,
        End,
        PageUp,
        PageDown,
        Insert,
        Delete,
        F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12
    };
}

// For Mouse events `key` holds: Press/Release the button(s) that changed, Drag the held buttons,
// Wheel a wheel value.
namespace MouseButton {
    enum : int {
        None = 0,
        Left = 1 << 0,
        Right = 1 << 1,
        Middle = 1 << 2,
        WheelUp = 1 << 8,
        WheelDown = 1 << 9
    };
}

enum class MouseAction {
    Press,
    Release,
    // Moved with a button held.
    Drag,
    Wheel
};

namespace Modifier {
    enum : int {
        None = 0,
        Shift = 1 << 0,
        Alt = 1 << 1,
        Ctrl = 1 << 2
    };
}

struct TerminalEvent {
    TerminalEventType type;
    // Key: Unicode code point or a Key:: value. Mouse: MouseButton:: value.
    int key = 0;
    int modifiers = 0;
    MouseAction mouse = MouseAction::Press;
    int x = 0;
    int y = 0;
    int width = 0;
    int height = 0;
    // Paste: UTF-8 text.
    std::string text{};
};

class Terminal {
public:
    virtual ~Terminal() = default;

    virtual bool initialize() = 0;
    virtual void shutdown() = 0;

    virtual TerminalSize getSize() = 0;

    // Blocks until an event is available, or yields a Tick once `timeoutMs` passes (negative: no timeout).
    // Returns false after interrupt(), or on error (then failed() turns true).
    virtual bool readEvent(TerminalEvent& event, int timeoutMs = -1) = 0;

    // An event is already read and waiting: readEvent returns it at once (the rest of a burst of keys).
    virtual bool hasPending() { return false; }

    // Thread-safe: wakes a blocked readEvent, which then returns false.
    virtual void interrupt() = 0;

    virtual void writeOutput(const std::string& text) = 0;

    // Puts UTF-8 text on the system clipboard.
    virtual void setClipboard(const std::string& utf8) = 0;
    // The clipboard's text as UTF-8 with '\n' line breaks, empty when there is none or it can't be read.
    virtual std::string getClipboard() { return {}; }

    // Draws the user's eye to the window from elsewhere (Windows: flashes it in the taskbar until it's
    // focused). Nothing where there's no way to.
    virtual void flash() {}

    // Shows a desktop notification itself (Windows: a tray balloon). False where it can't: then the
    // terminal's own notification codes are sent instead (Linux terminals show those).
    virtual bool popup(const std::string& title, const std::string& body) { return false; }

    // True once readEvent failed for good (the console is gone), as opposed to waking up after interrupt().
    bool failed() const { return broken; }

protected:
    // For readEvent's error paths: `return fail();`.
    bool fail()
    {
        broken = true;
        return false;
    }

private:
    bool broken = false;
};