#pragma once
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

// 0xRRGGBB, or DefaultColor for the terminal's own color.
using Color = int32_t;
constexpr Color DefaultColor = -1;

namespace Attr {
    enum : uint8_t {
        None = 0,
        Bold = 1 << 0,
        Underline = 1 << 1,
        Reverse = 1 << 2,
        Italic = 1 << 3,
        Dim = 1 << 4,
        Strike = 1 << 5
    };
}

struct Style {
    Color fg = DefaultColor;
    Color bg = DefaultColor;
    uint8_t attrs = Attr::None;
    // Hyperlink the cell belongs to (see linkId), 0 for none. Terminals that know OSC 8 make it clickable.
    uint32_t link = 0;

    bool operator==(const Style&) const = default;
};

// Process-wide table of hyperlink targets, so a style can carry a link as a small id.
// The same URL always gets the same id. Thread-safe.
uint32_t linkId(std::u32string_view url);
// UTF-8 URL of an id, empty for 0 or an unknown id.
std::string linkUrl(uint32_t id);

struct Cell {
    // Right half of a wide character: the cell to its left holds the character.
    static constexpr char32_t WideTail = 0;
    // Set on `ch` when the cell holds a multi code point cluster: the low bits index the buffer's
    // cluster list. Read the text with ScreenBuffer::text.
    static constexpr char32_t ClusterFlag = 0x80000000u;

    char32_t ch = U' ';
    Style style;

    bool operator==(const Cell&) const = default;
};

struct Rect {
    int x = 0;
    int y = 0;
    int width = 0;
    int height = 0;

    bool empty() const { return width <= 0 || height <= 0; }
    bool contains(int px, int py) const { return px >= x && py >= y && px < x + width && py < y + height; }
    Rect inset(int n) const;
    Rect intersect(const Rect& other) const;

    bool operator==(const Rect&) const = default;
};

class ScreenBuffer {
public:
    void resize(int width, int height);
    void clear();
    // Cells whose colors are still DefaultColor get these (a theme that paints its own background).
    void fillDefaults(Color fg, Color bg);

    int width() const { return w; }
    int height() const { return h; }

    // Out-of-bounds and zero-width writes are ignored. A wide char takes this cell and the next one;
    // one that doesn't fit before the right edge becomes a space.
    void set(int x, int y, char32_t ch, const Style& style);
    // Same for one cluster (see Unicode::nextCluster).
    void set(int x, int y, std::u32string_view cluster, const Style& style);
    const Cell& at(int x, int y) const { return cells[static_cast<size_t>(y) * w + x]; }
    // The cell's text: one code point, or a whole cluster. Empty for a wide tail.
    std::u32string_view text(int x, int y) const;
    // Same text and style, whichever cluster slot holds the text.
    bool sameCell(int x, int y, const ScreenBuffer& other) const;

    // The visible row as plain text (wide tails skipped), handy for tests and debugging.
    std::u32string row(int y) const;

private:
    Cell& cellAt(int x, int y) { return cells[static_cast<size_t>(y) * w + x]; }
    // Turns the other half of a wide char covering (x, y) into a space, before (x, y) is overwritten.
    void splitWide(int x, int y);

    int w = 0;
    int h = 0;
    std::vector<Cell> cells;
    // Text of multi code point cells. Only grows until the next clear or resize.
    std::vector<std::u32string> clusters;
};

// Draws into a buffer, clipped to a rectangle. Coordinates are absolute.
class Painter {
public:
    Painter(ScreenBuffer& buffer, Rect clip);

    Rect clip() const { return area; }
    Painter clipped(const Rect& r) const { return Painter(buffer, area.intersect(r)); }

    // A wide char cut by the clip edge is drawn as a space.
    void put(int x, int y, char32_t ch, const Style& style);
    void put(int x, int y, std::u32string_view cluster, const Style& style);
    // True when (x, y) is inside the clip and holds a space.
    bool blank(int x, int y) const;
    // Returns the number of columns the text takes (clipped ones included).
    int text(int x, int y, std::u32string_view s, const Style& style);
    void fill(const Rect& r, char32_t ch, const Style& style);
    void box(const Rect& r, const Style& style);

private:
    ScreenBuffer& buffer;
    Rect area;
};

// VT output that turns `front` (what's on screen) into `back`. A size mismatch redraws everything.
std::string renderDiff(const ScreenBuffer& front, const ScreenBuffer& back);
