#include "TestHelpers.h"
#include "Widgets.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    std::u32string drawRow(const Panel& panel, int width, int height, int row)
    {
        ScreenBuffer buffer;
        buffer.resize(width, height);
        Painter painter(buffer, { 0, 0, width, height });
        panel.draw(painter, true);
        return trimRight(buffer.row(row));
    }

    void type(Panel& panel, const char* text)
    {
        UiEvents out;
        for (const char* c = text; *c; ++c)
            panel.onKey(keyEvent(*c), out);
    }
}

TEST_CLASS(WideWrapTests)
{
public:
    TEST_METHOD(WideCharsCountDouble)
    {
        std::u32string text;
        for (int i = 0; i < 3; ++i)
            text += static_cast<char32_t>(0x4F60);

        auto lines = wrapText(text, 4);

        Assert::AreEqual<size_t>(2, lines.size());
        Assert::AreEqual<size_t>(2, lines[0].size());
        Assert::AreEqual<size_t>(1, lines[1].size());
    }

    TEST_METHOD(WideCharWiderThanLineStillProgresses)
    {
        std::u32string text(2, static_cast<char32_t>(0x4F60));
        Assert::AreEqual<size_t>(2, wrapLines(text, 1).size());
    }
};

TEST_CLASS(TextViewStyleTests)
{
public:
    TEST_METHOD(AppendedStyleReachesScreen)
    {
        TextView view(2);
        view.layout({ 0, 0, 10, 1 });
        view.append("ab", Style{ 0xFF0000, DefaultColor, Attr::Bold });

        ScreenBuffer buffer;
        buffer.resize(10, 1);
        Painter painter(buffer, { 0, 0, 10, 1 });
        view.draw(painter, false);

        Assert::AreEqual(0xFF0000, buffer.at(1, 0).style.fg);
        Assert::IsTrue(buffer.at(1, 0).style.attrs & Attr::Bold);
    }

    TEST_METHOD(MarkdownModeRendersWithoutMarkers)
    {
        TextView view(2);
        view.layout({ 0, 0, 20, 2 });
        view.setMarkdown(true);
        view.setText("# Hi\n**bold**");

        Assert::AreEqual(std::u32string(U"Hi"), drawRow(view, 20, 2, 0));
        Assert::AreEqual(std::u32string(U"bold"), drawRow(view, 20, 2, 1));
    }

    TEST_METHOD(CarriageReturnsAreDropped)
    {
        TextView view(2);
        view.setText("a\r\nb");
        Assert::AreEqual(std::u32string(U"a\nb"), view.text());
    }

    TEST_METHOD(TabsBecomeSpaces)
    {
        TextView view(2);
        view.layout({ 0, 0, 20, 1 });
        view.setText("a\tb");
        Assert::AreEqual(std::u32string(U"a    b"), drawRow(view, 20, 1, 0));
    }
};

TEST_CLASS(TextAreaTests)
{
public:
    // Shift+Up with nothing more to select goes to the app (which may give it a meaning).
    TEST_METHOD(ShiftUpPastTheSelectionGoesToTheApp)
    {
        TextArea empty(1);
        empty.layout({ 0, 0, 20, 1 });
        UiEvents out;
        Assert::IsFalse(empty.onKey(keyEvent(Key::Up, Modifier::Shift), out));

        TextArea area(2);
        area.layout({ 0, 0, 20, 1 });
        area.setText("abc");
        Assert::IsTrue(area.onKey(keyEvent(Key::Up, Modifier::Shift), out));
        Assert::IsFalse(area.onKey(keyEvent(Key::Up, Modifier::Shift), out));
    }

    TEST_METHOD(ShiftEnterInsertsNewlineAndEnterSubmits)
    {
        TextArea area(5);
        area.layout({ 0, 0, 20, 3 });
        UiEvents out;
        type(area, "ab");
        area.onKey(keyEvent('\r', Modifier::Shift), out);
        type(area, "cd");
        Assert::AreEqual(std::string("ab\ncd"), area.text());

        out.clear();
        area.onKey(keyEvent('\r'), out);
        Assert::AreEqual(1, static_cast<int>(std::count_if(out.begin(), out.end(),
            [](const UiEvent& e) { return e.kind == UiEvent::Kind::Submit; })));
        Assert::IsTrue(UiEvent::Kind::Submit == out[0].kind);
        Assert::AreEqual(std::string("ab\ncd"), out[0].text);
        Assert::AreEqual(std::string(), area.text());
    }

    TEST_METHOD(CtrlEnterLineFeedInsertsNewline)
    {
        TextArea area(5);
        UiEvents out;
        area.onKey(keyEvent('\n', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("\n"), area.text());
    }

    TEST_METHOD(UpDownMoveBetweenLinesKeepingColumn)
    {
        TextArea area(5);
        area.layout({ 0, 0, 20, 3 });
        area.setText("abcd\nxy");
        UiEvents out;

        Assert::IsTrue(area.onKey(keyEvent(Key::Up), out));
        Assert::AreEqual(2, area.cursorPos());

        Assert::IsTrue(area.onKey(keyEvent(Key::Down), out));
        Assert::AreEqual(7, area.cursorPos());
    }

    TEST_METHOD(EditsRaiseChangeWithTheText)
    {
        TextArea area(5);
        area.layout({ 0, 0, 20, 3 });
        UiEvents out;
        auto changes = [&] {
            std::vector<std::string> texts;
            for (const UiEvent& e : out)
                if (e.kind == UiEvent::Kind::Change && e.source == area.id())
                    texts.push_back(e.text);
            out.clear();
            return texts;
        };

        area.onKey(keyEvent('!'), out);
        area.onKey(keyEvent('a'), out);
        Assert::IsTrue(std::vector<std::string>{ "!", "!a" } == changes());

        area.onKey(keyEvent(Key::Left), out);
        Assert::IsTrue(changes().empty());

        area.onPaste("b", out);
        Assert::IsTrue(std::vector<std::string>{ "!ba" } == changes());

        area.onKey(keyEvent('\r'), out);
        Assert::IsTrue(std::vector<std::string>{ "" } == changes());
    }

    TEST_METHOD(TextSetFromOutsideRaisesNoChange)
    {
        TextArea area(5);
        UiEvents out;
        area.setText("!dir");
        area.onKey(keyEvent(Key::End), out);
        Assert::IsTrue(out.empty());
    }

    TEST_METHOD(UpOnFirstLineIsLeftToTheApp)
    {
        TextArea area(5);
        area.layout({ 0, 0, 20, 3 });
        area.setText("one line");
        UiEvents out;

        Assert::IsFalse(area.onKey(keyEvent(Key::Up), out));
        Assert::IsFalse(area.onKey(keyEvent(Key::Down), out));
    }

    TEST_METHOD(HomeEndWorkPerLine)
    {
        TextArea area(5);
        area.setText("ab\ncde");
        UiEvents out;

        area.onKey(keyEvent(Key::Home), out);
        Assert::AreEqual(3, area.cursorPos());
        area.onKey(keyEvent(Key::Left), out);
        area.onKey(keyEvent(Key::Home), out);
        Assert::AreEqual(0, area.cursorPos());
        area.onKey(keyEvent(Key::End), out);
        Assert::AreEqual(2, area.cursorPos());
    }

    TEST_METHOD(WrapsLongLinesAndPlacesCursor)
    {
        TextArea area(5);
        area.layout({ 0, 0, 5, 3 });
        area.setText("abcdefg");

        // Width 5 wraps at 4 to keep room for the cursor: "abcd" / "efg".
        Assert::AreEqual(std::u32string(U"abcd"), drawRow(area, 5, 3, 0));
        Assert::AreEqual(std::u32string(U"efg"), drawRow(area, 5, 3, 1));

        int x = 0, y = 0;
        Assert::IsTrue(area.cursor(x, y));
        Assert::AreEqual(3, x);
        Assert::AreEqual(1, y);
    }

    TEST_METHOD(ScrollsToKeepCaretRowVisible)
    {
        TextArea area(5);
        area.layout({ 0, 0, 10, 2 });
        area.setText("1\n2\n3\n4");

        Assert::AreEqual(std::u32string(U"3"), drawRow(area, 10, 2, 0));
        int x = 0, y = 0;
        area.cursor(x, y);
        Assert::AreEqual(1, y);
    }
};

TEST_CLASS(ListViewTests)
{
public:
    TEST_METHOD(FirstItemIsSelectedByDefault)
    {
        ListView list(3);
        Assert::AreEqual(-1, list.selected());
        list.addItem("a");
        list.addItem("b");
        Assert::AreEqual(0, list.selected());
    }

    TEST_METHOD(KeysMoveSelectionAndRaiseSelect)
    {
        ListView list(3);
        list.layout({ 0, 0, 10, 5 });
        for (const char* item : { "a", "b", "c" })
            list.addItem(item);
        UiEvents out;

        list.onKey(keyEvent(Key::Down), out);
        list.onKey(keyEvent(Key::End), out);
        list.onKey(keyEvent(Key::Down), out);  // already last: no event

        Assert::AreEqual(2, list.selected());
        Assert::AreEqual<size_t>(2, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Select);
        Assert::AreEqual(1, out[0].index);
        Assert::AreEqual(2, out[1].index);
    }

    TEST_METHOD(EnterActivates)
    {
        ListView list(3);
        list.addItem("a");
        UiEvents out;

        list.onKey(keyEvent('\r'), out);

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Activate);
        Assert::AreEqual(0, out[0].index);
    }

    TEST_METHOD(ClickSelectsThenActivates)
    {
        ListView list(3);
        list.layout({ 0, 0, 10, 5 });
        list.addItem("a");
        list.addItem("b");
        UiEvents out;

        list.onMouse(mouseEvent(MouseButton::Left, 2, 1), out);
        list.onMouse(mouseEvent(MouseButton::Left, 2, 1, MouseAction::Drag), out);
        list.onMouse(mouseEvent(MouseButton::Left, 2, 1), out);

        Assert::AreEqual<size_t>(2, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Select);
        Assert::IsTrue(out[1].kind == UiEvent::Kind::Activate);
        Assert::AreEqual(1, out[1].index);
    }

    TEST_METHOD(ScrollsToKeepSelectionVisible)
    {
        ListView list(3);
        list.layout({ 0, 0, 10, 2 });
        for (const char* item : { "a", "b", "c", "d" })
            list.addItem(item);

        list.select(3);

        Assert::AreEqual(2, list.scrollTop());
        Assert::AreEqual(std::u32string(U"d"), drawRow(list, 10, 2, 1));
    }

    TEST_METHOD(RemoveAndClearKeepSelectionValid)
    {
        ListView list(3);
        list.addItem("a");
        list.addItem("b");
        list.select(1);

        list.removeItem(1);
        Assert::AreEqual(0, list.selected());

        list.clear();
        Assert::AreEqual(-1, list.selected());
        Assert::AreEqual(0, list.count());
    }
};

// A night sky behind a panel: single-dot braille stars that fade in and out.
TEST_CLASS(StarsTests)
{
    static constexpr int64_t Night = 5000;

    static bool isStar(char32_t ch) { return ch > 0x2800 && ch <= 0x28FF; }

    static ScreenBuffer drawn(const Panel& panel, int width, int height)
    {
        ScreenBuffer buffer;
        buffer.resize(width, height);
        Painter painter(buffer, { 0, 0, width, height });
        panel.draw(painter, false);
        return buffer;
    }

    static bool sameCell(const ScreenBuffer& a, int ax, const ScreenBuffer& b, int bx, int y)
    {
        return a.at(ax, y).ch == b.at(bx, y).ch && a.at(ax, y).style.fg == b.at(bx, y).style.fg;
    }

public:
    TEST_METHOD(OffByDefault)
    {
        Panel panel(1);
        panel.layout({ 0, 0, 80, 3 });
        Assert::IsFalse(panel.animating());
        ScreenBuffer b = drawn(panel, 80, 3);
        for (int y = 0; y < 3; ++y)
            Assert::IsTrue(trimRight(b.row(y)).empty());
    }

    TEST_METHOD(DimDotsOnTheBackground)
    {
        Panel panel(1);
        panel.effect = Effect::Stars;
        panel.style.bg = 0x303030;
        panel.layout({ 0, 0, 80, 3 });
        Assert::IsTrue(panel.animating());
        panel.animate(Night);
        ScreenBuffer b = drawn(panel, 80, 3);

        int stars = 0;
        for (int y = 0; y < 3; ++y)
            for (int x = 0; x < 80; ++x) {
                const Cell& cell = b.at(x, y);
                Assert::IsTrue(cell.ch == U' ' || isStar(cell.ch));
                Assert::AreEqual<Color>(0x303030, cell.style.bg);
                if (isStar(cell.ch)) {
                    ++stars;
                    Assert::AreNotEqual(DefaultColor, cell.style.fg);
                }
            }
        Assert::IsTrue(stars > 0);
        Assert::IsTrue(stars < 80 * 3 / 4);
    }

    TEST_METHOD(TheyTwinkle)
    {
        Panel panel(1);
        panel.effect = Effect::Stars;
        panel.layout({ 0, 0, 80, 3 });
        panel.animate(Night);
        Assert::IsFalse(panel.animate(Night + 1));
        Assert::IsTrue(panel.animate(Night + Effects::frameMs(Effect::Stars)));
        ScreenBuffer before = drawn(panel, 80, 3);
        panel.animate(Night + 1500);
        ScreenBuffer after = drawn(panel, 80, 3);

        bool changed = false;
        for (int y = 0; y < 3; ++y)
            for (int x = 0; x < 80; ++x)
                changed |= !sameCell(before, x, after, x, y);
        Assert::IsTrue(changed);
    }

    TEST_METHOD(PanelsSideBySideShowOneSky)
    {
        // A cell's star depends on where it is on screen, not on which panel draws it.
        Panel wide(1), right(2);
        for (Panel* p : { &wide, &right }) {
            p->effect = Effect::Stars;
            p->animate(Night);
        }
        wide.layout({ 0, 0, 80, 3 });
        right.layout({ 40, 0, 40, 3 });
        ScreenBuffer a = drawn(wide, 80, 3);
        ScreenBuffer b = drawn(right, 80, 3);

        for (int y = 0; y < 3; ++y)
            for (int x = 40; x < 80; ++x)
                Assert::IsTrue(sameCell(a, x, b, x, y));
    }

    TEST_METHOD(TextCoversThem)
    {
        TextArea area(1);
        area.effect = Effect::Stars;
        area.setText("hello");
        area.layout({ 0, 0, 80, 1 });
        area.animate(Night);
        ScreenBuffer b = drawn(area, 80, 1);

        Assert::AreEqual(std::u32string(U"hello"), b.row(0).substr(0, 5));
    }
};

TEST_CLASS(SpinnerTests)
{
public:
    TEST_METHOD(AdvancesFrameWithTime)
    {
        Spinner spinner(4);
        Assert::IsFalse(spinner.animate(0));
        Assert::IsFalse(spinner.animate(Spinner::FrameMs - 1));
        Assert::IsTrue(spinner.animate(Spinner::FrameMs));
        Assert::AreEqual(1, spinner.frame());
    }

    TEST_METHOD(InactiveSpinnerDoesNotAnimateAndShowsLabelOnly)
    {
        Spinner spinner(4);
        spinner.layout({ 0, 0, 10, 1 });
        spinner.setLabel("done");
        spinner.setActive(false);

        Assert::IsFalse(spinner.animating());
        Assert::AreEqual(std::u32string(U"done"), drawRow(spinner, 10, 1, 0));
    }

    TEST_METHOD(ActiveSpinnerDrawsFrameBeforeLabel)
    {
        Spinner spinner(4);
        spinner.layout({ 0, 0, 10, 1 });
        spinner.setLabel("busy");

        std::u32string row = drawRow(spinner, 10, 1, 0);
        Assert::AreEqual<uint32_t>(0x280B, row[0]);
        Assert::AreEqual(std::u32string(U"busy"), row.substr(2));
    }
};

// Ctrl+Backspace (or Alt+Backspace) deletes the word before the caret.
TEST_CLASS(WordDeleteTests)
{
public:
    TEST_METHOD(TextBoxDeletesTheLastWord)
    {
        TextBox box(2);
        box.layout({ 0, 0, 40, 1 });
        type(box, "hello big world");
        UiEvents out;

        box.onKey(keyEvent('\b', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("hello big "), box.text());

        box.onKey(keyEvent('\b', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("hello "), box.text());
        Assert::AreEqual(6, box.cursorPos());
    }

    TEST_METHOD(SpacesBeforeTheCaretGoWithTheWord)
    {
        TextBox box(2);
        box.layout({ 0, 0, 40, 1 });
        type(box, "one two   ");
        UiEvents out;

        box.onKey(keyEvent('\b', Modifier::Ctrl), out);

        Assert::AreEqual(std::string("one "), box.text());
    }

    TEST_METHOD(PunctuationIsItsOwnWord)
    {
        TextBox box(2);
        box.layout({ 0, 0, 40, 1 });
        type(box, "path/to/file.txt");
        UiEvents out;

        box.onKey(keyEvent('\b', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("path/to/file."), box.text());
        box.onKey(keyEvent('\b', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("path/to/file"), box.text());
        box.onKey(keyEvent('\b', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("path/to/"), box.text());
    }

    TEST_METHOD(OnlyTheTextBeforeTheCaretGoes)
    {
        TextBox box(2);
        box.layout({ 0, 0, 40, 1 });
        type(box, "alpha beta");
        UiEvents out;
        for (int i = 0; i < 2; ++i)
            box.onKey(keyEvent(Key::Left), out);

        box.onKey(keyEvent('\b', Modifier::Ctrl), out);

        Assert::AreEqual(std::string("alpha ta"), box.text());
        Assert::AreEqual(6, box.cursorPos());
    }

    TEST_METHOD(AltBackspaceDoesTheSame)
    {
        TextBox box(2);
        box.layout({ 0, 0, 40, 1 });
        type(box, "one two");
        UiEvents out;

        box.onKey(keyEvent('\b', Modifier::Alt), out);

        Assert::AreEqual(std::string("one "), box.text());
    }

    TEST_METHOD(PlainBackspaceStillDeletesOneChar)
    {
        TextBox box(2);
        box.layout({ 0, 0, 40, 1 });
        type(box, "one two");
        UiEvents out;

        box.onKey(keyEvent('\b'), out);

        Assert::AreEqual(std::string("one tw"), box.text());
    }

    TEST_METHOD(AtTheStartNothingHappens)
    {
        TextBox box(2);
        box.layout({ 0, 0, 40, 1 });
        UiEvents out;

        Assert::IsTrue(box.onKey(keyEvent('\b', Modifier::Ctrl), out));

        Assert::AreEqual(std::string(), box.text());
    }

    TEST_METHOD(TextAreaStopsAtALineBreak)
    {
        TextArea area(5);
        area.layout({ 0, 0, 40, 3 });
        UiEvents out;
        type(area, "first line");
        area.onKey(keyEvent('\r', Modifier::Shift), out);
        type(area, "next");

        area.onKey(keyEvent('\b', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("first line\n"), area.text());

        area.onKey(keyEvent('\b', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("first line"), area.text());

        area.onKey(keyEvent('\b', Modifier::Ctrl), out);
        Assert::AreEqual(std::string("first "), area.text());
    }

    TEST_METHOD(AccentedWordsStayWhole)
    {
        TextBox box(2);
        box.layout({ 0, 0, 40, 1 });
        UiEvents out;
        type(box, "va ");
        for (char32_t ch : std::u32string(U"perch\x00E9"))
            box.onKey(keyEvent(static_cast<int>(ch)), out);

        box.onKey(keyEvent('\b', Modifier::Ctrl), out);

        Assert::AreEqual(std::string("va "), box.text());
    }
};

// Ctrl+Left/Right jump by word; Shift with arrows, Home and End selects.
TEST_CLASS(CaretNavigationTests)
{
    static void press(Panel& panel, int key, int modifiers = Modifier::None, int times = 1)
    {
        UiEvents out;
        for (int i = 0; i < times; ++i)
            panel.onKey(keyEvent(key, modifiers), out);
    }

    static void fill(TextBox& b, const char* text)
    {
        b.layout({ 0, 0, 40, 1 });
        type(b, text);
    }

public:
    TEST_METHOD(CtrlLeftJumpsToWordStarts)
    {
        TextBox b(2);
        fill(b, "hello big world");

        press(b, Key::Left, Modifier::Ctrl);
        Assert::AreEqual(10, b.cursorPos());
        press(b, Key::Left, Modifier::Ctrl);
        Assert::AreEqual(6, b.cursorPos());
        press(b, Key::Left, Modifier::Ctrl, 2);
        Assert::AreEqual(0, b.cursorPos());
    }

    TEST_METHOD(CtrlRightJumpsToWordEnds)
    {
        TextBox b(2);
        fill(b, "hello big world");
        press(b, Key::Home);

        press(b, Key::Right, Modifier::Ctrl);
        Assert::AreEqual(5, b.cursorPos());
        press(b, Key::Right, Modifier::Ctrl);
        Assert::AreEqual(9, b.cursorPos());
        press(b, Key::Right, Modifier::Ctrl, 2);
        Assert::AreEqual(15, b.cursorPos());
    }

    TEST_METHOD(CtrlLeftStopsAtPunctuation)
    {
        TextBox b(2);
        fill(b, "path/to");

        press(b, Key::Left, Modifier::Ctrl);
        Assert::AreEqual(5, b.cursorPos());
        press(b, Key::Left, Modifier::Ctrl);
        Assert::AreEqual(4, b.cursorPos());
        press(b, Key::Left, Modifier::Ctrl);
        Assert::AreEqual(0, b.cursorPos());
    }

    TEST_METHOD(ShiftLeftSelectsAndTypingReplaces)
    {
        TextBox b(2);
        fill(b, "abcd");

        press(b, Key::Left, Modifier::Shift, 2);
        Assert::AreEqual(std::string("cd"), b.selectedText());

        type(b, "X");
        Assert::AreEqual(std::string("abX"), b.text());
        Assert::AreEqual(std::string(), b.selectedText());
    }

    TEST_METHOD(ShiftRightSelectsForward)
    {
        TextBox b(2);
        fill(b, "abcd");
        press(b, Key::Home);

        press(b, Key::Right, Modifier::Shift, 3);

        Assert::AreEqual(std::string("abc"), b.selectedText());
    }

    TEST_METHOD(ShiftHomeAndShiftEndSelectToTheEdges)
    {
        TextBox b(2);
        fill(b, "abc def");
        press(b, Key::Left, Modifier::None, 3);

        press(b, Key::Home, Modifier::Shift);
        Assert::AreEqual(std::string("abc "), b.selectedText());

        press(b, Key::End, Modifier::Shift);
        Assert::AreEqual(std::string("def"), b.selectedText());
    }

    TEST_METHOD(CtrlShiftLeftSelectsAWord)
    {
        TextBox b(2);
        fill(b, "one two");

        press(b, Key::Left, Modifier::Ctrl | Modifier::Shift);

        Assert::AreEqual(std::string("two"), b.selectedText());
    }

    TEST_METHOD(BackspaceAndDeleteRemoveTheSelection)
    {
        TextBox b(2);
        fill(b, "abcdef");
        press(b, Key::Left, Modifier::Shift, 2);
        press(b, '\b');
        Assert::AreEqual(std::string("abcd"), b.text());

        press(b, Key::Home);
        press(b, Key::Right, Modifier::Shift, 2);
        press(b, Key::Delete);
        Assert::AreEqual(std::string("cd"), b.text());
        Assert::AreEqual(0, b.cursorPos());
    }

    TEST_METHOD(PlainArrowsDropTheSelectionAtItsEdge)
    {
        TextBox b(2);
        fill(b, "abcdef");
        press(b, Key::Left, Modifier::Shift, 3);

        press(b, Key::Left);
        Assert::AreEqual(3, b.cursorPos());
        Assert::AreEqual(std::string(), b.selectedText());

        press(b, Key::Right, Modifier::Shift, 2);
        press(b, Key::Right);
        Assert::AreEqual(5, b.cursorPos());
        Assert::AreEqual(std::string(), b.selectedText());
    }

    TEST_METHOD(PasteReplacesTheSelection)
    {
        TextBox b(2);
        fill(b, "hello world");
        press(b, Key::Left, Modifier::Ctrl | Modifier::Shift);
        UiEvents out;

        b.onPaste("there", out);

        Assert::AreEqual(std::string("hello there"), b.text());
    }

    TEST_METHOD(SelectionIsDrawnHighlighted)
    {
        TextBox b(2);
        fill(b, "abcd");
        press(b, Key::Left, Modifier::Shift, 2);
        ScreenBuffer buffer;
        buffer.resize(40, 1);
        Painter painter(buffer, { 0, 0, 40, 1 });

        b.draw(painter, true);

        Assert::AreNotEqual(Theme::Selection, buffer.at(1, 0).style.bg);
        Assert::AreEqual(Theme::Selection, buffer.at(2, 0).style.bg);
        Assert::AreEqual(Theme::Selection, buffer.at(3, 0).style.bg);
        Assert::AreNotEqual(Theme::Selection, buffer.at(4, 0).style.bg);
    }

    TEST_METHOD(TextAreaShiftHomeSelectsWithinTheLine)
    {
        TextArea area(5);
        area.layout({ 0, 0, 40, 3 });
        type(area, "first");
        press(area, '\r', Modifier::Shift);
        type(area, "second");

        press(area, Key::Home, Modifier::Shift);

        Assert::AreEqual(std::string("second"), area.selectedText());
    }

    TEST_METHOD(TextAreaShiftUpExtendsAcrossLines)
    {
        TextArea area(5);
        area.layout({ 0, 0, 40, 3 });
        type(area, "first");
        press(area, '\r', Modifier::Shift);
        type(area, "second");

        press(area, Key::Up, Modifier::Shift);

        Assert::AreEqual(std::string("\nsecond"), area.selectedText());
    }

    TEST_METHOD(TextAreaCtrlLeftCrossesTheLineBreak)
    {
        TextArea area(5);
        area.layout({ 0, 0, 40, 3 });
        type(area, "ab cd");
        press(area, '\r', Modifier::Shift);
        type(area, "ef");

        press(area, Key::Left, Modifier::Ctrl);
        Assert::AreEqual(6, area.cursorPos());
        press(area, Key::Left, Modifier::Ctrl);
        Assert::AreEqual(3, area.cursorPos());
    }

    TEST_METHOD(TextAreaSubmitClearsTheSelection)
    {
        TextArea area(5);
        area.layout({ 0, 0, 40, 3 });
        type(area, "abc");
        press(area, Key::Left, Modifier::Shift);

        press(area, '\r');
        type(area, "x");

        Assert::AreEqual(std::string("x"), area.text());
        Assert::AreEqual(std::string(), area.selectedText());
    }
};
