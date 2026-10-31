#pragma once
#include <string>
#include <string_view>

namespace Notify {
    enum : int {
        Bell = 1 << 0,
        System = 1 << 1
    };

    // Text that can sit inside an OSC: no control chars (they'd end it early), and `drop` swapped for a space.
    inline std::string oscText(std::string_view text, char drop = '\0')
    {
        std::string clean;
        for (char c : text) {
            auto byte = static_cast<unsigned char>(c);
            if (byte < 0x20 || byte == 0x7F)
                clean += ' ';
            else
                clean += c == drop && drop ? ' ' : c;
        }
        return clean;
    }

    // What to write to the terminal: BEL for the bell; for System, a desktop notification in both forms
    // terminals know (OSC 9 from iTerm2/ConEmu, OSC 777 from urxvt/foot/Ghostty/WezTerm). Terminals that
    // know neither drop them quietly.
    inline std::string sequence(std::string_view title, std::string_view body, int flags)
    {
        std::string out;
        if (flags & Bell)
            out += '\a';
        if (flags & System) {
            std::string message = oscText(title.empty() ? body : std::string(title) + ": " + std::string(body));
            // OSC 9 with a number first is a ConEmu command (9;4 is progress), not a message.
            if (!message.empty() && message[0] >= '0' && message[0] <= '9')
                message.insert(0, "- ");
            out += "\x1b]9;" + message + "\x1b\\";
            out += "\x1b]777;notify;" + oscText(title, ';') + ";" + oscText(body) + "\x1b\\";
        }
        return out;
    }
}
