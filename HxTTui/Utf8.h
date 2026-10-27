#pragma once
#include <string>
#include <string_view>

namespace Utf8 {
    // Invalid or truncated sequences decode to U+FFFD.
    inline std::u32string decode(std::string_view s)
    {
        std::u32string out;
        out.reserve(s.size());

        size_t i = 0;
        while (i < s.size()) {
            unsigned char c = static_cast<unsigned char>(s[i]);
            int extra = 0;
            char32_t cp = 0;
            if (c < 0x80)              { cp = c; }
            else if ((c >> 5) == 0x6)  { cp = c & 0x1F; extra = 1; }
            else if ((c >> 4) == 0xE)  { cp = c & 0x0F; extra = 2; }
            else if ((c >> 3) == 0x1E) { cp = c & 0x07; extra = 3; }
            else {
                out += U'\uFFFD';
                ++i;
                continue;
            }

            if (i + extra >= s.size()) {
                out += U'\uFFFD';
                break;
            }

            bool valid = true;
            for (int k = 1; k <= extra; ++k) {
                unsigned char cc = static_cast<unsigned char>(s[i + k]);
                if ((cc >> 6) != 0x2) {
                    valid = false;
                    break;
                }
                cp = (cp << 6) | (cc & 0x3F);
            }

            if (!valid) {
                out += U'\uFFFD';
                ++i;
                continue;
            }

            out += cp;
            i += extra + 1;
        }
        return out;
    }

    inline void append(std::string& out, char32_t cp)
    {
        if (cp < 0x80) {
            out += static_cast<char>(cp);
        }
        else if (cp < 0x800) {
            out += static_cast<char>(0xC0 | (cp >> 6));
            out += static_cast<char>(0x80 | (cp & 0x3F));
        }
        else if (cp < 0x10000) {
            out += static_cast<char>(0xE0 | (cp >> 12));
            out += static_cast<char>(0x80 | ((cp >> 6) & 0x3F));
            out += static_cast<char>(0x80 | (cp & 0x3F));
        }
        else {
            out += static_cast<char>(0xF0 | (cp >> 18));
            out += static_cast<char>(0x80 | ((cp >> 12) & 0x3F));
            out += static_cast<char>(0x80 | ((cp >> 6) & 0x3F));
            out += static_cast<char>(0x80 | (cp & 0x3F));
        }
    }

    inline std::string encode(std::u32string_view s)
    {
        std::string out;
        out.reserve(s.size());
        for (char32_t cp : s)
            append(out, cp);
        return out;
    }
}
