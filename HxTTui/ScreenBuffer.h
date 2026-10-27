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
        Reverse = 1 << 2
    };
}

struct Style {
    Color fg = DefaultColor;
    Color bg = DefaultColor;
    uint8_t attrs = Attr::None;

    bool operator==(const Style&) const = default;
};

struct Cell {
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

    int width() const { return w; }
    int height() const { return h; }

    // Out-of-bounds writes are ignored.
    void set(int x, int y, char32_t ch, const Style& style);
    const Cell& at(int x, int y) const { return cells[static_cast<size_t>(y) * w + x]; }

    // The visible row as plain text, handy for tests and debugging.
    std::u32string row(int y) const;

private:
    int w = 0;
    int h = 0;
    std::vector<Cell> cells;
};

// Draws into a buffer, clipped to a rectangle. Coordinates are absolute.
class Painter {
public:
    Painter(ScreenBuffer& buffer, Rect clip);

    Rect clip() const { return area; }
    Painter clipped(const Rect& r) const { return Painter(buffer, area.intersect(r)); }

    void put(int x, int y, char32_t ch, const Style& style);
    // Returns the number of columns written (clipped ones included).
    int text(int x, int y, std::u32string_view s, const Style& style);
    void fill(const Rect& r, char32_t ch, const Style& style);
    void box(const Rect& r, const Style& style);

private:
    ScreenBuffer& buffer;
    Rect area;
};

// VT output that turns `front` (what's on screen) into `back`. A size mismatch redraws everything.
std::string renderDiff(const ScreenBuffer& front, const ScreenBuffer& back);
