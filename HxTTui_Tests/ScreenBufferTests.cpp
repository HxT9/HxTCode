#include "TestHelpers.h"
#include "ScreenBuffer.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

TEST_CLASS(ScreenBufferTests)
{
public:
    TEST_METHOD(OutOfBoundsWritesAreIgnored)
    {
        ScreenBuffer buffer;
        buffer.resize(3, 2);
        buffer.set(-1, 0, U'x', {});
        buffer.set(3, 0, U'x', {});
        buffer.set(0, 2, U'x', {});
        buffer.set(1, 1, U'x', {});

        Assert::AreEqual(std::u32string(U"   "), buffer.row(0));
        Assert::AreEqual(std::u32string(U" x "), buffer.row(1));
    }

    TEST_METHOD(PainterClipsText)
    {
        ScreenBuffer buffer;
        buffer.resize(10, 1);
        Painter painter(buffer, { 2, 0, 3, 1 });
        painter.text(0, 0, U"abcdefg", {});

        Assert::AreEqual(std::u32string(U"  cde"), trimRight(buffer.row(0)));
    }

    TEST_METHOD(BoxDrawsCornersAndEdges)
    {
        ScreenBuffer buffer;
        buffer.resize(4, 3);
        Painter(buffer, { 0, 0, 4, 3 }).box({ 0, 0, 4, 3 }, {});

        Assert::AreEqual<uint32_t>(0x256D, buffer.at(0, 0).ch);
        Assert::AreEqual<uint32_t>(0x2500, buffer.at(1, 0).ch);
        Assert::AreEqual<uint32_t>(0x256F, buffer.at(3, 2).ch);
        Assert::AreEqual<uint32_t>(0x2502, buffer.at(0, 1).ch);
        Assert::AreEqual<uint32_t>(U' ', buffer.at(1, 1).ch);
    }

    TEST_METHOD(DiffOfIdenticalBuffersIsEmpty)
    {
        ScreenBuffer a, b;
        a.resize(5, 2);
        b.resize(5, 2);

        Assert::AreEqual(std::string(), renderDiff(a, b));
    }

    TEST_METHOD(DiffWritesOnlyChangedCells)
    {
        ScreenBuffer front, back;
        front.resize(5, 2);
        back.resize(5, 2);
        back.set(2, 1, U'Z', {});

        std::string diff = renderDiff(front, back);

        Assert::AreEqual(std::string("\x1b[2;3H\x1b[0mZ\x1b[0m"), diff);
    }

    TEST_METHOD(DiffSkipsCursorMoveForAdjacentCells)
    {
        ScreenBuffer front, back;
        front.resize(5, 1);
        back.resize(5, 1);
        back.set(1, 0, U'a', {});
        back.set(2, 0, U'b', {});

        std::string diff = renderDiff(front, back);

        Assert::AreEqual(std::string("\x1b[1;2H\x1b[0mab\x1b[0m"), diff);
    }

    TEST_METHOD(DiffEmitsColorsAndAttributes)
    {
        ScreenBuffer front, back;
        front.resize(1, 1);
        back.resize(1, 1);
        back.set(0, 0, U'x', { 0xFF0000, 0x000080, Attr::Bold });

        std::string diff = renderDiff(front, back);

        Assert::AreNotEqual(std::string::npos, diff.find("\x1b[0;1;38;2;255;0;0;48;2;0;0;128m"));
    }

    TEST_METHOD(WideCharTakesTwoCells)
    {
        ScreenBuffer buffer;
        buffer.resize(4, 1);
        buffer.set(1, 0, 0x4F60, {});

        Assert::AreEqual<uint32_t>(0x4F60, buffer.at(1, 0).ch);
        Assert::AreEqual<uint32_t>(Cell::WideTail, buffer.at(2, 0).ch);
    }

    TEST_METHOD(OverwritingEitherHalfClearsTheOther)
    {
        ScreenBuffer buffer;
        buffer.resize(4, 1);
        buffer.set(0, 0, 0x4F60, {});
        buffer.set(1, 0, U'x', {});
        Assert::AreEqual<uint32_t>(U' ', buffer.at(0, 0).ch);
        Assert::AreEqual<uint32_t>(U'x', buffer.at(1, 0).ch);

        buffer.set(2, 0, 0x4F60, {});
        buffer.set(2, 0, U'y', {});
        Assert::AreEqual<uint32_t>(U'y', buffer.at(2, 0).ch);
        Assert::AreEqual<uint32_t>(U' ', buffer.at(3, 0).ch);
    }

    TEST_METHOD(WideCharOverlappingAnotherSplitsIt)
    {
        ScreenBuffer buffer;
        buffer.resize(4, 1);
        buffer.set(0, 0, 0x4F60, {});
        buffer.set(1, 0, 0x597D, {});

        Assert::AreEqual<uint32_t>(U' ', buffer.at(0, 0).ch);
        Assert::AreEqual<uint32_t>(0x597D, buffer.at(1, 0).ch);
        Assert::AreEqual<uint32_t>(Cell::WideTail, buffer.at(2, 0).ch);
    }

    TEST_METHOD(WideCharAtRightEdgeBecomesSpace)
    {
        ScreenBuffer buffer;
        buffer.resize(3, 1);
        buffer.set(2, 0, 0x4F60, {});
        Assert::AreEqual<uint32_t>(U' ', buffer.at(2, 0).ch);

        ScreenBuffer clipped;
        clipped.resize(10, 1);
        Painter(clipped, { 0, 0, 3, 1 }).text(0, 0, U"ab\x4F60", {});
        Assert::AreEqual<uint32_t>(U' ', clipped.at(2, 0).ch);
        Assert::AreEqual<uint32_t>(U' ', clipped.at(3, 0).ch);
    }

    TEST_METHOD(CombiningMarkStaysWithItsBase)
    {
        ScreenBuffer buffer;
        buffer.resize(4, 1);
        int columns = Painter(buffer, { 0, 0, 4, 1 }).text(0, 0, U"e\x0301x", {});

        Assert::AreEqual(2, columns);
        Assert::AreEqual(std::u32string(U"e\x0301x"), trimRight(buffer.row(0)));
    }

    TEST_METHOD(LoneZeroWidthCharsAreSkipped)
    {
        ScreenBuffer buffer;
        buffer.resize(4, 1);
        int columns = Painter(buffer, { 0, 0, 4, 1 }).text(0, 0, U"\x200Dx", {});

        Assert::AreEqual(1, columns);
        Assert::AreEqual(std::u32string(U"x"), trimRight(buffer.row(0)));
    }

    // Regression: each code point of a ZWJ emoji took its own cells, so the line misaligned.
    TEST_METHOD(ZwjEmojiTakesTwoCellsAndReachesTheTerminalWhole)
    {
        std::u32string family = { 0x1F468, 0x200D, 0x1F469, 0x200D, 0x1F467 };
        ScreenBuffer front, back;
        front.resize(4, 1);
        back.resize(4, 1);
        int columns = Painter(back, { 0, 0, 4, 1 }).text(0, 0, family + U"x", {});

        Assert::AreEqual(3, columns);
        Assert::AreEqual(family + U"x", trimRight(back.row(0)));

        std::string diff = renderDiff(front, back);
        Assert::AreEqual(std::string("\x1b[1;1H\x1b[0m\xF0\x9F\x91\xA8\xE2\x80\x8D\xF0\x9F\x91\xA9\xE2\x80\x8D\xF0\x9F\x91\xA7x\x1b[0m"), diff);
    }

    TEST_METHOD(DiffNoticesAChangedCluster)
    {
        std::u32string flagIt = { 0x1F1EE, 0x1F1F9 };
        std::u32string flagFr = { 0x1F1EB, 0x1F1F7 };
        ScreenBuffer front, back;
        front.resize(2, 1);
        back.resize(2, 1);
        Painter(front, { 0, 0, 2, 1 }).text(0, 0, flagIt, {});
        Painter(back, { 0, 0, 2, 1 }).text(0, 0, flagIt, {});
        Assert::AreEqual(std::string(), renderDiff(front, back));

        back.clear();
        Painter(back, { 0, 0, 2, 1 }).text(0, 0, flagFr, {});
        Assert::AreNotEqual(std::string(), renderDiff(front, back));
    }

    TEST_METHOD(DiffAdvancesTwoColumnsAfterWideChar)
    {
        ScreenBuffer front, back;
        front.resize(4, 1);
        back.resize(4, 1);
        back.set(0, 0, 0x4F60, {});
        back.set(2, 0, U'z', {});

        std::string diff = renderDiff(front, back);

        // One cursor move, then both chars back to back.
        Assert::AreEqual(std::string("\x1b[1;1H\x1b[0m\xE4\xBD\xA0z\x1b[0m"), diff);
    }

    TEST_METHOD(DiffRewritesNarrowCharsThatReplaceAWideOne)
    {
        ScreenBuffer front, back;
        front.resize(3, 1);
        back.resize(3, 1);
        front.set(0, 0, 0x4F60, {});
        back.set(0, 0, U'a', {});
        back.set(1, 0, U'b', {});

        std::string diff = renderDiff(front, back);

        Assert::AreEqual(std::string("\x1b[1;1H\x1b[0m" "ab\x1b[0m"), diff);
    }

    TEST_METHOD(SizeChangeRedrawsEverything)
    {
        ScreenBuffer front, back;
        front.resize(2, 1);
        back.resize(3, 1);

        std::string diff = renderDiff(front, back);

        Assert::AreEqual<size_t>(0, diff.find("\x1b[0m\x1b[2J"));
        Assert::AreNotEqual(std::string::npos, diff.find("   "));
    }
};
