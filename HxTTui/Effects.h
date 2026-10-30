#pragma once
#include "ScreenBuffer.h"

#include <cstdint>

// Something that moves on a panel's background, under its content (see Panel::effect).
// In the order of HxTTuiEffect (HxTTui.h).
enum class Effect {
    None,
    // Single-dot stars that fade in and out.
    Stars,
    // Flakes drifting down, zigzagging a little.
    Snow,
    // Columns of falling green glyphs with a bright head.
    Rain,
    // Soft dots wandering about, glowing and going dark.
    Fireflies,
    // Slow waves of color in the background shade.
    Aurora,
};

namespace Effects {
    constexpr int Count = 6;

    // How long one frame of the effect lasts: it only changes (and needs a redraw) that often.
    int frameMs(Effect effect);

    // Draws the effect as it is at `nowMs` on the blank cells (spaces) of `r`, leaving any other
    // cell alone. `base` is the background's style: its bg is the sky the effect blends into.
    // Cells are picked by their screen position, so panels side by side show one picture; `seed`
    // gives another one.
    void draw(Effect effect, Painter& painter, const Rect& r, const Style& base, int64_t nowMs, uint32_t seed = 0);
}
