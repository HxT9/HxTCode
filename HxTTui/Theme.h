#pragma once
#include "ScreenBuffer.h"

#include <array>
#include <iterator>

// The colors widgets draw with. A style sets them all (Theme::set), reset brings the defaults back.
// One set for the whole process, used from the UI thread.
namespace Theme {
    // What cells left at DefaultColor get when a frame is done (DefaultColor: the terminal's own).
    inline Color Text = DefaultColor;
    inline Color Background = DefaultColor;

    inline Color BorderFocused = 0x40A9FF;
    inline Color Border = 0x585858;
    inline Color Selection = 0x264F78;
    inline Color Spinner = 0x40A9FF;
    inline Color Mark = 0x40A9FF;
    inline Color Placeholder = 0x808080;
    inline Color Track = 0x585858;
    inline Color Thumb = 0x40A9FF;
    inline Color Inactive = 0x3A3A3A;
    inline Color DiffGutter = 0x6C6C6C;
    inline Color Warning = 0xFFD866;

    // Code blocks (see Highlight.h).
    inline Color CodeText = 0xD4D4D4;
    inline Color Keyword = 0xD47CFF;
    inline Color String = 0xCE9178;
    inline Color Comment = 0x6A9955;
    inline Color Number = 0xB5CEA8;
    inline Color Function = 0xDCDCAA;
    inline Color Variable = 0x9CDCFE;
    inline Color DiffAdded = 0x6FE08A;
    inline Color DiffRemoved = 0xFF8787;
    inline Color DiffHunk = 0x5FD7D7;

    // Markdown (see Markdown.h).
    inline Color Heading = 0x40A9FF;
    inline Color Code = 0x5ED0FF;
    inline Color Quote = 0x8A8A8A;
    inline Color Rule = 0x6C6C6C;
    inline Color Link = 0x58B8FF;
    inline Color Done = 0x6FE08A;

    // In the order of HxTTuiThemeColor (HxTTui.h).
    inline Color* const Slots[] = {
        &Text, &Background, &BorderFocused, &Border, &Selection, &Spinner, &Mark, &Placeholder, &Track, &Thumb,
        &Inactive, &DiffGutter, &Warning, &CodeText, &Keyword, &String, &Comment, &Number, &Function, &Variable,
        &DiffAdded, &DiffRemoved, &DiffHunk, &Heading, &Code, &Quote, &Rule, &Link, &Done,
    };
    constexpr int Count = static_cast<int>(std::size(Slots));

    namespace Detail {
        // The colors as the program started, taken before anything changes them.
        inline const auto Defaults = [] {
            std::array<Color, std::size(Slots)> colors{};
            for (int i = 0; i < Count; ++i)
                colors[i] = *Slots[i];
            return colors;
        }();
    }

    // False for a role past the end.
    inline bool set(int role, Color color)
    {
        if (role < 0 || role >= Count)
            return false;
        *Slots[role] = color;
        return true;
    }

    inline void reset()
    {
        for (int i = 0; i < Count; ++i)
            *Slots[i] = Detail::Defaults[i];
    }
}
