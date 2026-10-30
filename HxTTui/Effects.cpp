#include "Effects.h"
#include "Theme.h"

#include <algorithm>
#include <cmath>
#include <iterator>

// Every effect is a function of the cell's screen position and the time: nothing is kept between
// frames, and a cell looks the same whichever panel draws it.
namespace {
    uint32_t mixBits(uint32_t h)
    {
        h ^= h >> 16;
        h *= 0x7FEB352Du;
        h ^= h >> 15;
        h *= 0x846CA68Bu;
        h ^= h >> 16;
        return h;
    }

    uint32_t cellHash(int x, int y, uint32_t salt)
    {
        return mixBits(static_cast<uint32_t>(x) * 0x9E3779B1u ^ mixBits(static_cast<uint32_t>(y) + salt * 0x85EBCA77u));
    }

    Color blend(Color from, Color to, int amount256)
    {
        auto channel = [&](int shift) {
            int a = (from >> shift) & 0xFF, b = (to >> shift) & 0xFF;
            return (a + (b - a) * amount256 / 256) << shift;
        };
        return channel(16) | channel(8) | channel(0);
    }

    // 0..256..0 over `period`, starting at `t` = 0.
    int triangle(int64_t t, int64_t period)
    {
        int64_t phase = ((t % period) + period) % period;
        return static_cast<int>(512 * std::min(phase, period - phase) / period);
    }

    // (a - b) mod n, never negative.
    int64_t wrap(int64_t a, int64_t b, int64_t n)
    {
        return ((a - b) % n + n) % n;
    }

    struct Sky {
        Painter& painter;
        const Rect& r;
        Style base;
        Color color;
        int64_t nowMs;
        uint32_t seed;

        uint32_t hash(int x, int y, uint32_t salt) const { return cellHash(x, y, salt + seed * 0x632BE5ABu); }

        // A glyph in `light` (0..256 of the way from the sky to `color`), on a blank cell only.
        void glyph(int x, int y, char32_t ch, Color fg, int light) const
        {
            if (!painter.blank(x, y))
                return;
            Style style = base;
            style.fg = blend(color, fg, std::clamp(light, 0, 256));
            painter.put(x, y, ch, style);
        }

        template <class F>
        void eachCell(F f) const
        {
            Rect clip = r.intersect(painter.clip());
            for (int y = clip.y; y < clip.y + clip.height; ++y)
                for (int x = clip.x; x < clip.x + clip.width; ++x)
                    f(x, y);
        }
    };

    // Braille cells with one dot: ⠁ ⠂ ⠄ ⡀ ⠈ ⠐ ⠠ ⢀
    constexpr char32_t StarGlyphs[] = { 0x2801, 0x2802, 0x2804, 0x2840, 0x2808, 0x2810, 0x2820, 0x2880 };
    constexpr Color StarLight = 0xB0B0B0;

    void stars(const Sky& sky)
    {
        // Each cell has its own slow cycle: in one part of it a star (picked anew every cycle) fades
        // in and out, the rest of the time the cell is dark.
        sky.eachCell([&](int x, int y) {
            uint32_t h = sky.hash(x, y, 0);
            int64_t period = 2500 + h % 3500;
            int64_t t = sky.nowMs + (h >> 12) % period;
            uint32_t cycle = static_cast<uint32_t>(t / period);
            uint32_t pick = sky.hash(x, y, cycle + 1);
            if (pick % 100 >= 12)
                return;
            int64_t phase = t % period;
            int64_t shown = period / 2;
            if (phase >= shown)
                return;
            // Up, then down: 0..256..0 over the shown part.
            int light = static_cast<int>(512 * std::min(phase, shown - phase) / shown);
            if (light < 48)
                return;
            sky.glyph(x, y, StarGlyphs[(pick >> 8) % 8], StarLight, light);
        });
    }

    constexpr Color SnowWhite = 0xE8EEF4;

    void snow(const Sky& sky, int64_t frame)
    {
        // Some columns carry flakes, one every `gap` rows, all falling at the column's speed. A flake
        // steps one column right and back every two rows, so a cell may hold its own column's flake
        // or the one from the column on its left.
        sky.eachCell([&](int x, int y) {
            for (int lane : { x, x - 1 }) {
                uint32_t h = sky.hash(lane, 0, 11);
                if (h % 100 >= 40)
                    continue;
                int64_t gap = 5 + h % 9;
                int64_t fallen = frame / (2 + (h >> 8) % 3) + (h >> 16) % gap;
                if (wrap(fallen, y, gap) != 0)
                    continue;
                int sway = static_cast<int>(((y + (h >> 20)) / 2) % 2);
                if (lane + sway != x)
                    continue;
                bool big = (h >> 24) % 4 == 0;
                sky.glyph(x, y, big ? U'*' : U'.', SnowWhite, big ? 230 : 190);
                return;
            }
        });
    }

    constexpr Color RainHead = 0xD7FFD7;
    constexpr Color RainGreen = 0x00D75F;
    constexpr char32_t RainGlyphs[] = U"0123456789ABCDEFXZ:=+*<>|";

    void rain(const Sky& sky, int64_t frame)
    {
        // Some columns have a drop: a bright head and a fading tail, falling and coming back from the top.
        sky.eachCell([&](int x, int y) {
            uint32_t h = sky.hash(x, 0, 21);
            if (h % 100 >= 45)
                return;
            int64_t length = 10 + h % 16;
            int64_t tail = 3 + (h >> 8) % 6;
            int64_t head = frame / (1 + (h >> 12) % 3) + (h >> 16) % length;
            int64_t behind = wrap(head, y, length);
            if (behind >= tail)
                return;
            // The glyphs change now and then, each cell on its own.
            uint32_t pick = sky.hash(x, y, 40 + static_cast<uint32_t>(frame / 5));
            char32_t ch = RainGlyphs[pick % (std::size(RainGlyphs) - 1)];
            if (behind == 0)
                sky.glyph(x, y, ch, RainHead, 240);
            else
                sky.glyph(x, y, ch, RainGreen, static_cast<int>(220 * (tail - behind) / tail));
        });
    }

    constexpr Color FireflyGlow = 0xD7FF5F;
    constexpr int FlyAreaWidth = 8;
    constexpr int FlyAreaHeight = 3;

    void fireflies(const Sky& sky)
    {
        // The screen is cut in areas; some have a firefly drifting back and forth inside it, glowing
        // and going dark on its own rhythm.
        sky.eachCell([&](int x, int y) {
            int ax = x / FlyAreaWidth, ay = y / FlyAreaHeight;
            uint32_t h = sky.hash(ax, ay, 51);
            if (h % 100 >= 70)
                return;
            int64_t t = sky.nowMs + (h >> 8) % 10000;
            int fx = ax * FlyAreaWidth + triangle(t, 7000 + (h >> 4) % 5000) * (FlyAreaWidth - 1) / 256;
            int fy = ay * FlyAreaHeight + triangle(t, 9000 + (h >> 12) % 6000) * (FlyAreaHeight - 1) / 256;
            if (fx != x || fy != y)
                return;
            int glow = triangle(t, 1600 + (h >> 20) % 2400);
            if (glow < 40)
                return;
            sky.glyph(x, y, glow > 160 ? U'\x2022' : U'\x00B7', FireflyGlow, glow);
        });
    }

    constexpr Color AuroraGreen = 0x2BD9A0;
    constexpr Color AuroraViolet = 0x8A5CF6;

    void aurora(const Sky& sky)
    {
        // Two slow waves across the screen tint the background; its hue shifts from green to violet.
        double t = static_cast<double>(sky.nowMs);
        double phase = sky.seed * 1.7;
        sky.eachCell([&](int x, int y) {
            if (!sky.painter.blank(x, y))
                return;
            double wave = std::sin(x * 0.18 + t * 0.0011 + phase) + std::sin(x * 0.07 - t * 0.0007 + y * 0.5 + phase);
            if (wave <= 0)
                return;
            double hue = (std::sin(x * 0.03 + t * 0.0003 + phase) + 1) / 2;
            Color tint = blend(AuroraGreen, AuroraViolet, static_cast<int>(hue * 256));
            Style style = sky.base;
            style.bg = blend(sky.color, tint, static_cast<int>(wave * 36));
            sky.painter.put(x, y, U' ', style);
        });
    }
}

int Effects::frameMs(Effect effect)
{
    switch (effect) {
    case Effect::Snow: return 150;
    case Effect::Rain: return 90;
    case Effect::Aurora: return 150;
    default: return 100;
    }
}

void Effects::draw(Effect effect, Painter& painter, const Rect& r, const Style& base, int64_t nowMs, uint32_t seed)
{
    if (effect == Effect::None)
        return;
    // A sky the terminal paints is taken as black.
    Color color = base.bg != DefaultColor ? base.bg : Theme::Background != DefaultColor ? Theme::Background : 0x000000;
    Sky sky{ painter, r, base, color, nowMs, seed };
    int64_t frame = nowMs / frameMs(effect);
    switch (effect) {
    case Effect::Stars: stars(sky); break;
    case Effect::Snow: snow(sky, frame); break;
    case Effect::Rain: rain(sky, frame); break;
    case Effect::Fireflies: fireflies(sky); break;
    case Effect::Aurora: aurora(sky); break;
    default: break;
    }
}
