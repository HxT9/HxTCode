#include "Clipboard.h"

#include <cstdint>

std::string osc52(std::string_view utf8)
{
    static constexpr char alphabet[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

    std::string out = "\x1b]52;c;";
    out.reserve(out.size() + (utf8.size() + 2) / 3 * 4 + 1);
    for (size_t i = 0; i < utf8.size(); i += 3) {
        size_t left = utf8.size() - i;
        uint32_t chunk = static_cast<uint8_t>(utf8[i]) << 16;
        if (left > 1)
            chunk |= static_cast<uint8_t>(utf8[i + 1]) << 8;
        if (left > 2)
            chunk |= static_cast<uint8_t>(utf8[i + 2]);

        out += alphabet[(chunk >> 18) & 0x3F];
        out += alphabet[(chunk >> 12) & 0x3F];
        out += left > 1 ? alphabet[(chunk >> 6) & 0x3F] : '=';
        out += left > 2 ? alphabet[chunk & 0x3F] : '=';
    }
    out += '\x07';
    return out;
}
