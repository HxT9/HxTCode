#pragma once
#include "Terminal.h"

#include <deque>
#include <string>
#include <string_view>

// Turns raw terminal input bytes (UTF-8, xterm/VT escape sequences, SGR mouse reports) into events.
// Platform-independent: used by the Posix backend, testable everywhere.
class InputParser {
public:
    // Appends every complete event to `out`. Incomplete sequences are kept for the next feed.
    void feed(std::string_view bytes, std::deque<TerminalEvent>& out);

    // True while an incomplete sequence (e.g. a lone ESC) is buffered.
    bool pending() const { return !buffer.empty(); }

    // No more bytes came within the escape timeout: whatever is buffered is taken literally
    // (a lone ESC becomes the Esc key).
    void flush(std::deque<TerminalEvent>& out);

private:
    // Parses one event at the start of the buffer. Returns the bytes consumed, 0 if incomplete.
    size_t parseOne(std::deque<TerminalEvent>& out, bool final);
    size_t parseCsi(std::deque<TerminalEvent>& out, bool final);
    size_t parseSs3(std::deque<TerminalEvent>& out, bool final);
    void parseMouse(std::string_view params, char finalByte, std::deque<TerminalEvent>& out);
    // A plain character at `offset`; `alt` when it came after an ESC.
    size_t parseChar(size_t offset, bool alt, std::deque<TerminalEvent>& out, bool final);

    std::string buffer;
    int heldButtons = 0;
};
