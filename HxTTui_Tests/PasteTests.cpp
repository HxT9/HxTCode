#include "TestHelpers.h"
#include "InputParser.h"
#include "Ui.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    void assertPaste(const TerminalEvent& e, const std::string& text)
    {
        Assert::IsTrue(e.type == TerminalEventType::Paste);
        Assert::AreEqual(text, e.text);
    }

    TerminalEvent pasteEvent(const std::string& text)
    {
        TerminalEvent e{ TerminalEventType::Paste };
        e.text = text;
        return e;
    }

    std::deque<TerminalEvent> keys(const std::u32string& chars)
    {
        std::deque<TerminalEvent> out;
        for (char32_t ch : chars)
            out.push_back(keyEvent(static_cast<int>(ch)));
        return out;
    }
}

// Posix: the terminal wraps pasted text in ESC[200~ ... ESC[201~.
TEST_CLASS(BracketedPasteTests)
{
public:
    // Regression: pasted newlines arrived as Enter keys and submitted the prompt.
    TEST_METHOD(PasteBecomesOneEventWithNormalizedNewlines)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed("\x1b[200~one\r\ntwo\rthree\x1b[201~x", out);

        Assert::AreEqual<size_t>(2, out.size());
        assertPaste(out[0], "one\ntwo\nthree");
        Assert::AreEqual<int>('x', out[1].key);
    }

    TEST_METHOD(PasteSplitAcrossFeedsIsJoined)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed("\x1b[200~ab\x1b[2", out);
        Assert::AreEqual<size_t>(0, out.size());

        parser.feed("01~", out);
        Assert::AreEqual<size_t>(1, out.size());
        assertPaste(out[0], "ab");
    }

    TEST_METHOD(EscapeTimeoutDoesNotBreakAPaste)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed("\x1b[200~a\x1b", out);
        Assert::IsFalse(parser.pending());

        parser.flush(out);
        parser.feed("[A\x1b[201~", out);

        Assert::AreEqual<size_t>(1, out.size());
        assertPaste(out[0], "a\x1b[A");
    }
};

// Windows: no paste markers, so a burst of typed chars holding a newline is taken as a paste.
TEST_CLASS(PasteDetectionTests)
{
public:
    TEST_METHOD(BurstWithInnerEnterBecomesAPaste)
    {
        auto events = keys(U"ab\rcd\r");
        groupPastes(events);

        Assert::AreEqual<size_t>(1, events.size());
        assertPaste(events[0], "ab\ncd\n");
    }

    TEST_METHOD(TypedTextThenEnterStaysKeys)
    {
        auto events = keys(U"ab\r");
        groupPastes(events);
        Assert::AreEqual<size_t>(3, events.size());
        Assert::IsTrue(events[2].type == TerminalEventType::Key);
    }

    TEST_METHOD(ShortcutsAndMouseSplitTheBurst)
    {
        auto events = keys(U"a\rb");
        events.push_back(keyEvent('c', Modifier::Ctrl));
        events.push_back(mouseEvent(MouseButton::Left, 0, 0));
        for (auto& e : keys(U"x\ry"))
            events.push_back(e);

        groupPastes(events);

        Assert::AreEqual<size_t>(4, events.size());
        assertPaste(events[0], "a\nb");
        Assert::AreEqual<int>(Modifier::Ctrl, events[1].modifiers);
        Assert::IsTrue(events[2].type == TerminalEventType::Mouse);
        assertPaste(events[3], "x\ny");
    }

    TEST_METHOD(OnlyEventsFromTheGivenIndexAreGrouped)
    {
        auto events = keys(U"a\rb");
        groupPastes(events, 1);
        Assert::AreEqual<size_t>(2, events.size());
        Assert::AreEqual<int>('a', events[0].key);
        assertPaste(events[1], "\nb");
    }
};

TEST_CLASS(PasteWidgetTests)
{
public:
    TEST_METHOD(TextAreaInsertsPasteWithoutSubmitting)
    {
        TextArea area(2);
        area.layout({ 0, 0, 20, 3 });
        area.setText("[]");
        UiEvents out;
        area.onKey(keyEvent(Key::Left), out);

        Assert::IsTrue(area.onPaste("one\r\ntwo\tx", out));

        // Only the text changed: no submit.
        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(UiEvent::Kind::Change == out[0].kind);
        Assert::AreEqual(std::string("[one\ntwo    x]"), area.text());
        Assert::AreEqual(13, area.cursorPos());
    }

    TEST_METHOD(TextBoxTurnsPastedNewlinesIntoSpaces)
    {
        TextBox box(2);
        UiEvents out;
        Assert::IsTrue(box.onPaste("a\nb", out));
        Assert::AreEqual(std::string("a b"), box.text());
        Assert::AreEqual(3, box.cursorPos());
    }

    TEST_METHOD(UiRoutesPasteToTheFocusedWidget)
    {
        Ui ui;
        ui.resize(20, 5);
        TextArea* area = ui.create<TextArea>(Ui::RootId);
        ui.setFocus(area);

        UiEvents out;
        ui.dispatch(pasteEvent("x\ny"), out);

        // The widget took it: no paste event for the app, only the change.
        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(UiEvent::Kind::Change == out[0].kind);
        Assert::AreEqual(std::string("x\ny"), area->text());
        Assert::IsTrue(ui.isDirty());
    }

    TEST_METHOD(UnusedPasteReachesTheApp)
    {
        Ui ui;
        ui.resize(20, 5);
        ListView* list = ui.create<ListView>(Ui::RootId);
        ui.setFocus(list);

        UiEvents out;
        ui.dispatch(pasteEvent("hello"), out);

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].terminal.type == TerminalEventType::Paste);
        Assert::AreEqual(std::string("hello"), out[0].terminal.text);
        Assert::AreEqual(list->id(), out[0].source);
    }
};
