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
