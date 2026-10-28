#pragma once
#include "Terminal.h"

#include <deque>
#include <string>
#include <string_view>

// Turns raw terminal input bytes (UTF-8, xterm/VT escape sequences, SGR mouse reports, bracketed
// paste) into events.
// Platform-independent: used by the Posix backend, testable everywhere.
class InputParser {
public:
    // Appends every complete event to `out`. Incomplete sequences are kept for the next feed.
    void feed(std::string_view bytes, std::deque<TerminalEvent>& out);

    // True while an incomplete sequence (e.g. a lone ESC) waits for the escape timeout.
    // A paste in progress doesn't count: it only ends with its end marker.
    bool pending() const { return !buffer.empty() && !pasting; }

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
    // Inside ESC[200~ ... ESC[201~: collects text up to the end marker.
    size_t parsePaste(std::deque<TerminalEvent>& out);

    std::string buffer;
    int heldButtons = 0;
    bool pasting = false;
    std::string pasteText;
};

// For terminals without paste markers (the Windows console): a burst of typed chars read in one go that
// holds a newline before its last char is a paste, so it becomes one Paste event. Looks at events[from..].
void groupPastes(std::deque<TerminalEvent>& events, size_t from = 0);
