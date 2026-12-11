#include "TestHelpers.h"
#include "Widgets.h"

#include <vector>

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    std::vector<std::u32string> wrap(const char32_t* text, int width)
    {
        return wrapText(text, width);
    }
}

TEST_CLASS(LayoutTests)
{
public:
    TEST_METHOD(ColumnGivesFixedSizeThenFlexRest)
    {
        Panel root(1);
        Panel* body = root.add(std::make_unique<Panel>(2));
        Panel* input = root.add(std::make_unique<Panel>(3));
        input->fixedSize = 3;

        root.layout({ 0, 0, 40, 20 });

        Assert::IsTrue(Rect{ 0, 0, 40, 17 } == body->rect());
        Assert::IsTrue(Rect{ 0, 17, 40, 3 } == input->rect());
    }

    TEST_METHOD(RowSplitsByFlexWeightAndLastTakesRemainder)
    {
        Panel root(1);
        root.direction = Direction::Row;
        Panel* a = root.add(std::make_unique<Panel>(2));
        Panel* b = root.add(std::make_unique<Panel>(3));
        b->flex = 2;

        root.layout({ 0, 0, 10, 5 });

        Assert::AreEqual(3, a->rect().width);
        Assert::AreEqual(7, b->rect().width);
        Assert::AreEqual(3, b->rect().x);
    }

    TEST_METHOD(BorderInsetsChildren)
    {
        Panel root(1);
        root.border = true;
        Panel* child = root.add(std::make_unique<Panel>(2));

        root.layout({ 0, 0, 10, 6 });

        Assert::IsTrue(Rect{ 1, 1, 8, 4 } == child->rect());
    }

    TEST_METHOD(HiddenChildTakesNoSpace)
    {
        Panel root(1);
        Panel* hidden = root.add(std::make_unique<Panel>(2));
        Panel* shown = root.add(std::make_unique<Panel>(3));
        hidden->visible = false;

        root.layout({ 0, 0, 10, 10 });

        Assert::AreEqual(10, shown->rect().height);
        Assert::IsTrue(hidden->rect().empty());
    }

    TEST_METHOD(ZeroFlexTrailingChildGetsNothing)
    {
        Panel root(1);
        Panel* a = root.add(std::make_unique<Panel>(2));
        Panel* b = root.add(std::make_unique<Panel>(3));
        b->flex = 0;

        root.layout({ 0, 0, 10, 10 });

        Assert::AreEqual(10, a->rect().height);
        Assert::AreEqual(0, b->rect().height);
    }

    // Too tall: every child keeps its height (the column scrolls), drawing cuts what's below.
    TEST_METHOD(FixedSizesKeepTheirHeightWhenSpaceRunsOut)
    {
        Panel root(1);
        Panel* a = root.add(std::make_unique<Panel>(2));
        Panel* b = root.add(std::make_unique<Panel>(3));
        a->fixedSize = 4;
        b->fixedSize = 4;

        root.layout({ 0, 0, 10, 6 });

        Assert::AreEqual(4, a->rect().height);
        Assert::IsTrue(Rect{ 0, 4, 10, 4 } == b->rect());
    }

    // A flex text box in a too-tall column isn't squeezed to nothing: it gets the rows it measures.
    TEST_METHOD(ATooTallColumnGivesFlexChildrenTheirOwnHeight)
    {
        Panel root(1);
        Panel* a = root.add(std::make_unique<Panel>(2));
        a->fixedSize = 4;
        Panel* box = root.add(std::make_unique<TextBox>(3));
        box->border = true;
        Panel* c = root.add(std::make_unique<Panel>(4));
        c->fixedSize = 6;

        root.layout({ 0, 0, 10, 8 });

        Assert::IsTrue(Rect{ 0, 4, 10, 3 } == box->rect());
        Assert::IsTrue(Rect{ 0, 7, 10, 6 } == c->rect());
    }

    // Focusing something below the bottom scrolls the column so it shows; wheel scrolls too.
    TEST_METHOD(ATooTallColumnScrollsToTheFocusAndWithTheWheel)
    {
        Panel root(1);
        Panel* a = root.add(std::make_unique<Panel>(2));
        a->fixedSize = 4;
        Panel* c = root.add(std::make_unique<Panel>(3));
        c->fixedSize = 6;
        root.layout({ 0, 0, 10, 8 });

        Assert::IsTrue(root.reveal(*c));
        root.layout({ 0, 0, 10, 8 });
        Assert::IsTrue(Rect{ 0, 2, 10, 6 } == c->rect());
        Assert::AreEqual(-2, a->rect().y);
        Assert::IsFalse(root.reveal(*c));

        TerminalEvent wheel{ TerminalEventType::Mouse };
        wheel.mouse = MouseAction::Wheel;
        wheel.key = MouseButton::WheelUp;
        UiEvents out;
        Assert::IsTrue(root.onMouse(wheel, out));
        root.layout({ 0, 0, 10, 8 });
        Assert::AreEqual(0, a->rect().y);
        // At the top already: nothing to scroll, the wheel goes on to the parent.
        Assert::IsFalse(root.onMouse(wheel, out));
    }

    // A column that fits doesn't scroll.
    TEST_METHOD(AColumnThatFitsDoesntScroll)
    {
        Panel root(1);
        Panel* a = root.add(std::make_unique<Panel>(2));
        a->fixedSize = 4;
        root.layout({ 0, 0, 10, 8 });

        Assert::IsFalse(root.reveal(*a));
        TerminalEvent wheel{ TerminalEventType::Mouse };
        wheel.mouse = MouseAction::Wheel;
        wheel.key = MouseButton::WheelDown;
        UiEvents out;
        Assert::IsFalse(root.onMouse(wheel, out));
    }
};

TEST_CLASS(WrapTextTests)
{
public:
    TEST_METHOD(BreaksAtSpaces)
    {
        auto lines = wrap(U"hello big world", 9);

        Assert::AreEqual<size_t>(2, lines.size());
        Assert::AreEqual(std::u32string(U"hello big"), lines[0]);
        Assert::AreEqual(std::u32string(U"world"), lines[1]);
    }

    TEST_METHOD(SplitsWordsLongerThanALine)
    {
        auto lines = wrap(U"abcdefgh", 3);

        Assert::AreEqual<size_t>(3, lines.size());
        Assert::AreEqual(std::u32string(U"abc"), lines[0]);
        Assert::AreEqual(std::u32string(U"gh"), lines[2]);
    }

    TEST_METHOD(KeepsEmptyLines)
    {
        auto lines = wrap(U"a\n\nb", 10);

        Assert::AreEqual<size_t>(3, lines.size());
        Assert::AreEqual(std::u32string(U"a"), lines[0]);
        Assert::AreEqual(std::u32string(), lines[1]);
        Assert::AreEqual(std::u32string(U"b"), lines[2]);
    }

    TEST_METHOD(ZeroWidthGivesNoLines)
    {
        Assert::AreEqual<size_t>(0, wrap(U"abc", 0).size());
    }
};

TEST_CLASS(TextBoxTests)
{
public:
    TEST_METHOD(TypesAndEditsAtCaret)
    {
        TextBox box(2);
        UiEvents out;
        for (int ch : { 'a', 'c' })
            box.onKey(keyEvent(ch), out);
        box.onKey(keyEvent(Key::Left), out);
        box.onKey(keyEvent('b'), out);

        Assert::AreEqual(std::string("abc"), box.text());
        Assert::AreEqual(2, box.cursorPos());

        box.onKey(keyEvent('\b'), out);
        box.onKey(keyEvent(Key::Home), out);
        box.onKey(keyEvent(Key::Delete), out);

        Assert::AreEqual(std::string("c"), box.text());
        Assert::AreEqual<size_t>(0, out.size());
    }

    TEST_METHOD(EnterSubmitsAndClears)
    {
        TextBox box(7);
        box.setText("hi \xC3\xA8");
        UiEvents out;

        Assert::IsTrue(box.onKey(keyEvent('\r'), out));

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Submit);
        Assert::AreEqual(7L, out[0].source);
        Assert::AreEqual(std::string("hi \xC3\xA8"), out[0].text);
        Assert::AreEqual(std::string(), box.text());
    }

    TEST_METHOD(EnterOnEmptyBoxSubmitsNothing)
    {
        TextBox box(2);
        UiEvents out;
        box.onKey(keyEvent('\r'), out);

        Assert::AreEqual<size_t>(0, out.size());
    }

    TEST_METHOD(LeavesShortcutsAndControlCharsToTheApp)
    {
        TextBox box(2);
        UiEvents out;

        Assert::IsFalse(box.onKey(keyEvent('c', Modifier::Ctrl), out));
        Assert::IsFalse(box.onKey(keyEvent(0x03), out));
        Assert::IsFalse(box.onKey(keyEvent(Key::F5), out));
        Assert::AreEqual(std::string(), box.text());
    }

    TEST_METHOD(ShiftedCharsAreTyped)
    {
        TextBox box(2);
        UiEvents out;

        Assert::IsTrue(box.onKey(keyEvent('A', Modifier::Shift), out));
        Assert::AreEqual(std::string("A"), box.text());
    }

    TEST_METHOD(ScrollsToKeepCaretVisible)
    {
        TextBox box(2);
        box.layout({ 0, 0, 5, 1 });
        box.setText("abcdefgh");

        int x = 0, y = 0;
        Assert::IsTrue(box.cursor(x, y));
        Assert::AreEqual(4, x);

        ScreenBuffer buffer;
        buffer.resize(5, 1);
        Painter painter(buffer, { 0, 0, 5, 1 });
        box.draw(painter, true);
        Assert::AreEqual(std::u32string(U"efgh"), trimRight(buffer.row(0)));
    }

    TEST_METHOD(AHiddenBoxShowsDotsAndCopiesNothing)
    {
        TextBox box(2);
        box.hidden = true;
        box.layout({ 0, 0, 10, 1 });
        box.setText("sk-\xC3\xA8x");

        ScreenBuffer buffer;
        buffer.resize(10, 1);
        Painter painter(buffer, { 0, 0, 10, 1 });
        box.draw(painter, true);
        Assert::AreEqual(std::u32string(5, U'\x2022'), trimRight(buffer.row(0)));

        int x = 0, y = 0;
        Assert::IsTrue(box.cursor(x, y));
        Assert::AreEqual(5, x);

        UiEvents out;
        box.onKey(keyEvent(0x01, Modifier::Ctrl), out);
        Assert::AreEqual(std::string(), box.copyText());
        Assert::AreEqual(std::string("sk-\xC3\xA8x"), box.text());
    }
};

TEST_CLASS(TextViewTests)
{
public:
    TEST_METHOD(FollowsTailWhileTextIsAppended)
    {
        TextView view(2);
        view.layout({ 0, 0, 10, 2 });
        view.setText("1\n2\n3");
        view.append("\n4");

        Assert::AreEqual(2, view.scrollTop());
    }

    TEST_METHOD(ScrollingUpStopsFollowingUntilBackAtBottom)
    {
        TextView view(2);
        view.layout({ 0, 0, 10, 2 });
        view.setText("1\n2\n3\n4");
        UiEvents out;

        view.onKey(keyEvent(Key::Up), out);
        view.append("\n5");
        Assert::AreEqual(1, view.scrollTop());

        view.onKey(keyEvent(Key::End), out);
        view.append("\n6");
        Assert::AreEqual(4, view.scrollTop());
    }

    TEST_METHOD(WheelScrolls)
    {
        TextView view(2);
        view.layout({ 0, 0, 10, 2 });
        view.setText("1\n2\n3\n4\n5\n6\n7\n8");
        UiEvents out;

        Assert::IsTrue(view.onMouse(mouseEvent(MouseButton::WheelUp, 0, 0), out));
        Assert::AreEqual(3, view.scrollTop());
    }

    TEST_METHOD(DrawsVisibleLinesInsideBorder)
    {
        TextView view(2);
        view.border = true;
        view.layout({ 0, 0, 6, 4 });
        view.setText("aa\nbb\ncc");

        ScreenBuffer buffer;
        buffer.resize(6, 4);
        Painter painter(buffer, { 0, 0, 6, 4 });
        view.draw(painter, false);

        Assert::AreEqual<uint32_t>('b', buffer.at(1, 1).ch);
        Assert::AreEqual<uint32_t>('c', buffer.at(1, 2).ch);
    }
};

namespace {
    constexpr int CtrlA = 0x01;

    void click(Panel& panel, int x, int y, MouseAction action = MouseAction::Press)
    {
        UiEvents out;
        panel.onMouse(mouseEvent(MouseButton::Left, x, y, action), out);
    }
}

TEST_CLASS(InputSelectionTests)
{
public:
    TEST_METHOD(CtrlASelectsAllAndBackspaceErasesIt)
    {
        TextBox box(2);
        box.setText("hello");
        UiEvents out;

        Assert::IsTrue(box.onKey(keyEvent(CtrlA, Modifier::Ctrl), out));
        Assert::AreEqual(std::string("hello"), box.selectedText());

        box.onKey(keyEvent('\b'), out);
        Assert::AreEqual(std::string(), box.text());
    }

    TEST_METHOD(CtrlAInATextAreaAndDeleteErasesIt)
    {
        TextArea area(2);
        area.setText("one\ntwo");
        UiEvents out;

        Assert::IsTrue(area.onKey(keyEvent(CtrlA, Modifier::Ctrl), out));
        Assert::AreEqual(std::string("one\ntwo"), area.selectedText());

        area.onKey(keyEvent(Key::Delete), out);
        Assert::AreEqual(std::string(), area.text());
    }

    // With pastes folded over 2 lines, a longer paste goes to the app as one event and isn't typed in.
    TEST_METHOD(ALongPasteGoesToTheAppWhenFolded)
    {
        TextArea area(2);
        area.foldPastesOver = 2;
        area.setText("x");
        UiEvents out;

        Assert::IsTrue(area.onPaste("a\r\nb\nc", out));

        Assert::AreEqual(std::string("x"), area.text());
        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Paste);
        Assert::AreEqual(2L, out[0].source);
        Assert::AreEqual(std::string("a\nb\nc"), out[0].text);
    }

    TEST_METHOD(AShortPasteIsTypedInEvenWhenFolded)
    {
        TextArea area(2);
        area.foldPastesOver = 2;
        UiEvents out;

        // A last newline doesn't make one more line.
        area.onPaste("a\nb\n", out);

        Assert::AreEqual(std::string("a\nb\n"), area.text());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Change);
    }

    TEST_METHOD(BackspaceRightAfterAPasteMarkerErasesAllOfIt)
    {
        TextArea area(2);
        area.setText("a [Pasted Text #12]");
        UiEvents out;

        area.onKey(keyEvent('\b'), out);

        Assert::AreEqual(std::string("a "), area.text());
        Assert::AreEqual(2, area.cursorPos());
    }

    TEST_METHOD(DeleteRightBeforeAPasteMarkerErasesAllOfIt)
    {
        TextArea area(2);
        area.setText("[Pasted Text #3]b");
        UiEvents out;
        area.onKey(keyEvent(Key::Home, Modifier::Ctrl), out);

        area.onKey(keyEvent(Key::Delete), out);

        Assert::AreEqual(std::string("b"), area.text());
        Assert::AreEqual(0, area.cursorPos());
    }

    TEST_METHOD(InsideOrNearATextLikeAMarkerKeysEraseOneChar)
    {
        TextArea area(2);
        UiEvents out;

        area.setText("[Pasted Text #]");
        area.onKey(keyEvent('\b'), out);
        Assert::AreEqual(std::string("[Pasted Text #"), area.text());

        area.setText("[Pasted Text #1]x");
        area.onKey(keyEvent('\b'), out);
        Assert::AreEqual(std::string("[Pasted Text #1]"), area.text());
    }

    TEST_METHOD(InsertTypesAtTheCaret)
    {
        TextArea area(2);
        area.setText("ab");
        UiEvents out;
        area.onKey(keyEvent(Key::Left), out);

        area.insert("[x]");

        Assert::AreEqual(std::string("a[x]b"), area.text());
        Assert::AreEqual(4, area.cursorPos());
    }

    TEST_METHOD(ClickMovesTheCaretInATextBox)
    {
        TextBox box(2);
        box.layout({ 0, 0, 10, 1 });
        box.setText("hello");

        click(box, 2, 0);
        Assert::AreEqual(2, box.cursorPos());

        click(box, 9, 0);
        Assert::AreEqual(5, box.cursorPos());
    }

    TEST_METHOD(DragMarksTextInATextBox)
    {
        TextBox box(2);
        box.layout({ 0, 0, 10, 1 });
        box.setText("hello");

        click(box, 1, 0);
        click(box, 4, 0, MouseAction::Drag);
        click(box, 4, 0, MouseAction::Release);

        Assert::AreEqual(std::string("ell"), box.selectedText());
    }

    TEST_METHOD(ClickMovesTheCaretInATextArea)
    {
        TextArea area(2);
        area.layout({ 0, 0, 10, 3 });
        area.setText("ab\ncdef");

        click(area, 2, 1);
        Assert::AreEqual(5, area.cursorPos());

        click(area, 8, 0);
        Assert::AreEqual(2, area.cursorPos());

        // Below the text: the last row.
        click(area, 0, 2);
        Assert::AreEqual(3, area.cursorPos());
    }
};
