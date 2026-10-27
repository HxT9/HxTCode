#include "InputParser.h"

#include <cstdlib>
#include <vector>

namespace {
    constexpr char Esc = '\x1b';

    TerminalEvent key(int code, int modifiers = Modifier::None)
    {
        TerminalEvent e{ TerminalEventType::Key };
        e.key = code;
        e.modifiers = modifiers;
        return e;
    }

    std::vector<int> splitParams(std::string_view params)
    {
        std::vector<int> values;
        size_t start = 0;
        while (start <= params.size()) {
            size_t end = params.find(';', start);
            if (end == std::string_view::npos)
                end = params.size();
            values.push_back(std::atoi(std::string(params.substr(start, end - start)).c_str()));
            start = end + 1;
        }
        return values;
    }

    // xterm encodes modifiers as 1 + (shift | alt << 1 | ctrl << 2): the same bits as Modifier.
    int modifiersFromParam(const std::vector<int>& params, size_t index)
    {
        if (index >= params.size() || params[index] <= 1)
            return Modifier::None;
        return (params[index] - 1) & (Modifier::Shift | Modifier::Alt | Modifier::Ctrl);
    }

    int letterKey(char c)
    {
        switch (c) {
        case 'A': return Key::Up;
        case 'B': return Key::Down;
        case 'C': return Key::Right;
        case 'D': return Key::Left;
        case 'H': return Key::Home;
        case 'F': return Key::End;
        case 'P': return Key::F1;
        case 'Q': return Key::F2;
        case 'R': return Key::F3;
        case 'S': return Key::F4;
        }
        return 0;
    }

    int tildeKey(int code)
    {
        switch (code) {
        case 1: case 7: return Key::Home;
        case 2:         return Key::Insert;
        case 3:         return Key::Delete;
        case 4: case 8: return Key::End;
        case 5:         return Key::PageUp;
        case 6:         return Key::PageDown;
        case 11: return Key::F1;
        case 12: return Key::F2;
        case 13: return Key::F3;
        case 14: return Key::F4;
        case 15: return Key::F5;
        case 17: return Key::F6;
        case 18: return Key::F7;
        case 19: return Key::F8;
        case 20: return Key::F9;
        case 21: return Key::F10;
        case 23: return Key::F11;
        case 24: return Key::F12;
        }
        return 0;
    }

    size_t utf8Length(unsigned char lead)
    {
        if (lead < 0x80) return 1;
        if ((lead >> 5) == 0x6) return 2;
        if ((lead >> 4) == 0xE) return 3;
        if ((lead >> 3) == 0x1E) return 4;
        return 1;  // invalid lead: taken as one byte
    }
}

void InputParser::feed(std::string_view bytes, std::deque<TerminalEvent>& out)
{
    buffer.append(bytes);
    while (!buffer.empty()) {
        size_t used = parseOne(out, false);
        if (used == 0)
            break;
        buffer.erase(0, used);
    }
}

void InputParser::flush(std::deque<TerminalEvent>& out)
{
    while (!buffer.empty()) {
        size_t used = parseOne(out, true);
        buffer.erase(0, used == 0 ? 1 : used);
    }
}

size_t InputParser::parseOne(std::deque<TerminalEvent>& out, bool final)
{
    if (buffer[0] != Esc)
        return parseChar(0, false, out, final);

    if (buffer.size() == 1) {
        if (!final)
            return 0;
        out.push_back(key(0x1B));
        return 1;
    }

    switch (buffer[1]) {
    case '[':
        return parseCsi(out, final);
    case 'O':
        return parseSs3(out, final);
    case Esc:
        // ESC ESC: the first one is a plain Esc.
        out.push_back(key(0x1B));
        return 1;
    default:
        return parseChar(1, true, out, final);
    }
}

size_t InputParser::parseCsi(std::deque<TerminalEvent>& out, bool final)
{
    size_t end = 2;
    while (end < buffer.size() && !(buffer[end] >= 0x40 && buffer[end] <= 0x7E))
        ++end;

    if (end >= buffer.size()) {
        if (!final)
            return 0;
        // Never completed: Alt+[ is the most likely reading.
        out.push_back(key('[', Modifier::Alt));
        return 2;
    }

    char finalByte = buffer[end];
    std::string_view params = std::string_view(buffer).substr(2, end - 2);
    size_t used = end + 1;

    if (!params.empty() && params[0] == '<') {
        if (finalByte == 'M' || finalByte == 'm')
            parseMouse(params.substr(1), finalByte, out);
        return used;
    }

    std::vector<int> values = splitParams(params);

    if (finalByte == '~') {
        if (int code = tildeKey(values.empty() ? 0 : values[0]))
            out.push_back(key(code, modifiersFromParam(values, 1)));
        // Anything else (bracketed paste markers, unknown keys) is dropped.
        return used;
    }

    if (finalByte == 'Z') {
        out.push_back(key('\t', Modifier::Shift));
        return used;
    }

    if (int code = letterKey(finalByte))
        out.push_back(key(code, modifiersFromParam(values, 1)));
    return used;
}

size_t InputParser::parseSs3(std::deque<TerminalEvent>& out, bool final)
{
    if (buffer.size() < 3) {
        if (!final)
            return 0;
        out.push_back(key('O', Modifier::Alt));
        return 2;
    }

    if (int code = letterKey(buffer[2]))
        out.push_back(key(code));
    return 3;
}

void InputParser::parseMouse(std::string_view params, char finalByte, std::deque<TerminalEvent>& out)
{
    std::vector<int> values = splitParams(params);
    if (values.size() < 3)
        return;

    int code = values[0];
    TerminalEvent e{ TerminalEventType::Mouse };
    e.x = values[1] - 1;
    e.y = values[2] - 1;
    if (code & 4)
        e.modifiers |= Modifier::Shift;
    if (code & 8)
        e.modifiers |= Modifier::Alt;
    if (code & 16)
        e.modifiers |= Modifier::Ctrl;

    int button = code & 3;
    bool motion = code & 32;

    if (code & 64) {
        // 64 up, 65 down; 66/67 are horizontal wheels, ignored like on Windows.
        if (button > 1)
            return;
        e.mouse = MouseAction::Wheel;
        e.key = button == 0 ? MouseButton::WheelUp : MouseButton::WheelDown;
        out.push_back(e);
        return;
    }

    int bit = button == 0 ? MouseButton::Left : button == 1 ? MouseButton::Middle : button == 2 ? MouseButton::Right : 0;

    if (motion) {
        if (heldButtons == MouseButton::None)
            return;  // hover
        e.mouse = MouseAction::Drag;
        e.key = heldButtons;
    }
    else if (finalByte == 'M') {
        if (bit == 0)
            return;
        heldButtons |= bit;
        e.mouse = MouseAction::Press;
        e.key = bit;
    }
    else {
        e.mouse = MouseAction::Release;
        e.key = bit ? bit : heldButtons;
        heldButtons &= ~e.key;
    }
    out.push_back(e);
}

size_t InputParser::parseChar(size_t offset, bool alt, std::deque<TerminalEvent>& out, bool final)
{
    unsigned char lead = static_cast<unsigned char>(buffer[offset]);
    int modifiers = alt ? Modifier::Alt : Modifier::None;

    size_t length = utf8Length(lead);
    if (offset + length > buffer.size()) {
        if (!final)
            return 0;
        out.push_back(key(0xFFFD, modifiers));
        return buffer.size();
    }

    int code;
    if (length == 1) {
        code = lead;
    }
    else {
        code = lead & (0xFF >> (length + 1));
        for (size_t i = 1; i < length; ++i)
            code = (code << 6) | (static_cast<unsigned char>(buffer[offset + i]) & 0x3F);
    }

    // Map control bytes the way the Windows backend reports them.
    switch (code) {
    case 0x7F:
        code = '\b';
        break;
    case 0x00:
        code = ' ';
        modifiers |= Modifier::Ctrl;
        break;
    case '\r':
    case '\t':
    case '\b':
    case 0x1B:
        break;
    default:
        if (code < 0x20)
            modifiers |= Modifier::Ctrl;
        break;
    }

    out.push_back(key(code, modifiers));
    return offset + length;
}
