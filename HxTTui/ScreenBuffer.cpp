#include "ScreenBuffer.h"
#include "Unicode.h"
#include "Utf8.h"

#include <algorithm>
#include <mutex>
#include <unordered_map>

namespace {
    struct LinkTable {
        std::mutex mutex;
        std::unordered_map<std::u32string, uint32_t> ids;
        std::vector<std::string> urls{ std::string() };
    };

    LinkTable& links()
    {
        static LinkTable table;
        return table;
    }
}

uint32_t linkId(std::u32string_view url)
{
    if (url.empty())
        return 0;
    LinkTable& table = links();
    std::lock_guard lock(table.mutex);
    auto [it, added] = table.ids.try_emplace(std::u32string(url), static_cast<uint32_t>(table.urls.size()));
    if (added)
        table.urls.push_back(Utf8::encode(url));
    return it->second;
}

std::string linkUrl(uint32_t id)
{
    LinkTable& table = links();
    std::lock_guard lock(table.mutex);
    return id < table.urls.size() ? table.urls[id] : std::string();
}

Rect Rect::inset(int n) const
{
    return { x + n, y + n, std::max(0, width - 2 * n), std::max(0, height - 2 * n) };
}

Rect Rect::intersect(const Rect& other) const
{
    int left = std::max(x, other.x);
    int top = std::max(y, other.y);
    int right = std::min(x + width, other.x + other.width);
    int bottom = std::min(y + height, other.y + other.height);
    return { left, top, std::max(0, right - left), std::max(0, bottom - top) };
}

void ScreenBuffer::resize(int width, int height)
{
    w = std::max(0, width);
    h = std::max(0, height);
    cells.assign(static_cast<size_t>(w) * h, Cell{});
    clusters.clear();
}

void ScreenBuffer::clear()
{
    std::fill(cells.begin(), cells.end(), Cell{});
    clusters.clear();
}

void ScreenBuffer::fillDefaults(Color fg, Color bg)
{
    for (Cell& cell : cells) {
        if (cell.style.fg == DefaultColor)
            cell.style.fg = fg;
        if (cell.style.bg == DefaultColor)
            cell.style.bg = bg;
    }
}

void ScreenBuffer::splitWide(int x, int y)
{
    Cell& cell = cellAt(x, y);
    if (cell.ch == Cell::WideTail) {
        if (x > 0)
            cellAt(x - 1, y).ch = U' ';
    }
    else if (x + 1 < w && cellAt(x + 1, y).ch == Cell::WideTail) {
        cellAt(x + 1, y).ch = U' ';
    }
}

void ScreenBuffer::set(int x, int y, char32_t ch, const Style& style)
{
    set(x, y, std::u32string_view(&ch, 1), style);
}

void ScreenBuffer::set(int x, int y, std::u32string_view cluster, const Style& style)
{
    if (x < 0 || y < 0 || x >= w || y >= h)
        return;

    int columns = Unicode::clusterWidth(cluster);
    if (columns <= 0)
        return;
    if (columns == 2 && x + 1 >= w) {
        cluster = U" ";
        columns = 1;
    }

    // Split whatever we cover first, then write: splitting after would clobber our own lead.
    splitWide(x, y);
    if (columns == 2)
        splitWide(x + 1, y);

    char32_t ch = cluster[0];
    if (cluster.size() > 1) {
        ch = Cell::ClusterFlag | static_cast<char32_t>(clusters.size());
        clusters.emplace_back(cluster);
    }

    cellAt(x, y) = { ch, style };
    if (columns == 2)
        cellAt(x + 1, y) = { Cell::WideTail, style };
}

std::u32string_view ScreenBuffer::text(int x, int y) const
{
    const Cell& cell = at(x, y);
    if (cell.ch == Cell::WideTail)
        return {};
    if (cell.ch & Cell::ClusterFlag)
        return clusters[cell.ch & ~Cell::ClusterFlag];
    return std::u32string_view(&cell.ch, 1);
}

bool ScreenBuffer::sameCell(int x, int y, const ScreenBuffer& other) const
{
    const Cell& mine = at(x, y);
    const Cell& theirs = other.at(x, y);
    if (!(mine.style == theirs.style))
        return false;
    if (!(mine.ch & Cell::ClusterFlag) && !(theirs.ch & Cell::ClusterFlag))
        return mine.ch == theirs.ch;
    return text(x, y) == other.text(x, y);
}

std::u32string ScreenBuffer::row(int y) const
{
    std::u32string s;
    if (y < 0 || y >= h)
        return s;
    for (int x = 0; x < w; ++x)
        s += text(x, y);
    return s;
}

Painter::Painter(ScreenBuffer& buffer, Rect clip)
    : buffer(buffer), area(clip.intersect({ 0, 0, buffer.width(), buffer.height() }))
{
}

void Painter::put(int x, int y, char32_t ch, const Style& style)
{
    put(x, y, std::u32string_view(&ch, 1), style);
}

void Painter::put(int x, int y, std::u32string_view cluster, const Style& style)
{
    if (!area.contains(x, y))
        return;
    if (Unicode::clusterWidth(cluster) == 2 && !area.contains(x + 1, y))
        cluster = U" ";
    buffer.set(x, y, cluster, style);
}

bool Painter::blank(int x, int y) const
{
    return area.contains(x, y) && buffer.at(x, y).ch == U' ';
}

int Painter::text(int x, int y, std::u32string_view s, const Style& style)
{
    int column = 0;
    for (size_t i = 0; i < s.size();) {
        size_t next = Unicode::nextCluster(s, i);
        std::u32string_view cluster = s.substr(i, next - i);
        i = next;
        int columns = Unicode::clusterWidth(cluster);
        if (columns == 0)
            continue;
        put(x + column, y, cluster, style);
        column += columns;
    }
    return column;
}

void Painter::fill(const Rect& r, char32_t ch, const Style& style)
{
    Rect target = area.intersect(r);
    for (int y = target.y; y < target.y + target.height; ++y)
        for (int x = target.x; x < target.x + target.width; ++x)
            buffer.set(x, y, ch, style);
}

void Painter::box(const Rect& r, const Style& style)
{
    if (r.width < 2 || r.height < 2)
        return;

    int right = r.x + r.width - 1;
    int bottom = r.y + r.height - 1;
    for (int x = r.x + 1; x < right; ++x) {
        put(x, r.y, U'\u2500', style);
        put(x, bottom, U'\u2500', style);
    }
    for (int y = r.y + 1; y < bottom; ++y) {
        put(r.x, y, U'\u2502', style);
        put(right, y, U'\u2502', style);
    }
    put(r.x, r.y, U'\u256D', style);
    put(right, r.y, U'\u256E', style);
    put(r.x, bottom, U'\u2570', style);
    put(right, bottom, U'\u256F', style);
}

namespace {
    void appendColor(std::string& out, int base, Color color)
    {
        out += ';';
        out += std::to_string(base);
        out += ";2;";
        out += std::to_string((color >> 16) & 0xFF);
        out += ';';
        out += std::to_string((color >> 8) & 0xFF);
        out += ';';
        out += std::to_string(color & 0xFF);
    }

    void appendStyle(std::string& out, const Style& style)
    {
        // Always reset first: shorter code, and no attribute leaks from the previous cell.
        out += "\x1b[0";
        if (style.attrs & Attr::Bold)
            out += ";1";
        if (style.attrs & Attr::Dim)
            out += ";2";
        if (style.attrs & Attr::Italic)
            out += ";3";
        if (style.attrs & Attr::Underline)
            out += ";4";
        if (style.attrs & Attr::Reverse)
            out += ";7";
        if (style.attrs & Attr::Strike)
            out += ";9";
        if (style.fg != DefaultColor)
            appendColor(out, 38, style.fg);
        if (style.bg != DefaultColor)
            appendColor(out, 48, style.bg);
        out += 'm';
    }

    // OSC 8: the cells written after it belong to `id`'s link (0 ends the link).
    void appendLink(std::string& out, uint32_t id)
    {
        out += "\x1b]8;;";
        out += linkUrl(id);
        out += "\x1b\\";
    }
}

std::string renderDiff(const ScreenBuffer& front, const ScreenBuffer& back)
{
    std::string out;
    bool full = front.width() != back.width() || front.height() != back.height();
    if (full)
        out += "\x1b[0m\x1b[2J";

    int cursorX = -1;
    int cursorY = -1;
    bool styleKnown = false;
    Style current;
    // Every frame starts and ends outside any link.
    uint32_t link = 0;

    for (int y = 0; y < back.height(); ++y) {
        for (int x = 0; x < back.width(); ++x) {
            const Cell& cell = back.at(x, y);
            // Tails are written by their lead cell.
            if (cell.ch == Cell::WideTail)
                continue;

            bool wideLead = x + 1 < back.width() && back.at(x + 1, y).ch == Cell::WideTail;
            bool changed = full || !back.sameCell(x, y, front) || (wideLead && !back.sameCell(x + 1, y, front));
            if (!changed)
                continue;

            if (x != cursorX || y != cursorY) {
                out += "\x1b[" + std::to_string(y + 1) + ";" + std::to_string(x + 1) + "H";
                cursorX = x;
                cursorY = y;
            }
            if (!styleKnown || !(cell.style == current)) {
                appendStyle(out, cell.style);
                current = cell.style;
                styleKnown = true;
            }
            if (cell.style.link != link) {
                link = cell.style.link;
                appendLink(out, link);
            }

            for (char32_t cp : back.text(x, y))
                Utf8::append(out, cp);
            cursorX += wideLead ? 2 : 1;
        }
    }

    if (link != 0)
        appendLink(out, 0);
    if (styleKnown)
        out += "\x1b[0m";
    return out;
}
