#include "TestHelpers.h"
#include "Effects.h"
#include "Theme.h"
#include "Ui.h"

#include <functional>

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    constexpr Effect Animated[] = { Effect::Stars, Effect::Snow, Effect::Rain, Effect::Fireflies, Effect::Aurora };
    constexpr Color Sky = 0x202020;
    constexpr int64_t Start = 5000;

    const wchar_t* name(Effect effect)
    {
        switch (effect) {
        case Effect::Stars: return L"stars";
        case Effect::Snow: return L"snow";
        case Effect::Rain: return L"rain";
        case Effect::Fireflies: return L"fireflies";
        case Effect::Aurora: return L"aurora";
        default: return L"none";
        }
    }

    // A blank sky of `width` x `height`, with the effect drawn on `r` as it is at `nowMs`.
    ScreenBuffer sky(Effect effect, int width, int height, Rect r, int64_t nowMs, uint32_t seed = 0,
        const std::function<void(ScreenBuffer&)>& before = {})
    {
        ScreenBuffer buffer;
        buffer.resize(width, height);
        Style base{ DefaultColor, Sky };
        Painter painter(buffer, { 0, 0, width, height });
        painter.fill(r, U' ', base);
        if (before)
            before(buffer);
        Effects::draw(effect, painter, r, base, nowMs, seed);
        return buffer;
    }

    bool same(const ScreenBuffer& a, const ScreenBuffer& b)
    {
        for (int y = 0; y < a.height(); ++y)
            for (int x = 0; x < a.width(); ++x)
                if (!(a.at(x, y) == b.at(x, y)))
                    return false;
        return true;
    }

    // Cells the effect changed from the plain sky.
    int touched(const ScreenBuffer& b, Rect r)
    {
        int count = 0;
        for (int y = r.y; y < r.y + r.height; ++y)
            for (int x = r.x; x < r.x + r.width; ++x)
                if (b.at(x, y).ch != U' ' || b.at(x, y).style.bg != Sky)
                    ++count;
        return count;
    }
}

// Background effects: drawn on blank cells only, inside their rect, and moving from frame to frame.
TEST_CLASS(EffectTests)
{
public:
    TEST_METHOD(NoneDrawsNothing)
    {
        Rect r{ 0, 0, 40, 5 };
        Assert::AreEqual(0, touched(sky(Effect::None, 40, 5, r, Start), r));
    }

    TEST_METHOD(EachOneShowsSomethingButLeavesSkyToo)
    {
        Rect r{ 0, 0, 80, 8 };
        for (Effect effect : Animated) {
            int most = 0;
            for (int64_t t = Start; t < Start + 3000; t += 250)
                most = std::max(most, touched(sky(effect, 80, 8, r, t), r));
            Assert::IsTrue(most > 0, name(effect));
            Assert::IsTrue(most < 80 * 8 * 3 / 4, name(effect));
        }
    }

    TEST_METHOD(EachOneAnimatesOverFrames)
    {
        Rect r{ 0, 0, 80, 6 };
        for (Effect effect : Animated) {
            ScreenBuffer first = sky(effect, 80, 6, r, Start);
            bool changed = false;
            for (int frames = 1; frames <= 20 && !changed; ++frames)
                changed = !same(first, sky(effect, 80, 6, r, Start + frames * Effects::frameMs(effect)));
            Assert::IsTrue(changed, name(effect));
        }
    }

    TEST_METHOD(EachOneIsTheSameForTheSameSeedAndTime)
    {
        Rect r{ 0, 0, 60, 6 };
        for (Effect effect : Animated) {
            Assert::IsTrue(same(sky(effect, 60, 6, r, Start, 7), sky(effect, 60, 6, r, Start, 7)), name(effect));
            bool differs = false;
            for (int64_t t = Start; t < Start + 2000 && !differs; t += 200)
                differs = !same(sky(effect, 60, 6, r, t, 7), sky(effect, 60, 6, r, t, 8));
            Assert::IsTrue(differs, name(effect));
        }
    }

    TEST_METHOD(EachOneStaysInsideItsRect)
    {
        Rect r{ 5, 2, 20, 4 };
        for (Effect effect : Animated)
            for (int64_t t = Start; t < Start + 4000; t += 100) {
                ScreenBuffer b = sky(effect, 40, 10, r, t);
                for (int y = 0; y < 10; ++y)
                    for (int x = 0; x < 40; ++x)
                        if (!r.contains(x, y))
                            Assert::IsTrue(b.at(x, y) == Cell{}, name(effect));
            }
    }

    TEST_METHOD(EachOneLeavesTextAlone)
    {
        // Every third cell holds a letter; the effect may only use the spaces between them.
        Rect r{ 0, 0, 60, 6 };
        Style text{ 0x123456, 0x654321 };
        auto letters = [&](ScreenBuffer& b) {
            for (int y = 0; y < 6; ++y)
                for (int x = 0; x < 60; x += 3)
                    b.set(x, y, U'a', text);
        };
        for (Effect effect : Animated) {
            bool used = false;
            for (int64_t t = Start; t < Start + 3000; t += 100) {
                ScreenBuffer b = sky(effect, 60, 6, r, t, 0, letters);
                for (int y = 0; y < 6; ++y)
                    for (int x = 0; x < 60; ++x) {
                        const Cell& cell = b.at(x, y);
                        if (x % 3 == 0) {
                            Assert::IsTrue(cell.ch == U'a', name(effect));
                            Assert::IsTrue(cell.style == text, name(effect));
                        }
                        else
                            used |= cell.ch != U' ' || cell.style.bg != Sky;
                    }
            }
            Assert::IsTrue(used, name(effect));
        }
    }

    TEST_METHOD(PanelsAnimateOncePerFrame)
    {
        for (Effect effect : Animated) {
            Panel panel(1);
            panel.effect = effect;
            Assert::IsTrue(panel.animating(), name(effect));
            int frame = Effects::frameMs(effect);
            Assert::IsTrue(frame > 0 && frame <= 200, name(effect));
            panel.animate(Start);
            Assert::IsFalse(panel.animate(Start + 1), name(effect));
            Assert::IsTrue(panel.animate(Start + frame), name(effect));
        }
    }

    TEST_METHOD(TextAreaTextCoversEveryEffect)
    {
        for (Effect effect : Animated) {
            TextArea area(1);
            area.effect = effect;
            area.style.bg = Sky;
            area.setText("hello");
            area.layout({ 0, 0, 80, 1 });
            area.animate(Start);
            ScreenBuffer b;
            b.resize(80, 1);
            Painter painter(b, { 0, 0, 80, 1 });
            area.draw(painter, false);
            Assert::AreEqual(std::u32string(U"hello"), b.row(0).substr(0, 5), name(effect));
        }
    }
};

// The theme: one set of colors for every widget, and the screen's own text and background.
TEST_CLASS(ThemeTests)
{
public:
    TEST_METHOD_CLEANUP(Reset)
    {
        Theme::reset();
    }

    TEST_METHOD(SetChangesAColorAndResetBringsItBack)
    {
        Color before = Theme::Selection;
        Assert::IsTrue(Theme::set(4, 0x112233));
        Assert::AreEqual<Color>(0x112233, Theme::Selection);
        Theme::reset();
        Assert::AreEqual(before, Theme::Selection);
    }

    TEST_METHOD(UnknownRolesAreRefused)
    {
        Assert::IsFalse(Theme::set(-1, 0x112233));
        Assert::IsFalse(Theme::set(Theme::Count, 0x112233));
    }

    TEST_METHOD(ByDefaultTheTerminalKeepsItsColors)
    {
        Ui ui;
        ui.resize(20, 3);
        ui.render();
        Assert::AreEqual(DefaultColor, ui.screen().at(5, 1).style.bg);
        Assert::AreEqual(DefaultColor, ui.screen().at(5, 1).style.fg);
    }

    TEST_METHOD(TextAndBackgroundPaintEveryCellLeftAtDefault)
    {
        Theme::Text = 0x101010;
        Theme::Background = 0xF0F0F0;
        Ui ui;
        ui.resize(20, 4);
        auto* text = ui.create<TextView>(Ui::RootId);
        text->setText("hi");
        auto* shaded = ui.create<Panel>(Ui::RootId);
        shaded->fixedSize = 1;
        shaded->style.bg = 0xDDDDDD;
        ui.toast("note");
        ui.render();

        const ScreenBuffer& screen = ui.screen();
        for (int y = 0; y < screen.height(); ++y)
            for (int x = 0; x < screen.width(); ++x) {
                Assert::AreNotEqual(DefaultColor, screen.at(x, y).style.fg);
                Assert::AreNotEqual(DefaultColor, screen.at(x, y).style.bg);
            }
        Assert::AreEqual<Color>(0x101010, screen.at(0, 0).style.fg);
        Assert::AreEqual<Color>(0xF0F0F0, screen.at(0, 0).style.bg);
        // A panel's own background stays.
        Assert::AreEqual<Color>(0xDDDDDD, screen.at(0, 3).style.bg);
    }

    TEST_METHOD(WidgetsDrawWithTheNewColors)
    {
        Theme::BorderFocused = 0xAA0000;
        Theme::Border = 0x00AA00;
        Ui ui;
        ui.resize(20, 6);
        auto* a = ui.create<TextBox>(Ui::RootId);
        a->border = true;
        auto* b = ui.create<TextBox>(Ui::RootId);
        b->border = true;
        ui.setFocus(a);
        ui.render();
        Assert::AreEqual<Color>(0xAA0000, ui.screen().at(0, 0).style.fg);
        Assert::AreEqual<Color>(0x00AA00, ui.screen().at(0, 3).style.fg);
    }
};
