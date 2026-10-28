#include "TestHelpers.h"
#include "InputParser.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    std::deque<TerminalEvent> parse(std::string_view bytes)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed(bytes, out);
        return out;
    }

    void assertKey(const TerminalEvent& e, int key, int modifiers = Modifier::None)
    {
        Assert::IsTrue(e.type == TerminalEventType::Key);
        Assert::AreEqual(key, e.key);
        Assert::AreEqual(modifiers, e.modifiers);
    }
}

TEST_CLASS(InputParserTests)
{
public:
    TEST_METHOD(PlainAndUtf8Chars)
    {
        auto out = parse("a\xC3\xA8");
        Assert::AreEqual<size_t>(2, out.size());
        assertKey(out[0], 'a');
        assertKey(out[1], 0xE8);
    }

    TEST_METHOD(Utf8SplitAcrossFeedsWaits)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed("\xF0\x9F", out);
        Assert::AreEqual<size_t>(0, out.size());
        Assert::IsTrue(parser.pending());

        parser.feed("\x98\x80", out);
        Assert::AreEqual<size_t>(1, out.size());
        assertKey(out[0], 0x1F600);
    }

    TEST_METHOD(ControlBytesMatchWindowsBackend)
    {
        auto out = parse("\x03\r\t\x7F");
        Assert::AreEqual<size_t>(4, out.size());
        assertKey(out[0], 0x03, Modifier::Ctrl);
        assertKey(out[1], '\r');
        assertKey(out[2], '\t');
        assertKey(out[3], '\b');
    }

    // Terminals send DEL for Backspace and BS for Ctrl+Backspace.
    TEST_METHOD(CtrlBackspaceArrivesAsBackspaceWithCtrl)
    {
        auto out = parse("\x08\x1b\x7F");
        Assert::AreEqual<size_t>(2, out.size());
        assertKey(out[0], '\b', Modifier::Ctrl);
        assertKey(out[1], '\b', Modifier::Alt);
    }

    TEST_METHOD(ArrowsAndModifiers)
    {
        auto out = parse("\x1b[A\x1b[1;5C\x1b[1;2D");
        Assert::AreEqual<size_t>(3, out.size());
        assertKey(out[0], Key::Up);
        assertKey(out[1], Key::Right, Modifier::Ctrl);
        assertKey(out[2], Key::Left, Modifier::Shift);
    }

    TEST_METHOD(TildeKeys)
    {
        auto out = parse("\x1b[3~\x1b[5~\x1b[15~\x1b[24~\x1b[1~");
        Assert::AreEqual<size_t>(5, out.size());
        assertKey(out[0], Key::Delete);
        assertKey(out[1], Key::PageUp);
        assertKey(out[2], Key::F5);
        assertKey(out[3], Key::F12);
        assertKey(out[4], Key::Home);
    }

    TEST_METHOD(Ss3FunctionKeysAndShiftTab)
    {
        auto out = parse("\x1bOP\x1bOH\x1b[Z");
        Assert::AreEqual<size_t>(3, out.size());
        assertKey(out[0], Key::F1);
        assertKey(out[1], Key::Home);
        assertKey(out[2], '\t', Modifier::Shift);
    }

    TEST_METHOD(LoneEscWaitsThenFlushesAsEsc)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed("\x1b", out);
        Assert::AreEqual<size_t>(0, out.size());

        parser.flush(out);
        Assert::AreEqual<size_t>(1, out.size());
        assertKey(out[0], 0x1B);
        Assert::IsFalse(parser.pending());
    }

    TEST_METHOD(EscSequenceSplitAcrossFeedsCompletes)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed("\x1b[1;", out);
        parser.feed("5A", out);
        Assert::AreEqual<size_t>(1, out.size());
        assertKey(out[0], Key::Up, Modifier::Ctrl);
    }

    TEST_METHOD(EscPrefixMeansAlt)
    {
        auto out = parse("\x1b" "x");
        Assert::AreEqual<size_t>(1, out.size());
        assertKey(out[0], 'x', Modifier::Alt);
    }

    TEST_METHOD(DoubleEscGivesEscThenWaits)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed("\x1b\x1b", out);
        Assert::AreEqual<size_t>(1, out.size());
        assertKey(out[0], 0x1B);
        Assert::IsTrue(parser.pending());
    }

    TEST_METHOD(SgrMousePressDragRelease)
    {
        auto out = parse("\x1b[<0;10;5M\x1b[<32;11;5M\x1b[<0;11;5m");
        Assert::AreEqual<size_t>(3, out.size());

        Assert::IsTrue(out[0].mouse == MouseAction::Press);
        Assert::AreEqual<int>(MouseButton::Left, out[0].key);
        Assert::AreEqual(9, out[0].x);
        Assert::AreEqual(4, out[0].y);

        Assert::IsTrue(out[1].mouse == MouseAction::Drag);
        Assert::AreEqual<int>(MouseButton::Left, out[1].key);
        Assert::AreEqual(10, out[1].x);

        Assert::IsTrue(out[2].mouse == MouseAction::Release);
        Assert::AreEqual<int>(MouseButton::Left, out[2].key);
    }

    TEST_METHOD(SgrMouseWheelAndModifiers)
    {
        auto out = parse("\x1b[<64;1;1M\x1b[<81;1;1M");
        Assert::AreEqual<size_t>(2, out.size());
        Assert::IsTrue(out[0].mouse == MouseAction::Wheel);
        Assert::AreEqual<int>(MouseButton::WheelUp, out[0].key);
        Assert::IsTrue(out[1].mouse == MouseAction::Wheel);
        Assert::AreEqual<int>(MouseButton::WheelDown, out[1].key);
        Assert::AreEqual<int>(Modifier::Ctrl, out[1].modifiers);
    }

    TEST_METHOD(HoverWithoutButtonsIsIgnored)
    {
        Assert::AreEqual<size_t>(0, parse("\x1b[<35;3;3M").size());
    }

    TEST_METHOD(UnknownSequencesAreDropped)
    {
        auto out = parse("\x1b[99~x\x1b[5;9X");
        Assert::AreEqual<size_t>(1, out.size());
        assertKey(out[0], 'x');
    }
};
