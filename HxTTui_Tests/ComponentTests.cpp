#include "TestHelpers.h"
#include <chrono>
#include "Components.h"
#include "Ui.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    ScreenBuffer drawn(const Panel& panel, int width, int height, bool focused = true)
    {
        ScreenBuffer buffer;
        buffer.resize(width, height);
        Painter painter(buffer, { 0, 0, width, height });
        panel.draw(painter, focused);
        return buffer;
    }

    std::u32string row(const Panel& panel, int width, int height, int y, bool focused = true)
    {
        return trimRight(drawn(panel, width, height, focused).row(y));
    }

    void send(Panel& panel, const char* keys, UiEvents& out)
    {
        for (const char* c = keys; *c; ++c)
            panel.onKey(keyEvent(*c), out);
    }

    MessageView* addMessage(Ui& ui, long parent, const char* label, const char* text)
    {
        MessageView* message = ui.create<MessageView>(parent);
        message->label = Utf8::decode(label);
        message->setText(text);
        return message;
    }
}

TEST_CLASS(ScrollViewTests)
{
public:
    struct CountedText : TextView {
        using TextView::TextView;
        static inline int layouts = 0;
        void layout(const Rect& r) override { ++layouts; TextView::layout(r); }
    };

    // Each key typed redraws the chat: cards far off screen only take their place, the inside of
    // each isn't laid out again (a long chat took ~150 ms a key).
    TEST_METHOD(ChildrenOffScreenAreNotLaidOutInside)
    {
        Ui ui;
        ui.resize(30, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        for (int i = 0; i < 50; ++i) {
            MessageView* message = addMessage(ui, scroll->id(), "agent", "");
            ui.create<CountedText>(message->id())->setText("card");
        }
        ui.render();
        CountedText::layouts = 0;

        ui.markDirty();
        ui.render();

        Assert::IsTrue(CountedText::layouts <= 10, std::to_wstring(CountedText::layouts).c_str());
    }

    struct CountedMeasure : TextView {
        using TextView::TextView;
        static inline int measures = 0;
        int measure(int width) const override { ++measures; return TextView::measure(width); }
    };

    // A frame doesn't measure the whole chat again: a message keeps its height until something in it changes.
    TEST_METHOD(AMessageThatDidNotChangeIsNotMeasuredAgain)
    {
        Ui ui;
        ui.resize(30, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        for (int i = 0; i < 50; ++i) {
            MessageView* message = addMessage(ui, scroll->id(), "agent", "");
            ui.create<CountedMeasure>(message->id())->setText("card");
        }
        ui.render();
        CountedMeasure::measures = 0;

        ui.markDirty();
        ui.render();

        Assert::IsTrue(CountedMeasure::measures <= 10, std::to_wstring(CountedMeasure::measures).c_str());
    }

    // The chat fits its content, so its parent measures it each frame: at the width its messages
    // are laid out at (the scrollbar's column off), or each frame measured them all at two widths.
    TEST_METHOD(AFittedChatWithAScrollbarKeepsItsMessagesHeights)
    {
        Ui ui;
        ui.resize(30, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        scroll->fixedSize = Panel::FitContent;
        scroll->shrinks = true;
        for (int i = 0; i < 50; ++i) {
            MessageView* message = addMessage(ui, scroll->id(), "agent", "");
            ui.create<CountedMeasure>(message->id())->setText("card");
        }
        ui.create<TextArea>(Ui::RootId)->fixedSize = 1;
        ui.render();
        ui.markDirty();
        ui.render();
        CountedMeasure::measures = 0;

        ui.markDirty();
        ui.render();

        Assert::IsTrue(CountedMeasure::measures <= 10, std::to_wstring(CountedMeasure::measures).c_str());
    }

    TEST_METHOD(ChangesInAMessageOffScreenStillChangeItsHeight)
    {
        Ui ui;
        ui.resize(30, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        MessageView* first = addMessage(ui, scroll->id(), "agent", "");
        TextView* text = ui.create<TextView>(first->id());
        text->setText("one");
        Expander* box = ui.create<Expander>(first->id());
        box->title = U"box";
        ui.create<TextView>(box->id())->setText("inside");
        for (int i = 0; i < 50; ++i)
            addMessage(ui, scroll->id(), "agent", "line");
        ui.render();
        int height = scroll->contentHeight();

        text->append("\ntwo");
        ui.markDirty();
        ui.render();
        Assert::AreEqual(height + 1, scroll->contentHeight());

        box->setExpanded(true);
        ui.markDirty();
        ui.render();
        Assert::AreEqual(height + 2, scroll->contentHeight());

        ui.create<TextView>(first->id())->setText("new");
        ui.markDirty();
        ui.render();
        Assert::AreEqual(height + 3, scroll->contentHeight());
    }

    // One answer can hold hundreds of cards: those off screen inside it aren't laid out either.
    TEST_METHOD(CardsOffScreenInsideAMessageAreNotLaidOut)
    {
        Ui ui;
        ui.resize(30, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        MessageView* message = addMessage(ui, scroll->id(), "agent", "");
        for (int i = 0; i < 100; ++i)
            ui.create<CountedText>(message->id())->setText("card");
        ui.render();
        CountedText::layouts = 0;

        ui.markDirty();
        ui.render();

        Assert::IsTrue(CountedText::layouts <= 12, std::to_wstring(CountedText::layouts).c_str());
    }

    TEST_METHOD(FocusInAMessageFarAboveIsScrolledTo)
    {
        Ui ui;
        ui.resize(30, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        TextArea* field = nullptr;
        for (int i = 0; i < 50; ++i) {
            MessageView* message = addMessage(ui, scroll->id(), "agent", "");
            TextArea* area = ui.create<TextArea>(message->id());
            area->fixedSize = 1;
            if (i == 3)
                field = area;
        }
        ui.render();

        ui.setFocus(field);
        ui.render();

        Assert::IsTrue(field->rect().y >= 0 && field->rect().y < 10, std::to_wstring(field->rect().y).c_str());
    }

    TEST_METHOD(AnArrowReachesAFieldInAMessageOffScreen)
    {
        Ui ui;
        ui.resize(30, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        scroll->canFocus = false;
        MessageView* first = addMessage(ui, scroll->id(), "agent", "");
        first->canFocus = false;
        TextArea* above = ui.create<TextArea>(first->id());
        above->fixedSize = 1;
        for (int i = 0; i < 50; ++i)
            addMessage(ui, scroll->id(), "agent", "line")->canFocus = false;
        TextArea* prompt = ui.create<TextArea>(Ui::RootId);
        prompt->fixedSize = 1;
        ui.render();
        ui.setFocus(prompt);
        ui.render();

        Assert::IsTrue(ui.focusToward(Key::Up));
        Assert::IsTrue(ui.focus() == above);
    }

    TEST_METHOD(StacksChildrenAsTallAsTheirContent)
    {
        Ui ui;
        ui.resize(20, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        MessageView* first = addMessage(ui, scroll->id(), "you", "hi");
        TextView* second = ui.create<TextView>(scroll->id());
        second->setText("a\nb\nc");
        ui.render();

        Assert::IsTrue(Rect{ 0, 0, 20, 2 } == first->rect());
        Assert::IsTrue(Rect{ 0, 2, 20, 3 } == second->rect());
        Assert::AreEqual(5, scroll->contentHeight());
    }

    TEST_METHOD(GapSeparatesChildren)
    {
        Ui ui;
        ui.resize(20, 10);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        scroll->gap = 1;
        addMessage(ui, scroll->id(), "a", "1");
        MessageView* second = addMessage(ui, scroll->id(), "b", "2");
        ui.render();

        Assert::AreEqual(3, second->rect().y);
    }

    TEST_METHOD(FollowsTheBottomAndShowsAScrollbar)
    {
        Ui ui;
        ui.resize(20, 5);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        MessageView* last = nullptr;
        for (int i = 0; i < 10; ++i)
            last = addMessage(ui, scroll->id(), "agent", "line");
        ui.render();

        Assert::AreEqual(15, scroll->scrollTop());
        Assert::AreEqual(3, last->rect().y);
        Assert::AreEqual(19, last->rect().width);
        Assert::AreEqual<uint32_t>(0x2503, ui.screen().at(19, 4).ch);  // thumb at the bottom
    }

    // The scrollbar takes the mouse: a click jumps there, a drag moves the thumb, and neither selects text.
    TEST_METHOD(ClickingTheScrollbarJumpsThere)
    {
        Ui ui;
        ui.resize(20, 5);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        for (int i = 0; i < 10; ++i)
            addMessage(ui, scroll->id(), "agent", "line");
        ui.render();

        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::Left, 19, 0), out);
        ui.render();
        Assert::AreEqual(0, scroll->scrollTop());

        ui.dispatch(mouseEvent(MouseButton::Left, 19, 0, MouseAction::Release), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 19, 4), out);
        ui.render();
        Assert::AreEqual(15, scroll->scrollTop());
    }

    TEST_METHOD(DraggingTheThumbScrolls)
    {
        Ui ui;
        ui.resize(20, 5);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        for (int i = 0; i < 10; ++i)
            addMessage(ui, scroll->id(), "agent", "line");
        ui.render();

        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::Left, 19, 4), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 19, 2, MouseAction::Drag), out);
        ui.render();
        Assert::AreEqual(8, scroll->scrollTop());
        Assert::AreEqual<uint32_t>(0x2503, ui.screen().at(19, 2).ch);
        // Off the bar, the drag still moves it, up to the top.
        ui.dispatch(mouseEvent(MouseButton::Left, 3, -2, MouseAction::Drag), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 3, -2, MouseAction::Release), out);
        ui.render();
        Assert::AreEqual(0, scroll->scrollTop());
        Assert::IsFalse(ui.hasSelection());

        // Once let go, a drag over the messages selects text again.
        ui.dispatch(mouseEvent(MouseButton::Left, 2, 1), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 8, 1, MouseAction::Drag), out);
        Assert::IsTrue(ui.hasSelection());
        Assert::AreEqual(0, scroll->scrollTop());
    }

    // The thumb stays where it was grabbed: a press on it moves nothing, a drag keeps that spot under the mouse.
    TEST_METHOD(TheThumbMovesWithTheMouseFromWhereItWasGrabbed)
    {
        Ui ui;
        ui.resize(20, 5);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        for (int i = 0; i < 4; ++i)
            addMessage(ui, scroll->id(), "agent", "line");
        ui.render();
        // 8 rows in 5: a 3 row thumb on rows 2 to 4.
        Assert::AreEqual(3, scroll->scrollTop());

        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::Left, 19, 2), out);
        ui.render();
        Assert::AreEqual(3, scroll->scrollTop());

        ui.dispatch(mouseEvent(MouseButton::Left, 19, 1, MouseAction::Drag), out);
        ui.render();
        Assert::AreEqual(2, scroll->scrollTop());
        // The row grabbed is under the mouse.
        Assert::AreEqual<uint32_t>(0x2502, ui.screen().at(19, 0).ch);
        Assert::AreEqual<uint32_t>(0x2503, ui.screen().at(19, 1).ch);

        ui.dispatch(mouseEvent(MouseButton::Left, 19, 0, MouseAction::Drag), out);
        ui.render();
        Assert::AreEqual(0, scroll->scrollTop());
    }

    TEST_METHOD(ScrollingUpStopsFollowing)
    {
        Ui ui;
        ui.resize(20, 5);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        for (int i = 0; i < 10; ++i)
            addMessage(ui, scroll->id(), "agent", "line");
        ui.render();

        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::WheelUp, 5, 2), out);
        ui.render();
        Assert::AreEqual(12, scroll->scrollTop());

        addMessage(ui, scroll->id(), "agent", "more");
        ui.render();
        Assert::AreEqual(12, scroll->scrollTop());
    }

    // The wheel over a message that has nothing to scroll reaches the scroll view.
    TEST_METHOD(WheelOverAMessageScrollsTheView)
    {
        Ui ui;
        ui.resize(20, 5);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        for (int i = 0; i < 10; ++i)
            addMessage(ui, scroll->id(), "agent", "line");
        ui.render();

        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::WheelUp, 5, 2), out);

        Assert::AreEqual<size_t>(0, out.size());
        ui.render();
        Assert::AreEqual(12, scroll->scrollTop());
    }

    // An answer the way the app builds it: a label, a folded thinking box, then the text as a child.
    TEST_METHOD(WheelOverAnAnswerScrollsTheView)
    {
        Ui ui;
        ui.resize(40, 8);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        scroll->gap = 1;
        addMessage(ui, scroll->id(), "you", "hi");
        MessageView* answer = ui.create<MessageView>(scroll->id());
        answer->label = U"model";
        Expander* thinking = ui.create<Expander>(answer->id());
        thinking->title = U"Thought for 2s";
        ui.create<TextView>(thinking->id())->setText("hmm");
        TextView* text = ui.create<TextView>(answer->id());
        text->setMarkdown(true);
        std::string body;
        for (int i = 0; i < 30; ++i)
            body += "Line " + std::to_string(i) + " of a long answer.\n\n";
        body += "```cpp\nint main() { return 0; }\n```\n";
        text->setText(body);
        ui.render();
        int bottom = scroll->scrollTop();

        UiEvents out;
        for (int y = 0; y < 8; ++y) {
            ui.dispatch(mouseEvent(MouseButton::WheelUp, 10, y), out);
            ui.render();
        }

        Assert::AreEqual(bottom - 8 * 3, scroll->scrollTop());
    }

    TEST_METHOD(FocusingAChildScrollsItIntoView)
    {
        Ui ui;
        ui.resize(30, 5);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        ChoiceList* question = ui.create<ChoiceList>(scroll->id());
        question->addOption("yes");
        question->addOption("no");
        for (int i = 0; i < 10; ++i)
            addMessage(ui, scroll->id(), "agent", "line");
        ui.render();
        Assert::IsTrue(question->rect().y < 0);

        ui.setFocus(question);
        ui.render();

        Assert::AreEqual(0, question->rect().y);
        Assert::AreEqual(std::u32string(U"( ) yes"), ui.screen().row(0).substr(0, 7));
    }

    TEST_METHOD(KeysScrollWhenFocused)
    {
        Ui ui;
        ui.resize(20, 5);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        for (int i = 0; i < 10; ++i)
            addMessage(ui, scroll->id(), "agent", "line");
        ui.setFocus(scroll);
        ui.render();

        UiEvents out;
        ui.dispatch(keyEvent(Key::Home), out);
        ui.render();
        Assert::AreEqual(0, scroll->scrollTop());

        ui.dispatch(keyEvent(Key::End), out);
        ui.render();
        Assert::AreEqual(15, scroll->scrollTop());
    }
};

TEST_CLASS(MessageViewTests)
{
public:
    struct CountedCard : TextView {
        using TextView::TextView;
        static inline int measures = 0;
        int measure(int width) const override { ++measures; return TextView::measure(width); }
    };

    // A message measures each card at most once (it did 2 or 3 times).
    TEST_METHOD(MeasuringAMessageMeasuresEachCardOnce)
    {
        for (const char* text : { "", "the answer" }) {
            Ui ui;
            MessageView* message = addMessage(ui, Ui::RootId, "agent", text);
            ui.create<CountedCard>(message->id())->setText("card");
            int before = message->measure(30);
            CountedCard::measures = 0;

            int height = message->measure(30);

            Assert::IsTrue(CountedCard::measures <= 1);
            Assert::AreEqual(before, height);
        }
    }

    TEST_METHOD(DrawsBarLabelAndIndentedMarkdown)
    {
        MessageView message(2);
        message.label = U"agent";
        message.accent = 0x112233;
        message.setText("**done**");
        message.layout({ 0, 0, 20, message.measure(20) });

        ScreenBuffer screen = drawn(message, 20, 2);

        Assert::AreEqual(2, message.measure(20));
        Assert::AreEqual<uint32_t>(0x258E, screen.at(0, 0).ch);
        Assert::AreEqual<uint32_t>(0x258E, screen.at(0, 1).ch);
        Assert::AreEqual(0x112233, screen.at(0, 1).style.fg);
        Assert::AreEqual(std::u32string(U"agent"), trimRight(screen.row(0)).substr(2));
        Assert::AreEqual(std::u32string(U"done"), trimRight(screen.row(1)).substr(2));
        Assert::IsTrue(screen.at(2, 1).style.attrs & Attr::Bold);
    }

    // A mark ("> " for the user, a dot for the model) on the first row instead of a bar on all of them.
    TEST_METHOD(AMarkShowsOnTheFirstRowOnly)
    {
        MessageView message(2);
        message.mark = U"\x25CF";
        message.accent = 0x112233;
        message.setText("one\ntwo");
        message.layout({ 0, 0, 20, message.measure(20) });

        ScreenBuffer screen = drawn(message, 20, 2);

        Assert::AreEqual(2, message.measure(20));
        Assert::AreEqual<uint32_t>(0x25CF, screen.at(0, 0).ch);
        Assert::AreEqual(0x112233, screen.at(0, 0).style.fg);
        Assert::AreEqual<uint32_t>(U' ', screen.at(0, 1).ch);
        Assert::AreEqual(std::u32string(U"one"), trimRight(screen.row(0)).substr(2));
    }

    TEST_METHOD(IsSkippedByTab)
    {
        MessageView message(2);
        Assert::IsFalse(message.focusable());
    }

    // Children (a thinking box, tool cards) sit under the label and above the text, inside the bar.
    TEST_METHOD(ChildrenSitBetweenLabelAndText)
    {
        Ui ui;
        ui.resize(30, 6);
        MessageView* message = addMessage(ui, Ui::RootId, "agent", "answer");
        message->fixedSize = Panel::FitContent;
        TextView* thinking = ui.create<TextView>(message->id());
        thinking->setText("think");
        ui.render();

        Assert::AreEqual(3, message->measure(30));
        Assert::AreEqual(std::u32string(U"\x258E agent"), trimRight(ui.screen().row(0)));
        Assert::AreEqual(std::u32string(U"\x258E think"), trimRight(ui.screen().row(1)));
        Assert::AreEqual(std::u32string(U"\x258E answer"), trimRight(ui.screen().row(2)));
        Assert::AreEqual(std::u32string(), trimRight(ui.screen().row(3)));
    }

    TEST_METHOD(HiddenChildTakesNoRow)
    {
        Ui ui;
        ui.resize(30, 6);
        MessageView* message = addMessage(ui, Ui::RootId, "agent", "answer");
        message->fixedSize = Panel::FitContent;
        TextView* thinking = ui.create<TextView>(message->id());
        thinking->setText("think");
        thinking->visible = false;
        ui.render();

        Assert::AreEqual(2, message->measure(30));
        Assert::AreEqual(std::u32string(U"\x258E answer"), trimRight(ui.screen().row(1)));
    }

    TEST_METHOD(ChildrenWithoutTextLeaveNoEmptyRow)
    {
        Ui ui;
        ui.resize(30, 6);
        MessageView* message = addMessage(ui, Ui::RootId, "agent", "");
        TextView* thinking = ui.create<TextView>(message->id());
        thinking->setText("think");

        Assert::AreEqual(2, message->measure(30));
    }
};

TEST_CLASS(ExpanderTests)
{
public:
    TEST_METHOD(ClosedShowsOnlyTheHeader)
    {
        Ui ui;
        ui.resize(20, 6);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        Expander* tool = ui.create<Expander>(scroll->id());
        tool->title = U"read_file";
        TextView* output = ui.create<TextView>(tool->id());
        output->setText("contents");
        ui.render();

        Assert::AreEqual(1, tool->rect().height);
        Assert::AreEqual<uint32_t>(0x25B8, ui.screen().at(0, 0).ch);
        Assert::AreEqual(std::u32string::npos, ui.screen().row(1).find(U"contents"));
    }

    // "Ran npm test": the verb in its color, the rest plain.
    TEST_METHOD(TheTitlesFirstWordsTakeTheAccent)
    {
        Ui ui;
        ui.resize(30, 3);
        Expander* tool = ui.create<Expander>(Ui::RootId);
        tool->title = U"Ran npm test";
        tool->titleAccentChars = 3;
        tool->titleAccent = 0xAABB00;
        ui.render();

        Assert::AreEqual(0xAABB00, ui.screen().at(2, 0).style.fg);
        Assert::IsTrue(ui.screen().at(2, 0).style.attrs & Attr::Bold);
        Assert::AreNotEqual(0xAABB00, ui.screen().at(6, 0).style.fg);
        Assert::IsFalse(ui.screen().at(6, 0).style.attrs & Attr::Bold);
    }

    TEST_METHOD(EnterOpensAndRaisesToggle)
    {
        Ui ui;
        ui.resize(20, 6);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        Expander* tool = ui.create<Expander>(scroll->id());
        tool->title = U"read_file";
        TextView* output = ui.create<TextView>(tool->id());
        output->setText("contents");
        ui.setFocus(tool);
        ui.render();

        UiEvents out;
        ui.dispatch(keyEvent('\r'), out);
        ui.render();

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Toggle);
        Assert::AreEqual(1, out[0].index);
        Assert::AreEqual(2, tool->rect().height);
        Assert::AreEqual<uint32_t>(0x25BE, ui.screen().at(0, 0).ch);
        Assert::AreEqual(std::u32string(U"contents"), trimRight(ui.screen().row(1)).substr(2));
    }

    TEST_METHOD(ClickOnTheArrowToggles)
    {
        Expander tool(2);
        tool.layout({ 0, 0, 20, 3 });
        UiEvents out;

        Assert::IsTrue(tool.onMouse(mouseEvent(MouseButton::Left, 0, 0), out));
        Assert::IsTrue(tool.expanded());
        Assert::IsFalse(tool.onMouse(mouseEvent(MouseButton::Left, 0, 1), out));
        Assert::IsTrue(tool.expanded());
    }

    // Clicking the title (to select or copy it) must not fold the block open or shut.
    // A chat's blocks opt out of focus: clicking one opens it, and typing keeps going to the prompt.
    TEST_METHOD(UnfocusableBlockOpensOnClickAndLeavesTheFocus)
    {
        Ui ui;
        ui.resize(20, 6);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        scroll->canFocus = false;
        Expander* tool = ui.create<Expander>(scroll->id());
        tool->canFocus = false;
        tool->title = U"read_file";
        TextArea* prompt = ui.create<TextArea>(Ui::RootId);
        prompt->fixedSize = 1;
        ui.setFocus(prompt);
        ui.render();
        UiEvents out;

        ui.dispatch(mouseEvent(MouseButton::Left, 0, 0), out);
        ui.dispatch(keyEvent('\t'), out);

        Assert::IsTrue(tool->expanded());
        Assert::IsTrue(ui.focus() == prompt);
    }

    TEST_METHOD(ClickOnTheTitleDoesNotToggle)
    {
        Expander tool(2);
        tool.title = U"Thought for 3s";
        tool.layout({ 0, 0, 20, 3 });
        UiEvents out;

        Assert::IsFalse(tool.onMouse(mouseEvent(MouseButton::Left, 4, 0), out));
        Assert::IsFalse(tool.expanded());
        Assert::AreEqual<size_t>(0, out.size());
    }

    TEST_METHOD(ArrowTakesItsOwnColor)
    {
        Expander tool(2);
        tool.title = U"Read a.cs";
        tool.markColor = 0x87D787;
        tool.style.fg = 0x808080;
        tool.layout({ 0, 0, 20, 1 });

        ScreenBuffer buffer = drawn(tool, 20, 1, false);

        Assert::AreEqual<Color>(0x87D787, buffer.at(0, 0).style.fg);
        Assert::AreEqual<Color>(0x808080, buffer.at(2, 0).style.fg);
    }

    TEST_METHOD(LeftClosesRightOpens)
    {
        Expander tool(2);
        UiEvents out;
        Assert::IsFalse(tool.onKey(keyEvent(Key::Left), out));
        Assert::IsTrue(tool.onKey(keyEvent(Key::Right), out));
        Assert::IsTrue(tool.expanded());
        Assert::IsTrue(tool.onKey(keyEvent(Key::Left), out));
        Assert::IsFalse(tool.expanded());
    }

    // Boxed and open: the content sits in a rounded frame, indented under the title; closed, one row.
    TEST_METHOD(BoxedPutsTheContentInAFrame)
    {
        Ui ui;
        ui.resize(20, 8);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        Expander* tool = ui.create<Expander>(scroll->id());
        tool->boxed = true;
        tool->title = U"edit";
        ui.create<TextView>(tool->id())->setText("line");
        ui.render();
        Assert::AreEqual(1, tool->rect().height);

        tool->setExpanded(true);
        ui.markDirty();
        ui.render();

        Assert::AreEqual(4, tool->rect().height);
        Assert::AreEqual<uint32_t>(0x256D, ui.screen().at(2, 1).ch);
        Assert::AreEqual<uint32_t>(0x2502, ui.screen().at(2, 2).ch);
        Assert::AreEqual<uint32_t>(0x2502, ui.screen().at(19, 2).ch);
        Assert::AreEqual<uint32_t>(0x2570, ui.screen().at(2, 3).ch);
        Assert::AreEqual(std::u32string(U"line"), ui.screen().row(2).substr(4, 4));
    }

    // Each child gets the rows it needs, not an equal share: a short hint under a long command
    // doesn't take half the box (empty rows) while the command is cut.
    TEST_METHOD(AnOpenBoxStacksItsChildrenAtTheirHeights)
    {
        Ui ui;
        ui.resize(30, 30);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        Expander* tool = ui.create<Expander>(scroll->id());
        tool->boxed = true;
        tool->setExpanded(true);
        TextView* command = ui.create<TextView>(tool->id());
        command->setText("1\n2\n3\n4\n5\n6\n7\n8");
        TextView* output = ui.create<TextView>(tool->id());
        output->flex = 0;
        TextView* hint = ui.create<TextView>(tool->id());
        hint->setText("hint");
        ui.render();

        Assert::AreEqual(8, command->rect().height);
        Assert::AreEqual(1, hint->rect().height);
        Assert::AreEqual(command->rect().y + 8, hint->rect().y);
        Assert::AreEqual(12, tool->rect().height);
    }

    // A framed text with a scrollbar: the bar shows only while there's more than fits.
    TEST_METHOD(AScrollbarShowsWhileTheTextIsTallerThanItsRows)
    {
        Ui ui;
        ui.resize(20, 20);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        Expander* tool = ui.create<Expander>(scroll->id());
        tool->setExpanded(true);
        TextView* output = ui.create<TextView>(tool->id());
        output->border = true;
        output->scrollbar = true;
        output->maxSize = 5;
        output->setText("1\n2\n3\n4\n5\n6");
        ui.render();

        Rect r = output->rect();
        Assert::AreEqual(5, r.height);
        Assert::AreEqual<uint32_t>(0x256D, ui.screen().at(r.x, r.y).ch);
        int bar = r.x + r.width - 2;
        // Following the tail: the thumb is at the bottom.
        Assert::AreEqual<uint32_t>(0x2502, ui.screen().at(bar, r.y + 1).ch);
        Assert::AreEqual<uint32_t>(0x2503, ui.screen().at(bar, r.y + 3).ch);
        Assert::AreEqual(std::u32string(U"6"), ui.screen().row(r.y + 3).substr(r.x + 1, 1));

        output->setText("1\n2");
        ui.markDirty();
        ui.render();
        r = output->rect();
        Assert::AreEqual(4, r.height);
        Assert::AreEqual<uint32_t>(U' ', ui.screen().at(r.x + r.width - 2, r.y + 1).ch);
    }

    // A text with more lines than its max: that many rows, and it scrolls inside.
    TEST_METHOD(MaxSizeHoldsATextToItsRows)
    {
        Ui ui;
        ui.resize(20, 20);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        Expander* tool = ui.create<Expander>(scroll->id());
        tool->setExpanded(true);
        TextView* output = ui.create<TextView>(tool->id());
        output->maxSize = 3;
        output->setText("1\n2\n3\n4\n5\n6");
        ui.render();

        Assert::AreEqual(3, output->rect().height);
        Assert::AreEqual(4, tool->rect().height);

        output->setText("1\n2");
        ui.markDirty();
        ui.render();
        Assert::AreEqual(2, output->rect().height);
    }

    // Measured, not fixed: a narrower window wraps it to more rows.
    TEST_METHOD(AFittedTextFollowsTheWidth)
    {
        Ui ui;
        ui.resize(40, 20);
        ScrollView* scroll = ui.create<ScrollView>(Ui::RootId);
        Expander* tool = ui.create<Expander>(scroll->id());
        tool->setExpanded(true);
        TextView* output = ui.create<TextView>(tool->id());
        output->maxSize = 10;
        output->setText("one two three four");
        ui.render();
        Assert::AreEqual(1, output->rect().height);

        ui.resize(14, 20);
        ui.render();

        Assert::IsTrue(output->rect().height > 1);
    }

    TEST_METHOD(HiddenChildrenAreSkippedByTab)
    {
        Ui ui;
        ui.resize(20, 6);
        Expander* tool = ui.create<Expander>(Ui::RootId);
        TextBox* inside = ui.create<TextBox>(tool->id());
        ui.setFocus(tool);

        ui.focusNext();
        Assert::IsTrue(ui.focus() == tool);

        tool->setExpanded(true);
        ui.focusNext();
        Assert::IsTrue(ui.focus() == inside);
    }
};

TEST_CLASS(ChoiceListTests)
{
public:
    // Enter checks the option under the cursor; it never submits.
    TEST_METHOD(EnterChecksInsteadOfSubmitting)
    {
        ChoiceList choice(2);
        choice.layout({ 0, 0, 20, 3 });
        choice.addOption("Rust");
        choice.addOption("C++");
        UiEvents out;

        choice.onKey(keyEvent(' '), out);
        choice.onKey(keyEvent(Key::Down), out);
        choice.onKey(keyEvent('\r'), out);

        Assert::IsFalse(choice.checked(0));
        Assert::IsTrue(choice.checked(1));
        Assert::AreEqual<size_t>(2, out.size());
        for (const UiEvent& e : out)
            Assert::IsTrue(e.kind == UiEvent::Kind::Select);
        Assert::AreEqual(1, out[1].index);
    }

    TEST_METHOD(MultiFlipsWithSpaceOrEnter)
    {
        ChoiceList choice(2);
        choice.multi = true;
        choice.addOption("unit");
        choice.addOption("e2e");
        UiEvents out;

        choice.onKey(keyEvent('\r'), out);
        choice.onKey(keyEvent(Key::Down), out);
        choice.onKey(keyEvent(' '), out);
        choice.onKey(keyEvent('\r'), out);

        Assert::IsTrue(choice.checked(0));
        Assert::IsFalse(choice.checked(1));
    }

    TEST_METHOD(DrawsRadioButtonsAndCheckboxes)
    {
        ChoiceList single(2);
        single.layout({ 0, 0, 20, 2 });
        single.addOption("a");
        single.addOption("b");
        single.setChecked(1, true);
        Assert::AreEqual(std::u32string(U"( ) a"), row(single, 20, 2, 0));
        Assert::AreEqual(std::u32string(U"(\x2022) b"), row(single, 20, 2, 1));

        ChoiceList multi(3);
        multi.multi = true;
        multi.layout({ 0, 0, 20, 2 });
        multi.addOption("a");
        multi.setChecked(0, true);
        Assert::AreEqual(std::u32string(U"[x] a"), row(multi, 20, 2, 0));
    }

    TEST_METHOD(CustomRowShowsPlaceholderThenTypedText)
    {
        ChoiceList choice(2);
        choice.layout({ 0, 0, 30, 2 });
        choice.addOption("a");
        choice.setCustom("Other", "type here");
        Assert::AreEqual(std::u32string(U"( ) Other: type here"), row(choice, 30, 2, 1));

        UiEvents out;
        choice.onKey(keyEvent(Key::Down), out);
        send(choice, "zig", out);

        Assert::AreEqual(std::u32string(U"(\x2022) Other: zig"), row(choice, 30, 2, 1));
        Assert::IsTrue(choice.checked(1));
        int x = 0, y = 0;
        Assert::IsTrue(choice.cursor(x, y));
        Assert::AreEqual(14, x);
        Assert::AreEqual(1, y);
    }

    TEST_METHOD(EnterKeepsATypedCustomAnswerChecked)
    {
        ChoiceList choice(2);
        choice.addOption("a");
        choice.setCustom("Other", "");
        UiEvents out;
        choice.onKey(keyEvent(Key::Down), out);
        send(choice, "zig", out);
        choice.onKey(keyEvent('\r'), out);

        Assert::IsTrue(choice.checked(1));
        Assert::AreEqual(std::string("zig"), choice.customText());
        Assert::AreEqual<size_t>(0, out.size());
    }

    TEST_METHOD(EmptyCustomRowIsNoAnswer)
    {
        ChoiceList choice(2);
        choice.addOption("a");
        choice.setCustom("Other", "");
        UiEvents out;
        choice.onKey(keyEvent(Key::Down), out);

        Assert::IsTrue(choice.onKey(keyEvent('\r'), out));
        Assert::AreEqual<size_t>(0, out.size());
        Assert::IsFalse(choice.answered());
    }

    TEST_METHOD(ErasingTheCustomTextUnpicksIt)
    {
        ChoiceList choice(2);
        choice.multi = true;
        choice.addOption("a");
        choice.setCustom("Other", "");
        UiEvents out;
        choice.onKey(keyEvent(Key::Down), out);
        send(choice, "x", out);
        Assert::IsTrue(choice.checked(1));

        choice.onKey(keyEvent('\b'), out);
        Assert::IsFalse(choice.checked(1));
    }

    TEST_METHOD(TypingOnAnOptionStartsTheCustomAnswer)
    {
        ChoiceList choice(2);
        choice.addOption("a");
        choice.setCustom("Other", "");
        UiEvents out;
        send(choice, "go", out);

        Assert::AreEqual(1, choice.cursorRow());
        Assert::AreEqual(std::string("go"), choice.customText());
    }

    TEST_METHOD(DigitsPickByNumber)
    {
        ChoiceList choice(2);
        choice.addOption("a");
        choice.addOption("b");
        UiEvents out;
        choice.onKey(keyEvent('2'), out);
        Assert::IsTrue(choice.checked(1));
        Assert::AreEqual(1, choice.cursorRow());
    }

    TEST_METHOD(UpAndDownAtTheEdgesAreLeftToTheParent)
    {
        ChoiceList choice(2);
        choice.addOption("a");
        UiEvents out;
        Assert::IsFalse(choice.onKey(keyEvent(Key::Up), out));
        Assert::IsFalse(choice.onKey(keyEvent(Key::Down), out));
    }

    TEST_METHOD(ClickPicksTheRow)
    {
        ChoiceList choice(2);
        choice.layout({ 0, 0, 20, 3 });
        choice.addOption("a");
        choice.addOption("b");
        UiEvents out;
        Assert::IsTrue(choice.onMouse(mouseEvent(MouseButton::Left, 3, 1), out));
        Assert::IsTrue(choice.checked(1));
    }

    TEST_METHOD(PasteGoesIntoTheCustomRow)
    {
        ChoiceList choice(2);
        choice.addOption("a");
        choice.setCustom("Other", "");
        UiEvents out;
        Assert::IsTrue(choice.onPaste("two\nlines", out));
        Assert::AreEqual(std::string("two lines"), choice.customText());
        Assert::IsTrue(choice.checked(1));
    }

    TEST_METHOD(MeasureCountsTheCustomRow)
    {
        ChoiceList choice(2);
        choice.addOption("a");
        choice.addOption("b");
        Assert::AreEqual(2, choice.measure(20));
        choice.setCustom("Other", "");
        Assert::AreEqual(3, choice.measure(20));
        choice.border = true;
        Assert::AreEqual(5, choice.measure(20));
    }

    // Regression: End landed on an empty custom row, and Home there only moved the caret.
    TEST_METHOD(HomeAndEndOnAnEmptyCustomRowMoveTheRow)
    {
        ChoiceList choice(2);
        choice.addOption("a");
        choice.addOption("b");
        choice.setCustom("Other", "");
        UiEvents out;

        choice.onKey(keyEvent(Key::End), out);
        Assert::AreEqual(2, choice.cursorRow());
        choice.onKey(keyEvent(Key::Home), out);
        Assert::AreEqual(0, choice.cursorRow());
    }

    TEST_METHOD(HomeAndEndInCustomTextMoveTheCaret)
    {
        ChoiceList choice(2);
        choice.layout({ 0, 0, 30, 2 });
        choice.addOption("a");
        choice.setCustom("Other", "");
        UiEvents out;
        choice.onKey(keyEvent(Key::Down), out);
        send(choice, "zig", out);

        choice.onKey(keyEvent(Key::Home), out);

        Assert::AreEqual(1, choice.cursorRow());
        int x = 0, y = 0;
        choice.cursor(x, y);
        Assert::AreEqual(11, x);
    }

    ChoiceList& dropdown(ChoiceList& choice)
    {
        choice.dropdown = true;
        choice.addOption("llama3");
        choice.addOption("qwen3");
        choice.addOption("gemma");
        choice.setCustom("Other", "type one");
        choice.setChecked(1, true);
        return choice;
    }

    TEST_METHOD(ClosedDropdownShowsOnlyThePick)
    {
        ChoiceList choice(2);
        dropdown(choice);
        choice.layout({ 0, 0, 30, choice.measure(30) });

        Assert::AreEqual(1, choice.measure(30));
        Assert::AreEqual(std::u32string(U"qwen3 \x25BE"), row(choice, 30, 1, 0));
        // Arrows are left for moving between fields.
        UiEvents out;
        Assert::IsFalse(choice.onKey(keyEvent(Key::Down), out));
        Assert::IsFalse(choice.onKey(keyEvent(Key::Up), out));
    }

    TEST_METHOD(EnterOpensOnThePickAndAPickCloses)
    {
        ChoiceList choice(2);
        dropdown(choice);
        UiEvents out;

        Assert::IsTrue(choice.onKey(keyEvent('\r'), out));
        Assert::IsTrue(choice.isOpen());
        Assert::AreEqual(1, choice.cursorRow());
        Assert::AreEqual(4, choice.measure(30));

        choice.onKey(keyEvent(Key::Down), out);
        choice.onKey(keyEvent('\r'), out);

        Assert::IsFalse(choice.isOpen());
        Assert::IsTrue(choice.checked(2));
        Assert::AreEqual<size_t>(1, out.size());
    }

    // Regression: Up on the first row or Down on the last of an open dropdown went to the next field
    // (and closed the list): open, the arrows stay in it.
    TEST_METHOD(OpenDropdownKeepsTheArrowsAtItsEnds)
    {
        ChoiceList choice(2);
        dropdown(choice);
        UiEvents out;
        choice.onKey(keyEvent(''), out);

        choice.onKey(keyEvent(Key::Home), out);
        Assert::IsTrue(choice.onKey(keyEvent(Key::Up), out));
        Assert::AreEqual(0, choice.cursorRow());
        choice.onKey(keyEvent(Key::End), out);
        Assert::IsTrue(choice.onKey(keyEvent(Key::Down), out));
        Assert::AreEqual(3, choice.cursorRow());
        Assert::IsTrue(choice.isOpen());
    }

    TEST_METHOD(EscClosesWithoutChanging)
    {
        ChoiceList choice(2);
        dropdown(choice);
        UiEvents out;
        choice.onKey(keyEvent('\r'), out);
        choice.onKey(keyEvent(Key::Down), out);

        Assert::IsTrue(choice.onKey(keyEvent('\x1b'), out));

        Assert::IsFalse(choice.isOpen());
        Assert::IsTrue(choice.checked(1));
        // Closed, Esc is not ours: the app may use it to go back.
        Assert::IsFalse(choice.onKey(keyEvent('\x1b'), out));
    }

    TEST_METHOD(OpenDropdownIsCappedAndScrolls)
    {
        ChoiceList choice(2);
        choice.dropdown = true;
        choice.maxOpenRows = 3;
        for (int i = 0; i < 10; ++i)
            choice.addOption(std::string(1, char('a' + i)));
        UiEvents out;
        choice.onKey(keyEvent('\r'), out);
        Assert::AreEqual(3, choice.measure(20));

        choice.layout({ 0, 0, 20, 3 });
        for (int i = 0; i < 5; ++i)
            choice.onKey(keyEvent(Key::Down), out);

        Assert::AreEqual(std::u32string(U"( ) f"), row(choice, 20, 3, 2));
    }

    TEST_METHOD(CustomAnswerInADropdownClosesOnEnter)
    {
        ChoiceList choice(2);
        dropdown(choice);
        UiEvents out;
        choice.onKey(keyEvent('\r'), out);
        choice.onKey(keyEvent(Key::End), out);
        send(choice, "phi4", out);
        choice.onKey(keyEvent('\r'), out);

        Assert::IsFalse(choice.isOpen());
        Assert::IsTrue(choice.checked(3));
        choice.layout({ 0, 0, 30, 1 });
        Assert::AreEqual(std::u32string(U"phi4 \x25BE"), row(choice, 30, 1, 0));
    }

    TEST_METHOD(LeavingAnOpenDropdownClosesIt)
    {
        Ui ui;
        ui.resize(30, 10);
        ChoiceList* choice = ui.create<ChoiceList>(Ui::RootId);
        dropdown(*choice);
        TextBox* next = ui.create<TextBox>(Ui::RootId);
        ui.setFocus(choice);
        UiEvents out;
        ui.dispatch(keyEvent('\r'), out);
        Assert::IsTrue(choice->isOpen());

        ui.setFocus(next);

        Assert::IsFalse(choice->isOpen());
    }

    TEST_METHOD(TypingInAnOpenDropdownFiltersByContains)
    {
        ChoiceList choice(2);
        dropdown(choice);
        choice.filterable = true;
        UiEvents out;
        choice.onKey(keyEvent('\r'), out);

        send(choice, "EM", out);

        Assert::AreEqual(3, choice.measure(30));
        choice.layout({ 0, 0, 30, 3 });
        Assert::AreEqual(std::u32string(U"Filter: EM"), row(choice, 30, 3, 0));
        Assert::AreEqual(std::u32string(U"( ) gemma"), row(choice, 30, 3, 1));
        Assert::AreEqual(std::u32string(U"( ) Other: type one"), row(choice, 30, 3, 2));
        Assert::AreEqual(std::string(), choice.customText());

        choice.onKey(keyEvent('\r'), out);
        Assert::IsFalse(choice.isOpen());
        Assert::IsTrue(choice.checked(2));
    }

    TEST_METHOD(TypingOnAClosedDropdownOpensItFiltered)
    {
        ChoiceList choice(2);
        dropdown(choice);
        choice.filterable = true;
        UiEvents out;

        Assert::IsTrue(choice.onKey(keyEvent('3'), out));

        Assert::IsTrue(choice.isOpen());
        Assert::AreEqual(0, choice.cursorRow());
        choice.onKey(keyEvent(Key::Down), out);
        choice.onKey(keyEvent('\r'), out);
        Assert::IsTrue(choice.checked(1));
    }

    TEST_METHOD(BackspaceAndEscEditTheFilter)
    {
        ChoiceList choice(2);
        dropdown(choice);
        choice.filterable = true;
        UiEvents out;
        choice.onKey(keyEvent('\r'), out);
        send(choice, "gx", out);
        // Nothing matches: only the custom row is left.
        Assert::AreEqual(2, choice.measure(30));
        Assert::AreEqual(3, choice.cursorRow());

        choice.onKey(keyEvent('\b'), out);
        Assert::AreEqual(2, choice.cursorRow());

        choice.onKey(keyEvent('\x1b'), out);
        Assert::IsTrue(choice.isOpen());
        Assert::AreEqual(4, choice.measure(30));

        choice.onKey(keyEvent('\x1b'), out);
        Assert::IsFalse(choice.isOpen());
    }

    TEST_METHOD(AClickPicksTheFilteredRow)
    {
        ChoiceList choice(2);
        dropdown(choice);
        choice.filterable = true;
        UiEvents out;
        choice.onKey(keyEvent('\r'), out);
        send(choice, "ma", out);
        choice.layout({ 0, 0, 30, choice.measure(30) });

        // Row 0 is the filter, then llama3 and gemma.
        choice.onMouse(mouseEvent(MouseButton::Left, 2, 2), out);

        Assert::IsTrue(choice.checked(2));
        Assert::IsFalse(choice.isOpen());
    }

    TEST_METHOD(TheFilterStartsEmptyOnEveryOpen)
    {
        ChoiceList choice(2);
        dropdown(choice);
        choice.filterable = true;
        UiEvents out;
        choice.onKey(keyEvent('\r'), out);
        send(choice, "gem", out);
        choice.setOpen(false);

        choice.setOpen(true);

        Assert::AreEqual(4, choice.measure(30));
        Assert::AreEqual(1, choice.cursorRow());
    }
};

TEST_CLASS(ButtonRowTests)
{
public:
    TEST_METHOD(DrawsButtonsInARow)
    {
        ButtonRow buttons(2);
        buttons.layout({ 0, 0, 30, 1 });
        buttons.addItem("Yes");
        buttons.addItem("No");
        Assert::AreEqual(std::u32string(U"[ Yes ]  [ No ]"), row(buttons, 30, 1, 0));
        Assert::AreEqual(Theme::Selection, drawn(buttons, 30, 1).at(0, 0).style.bg);
    }

    TEST_METHOD(RightThenEnterActivatesTheSecond)
    {
        ButtonRow buttons(2);
        buttons.addItem("Yes");
        buttons.addItem("No");
        UiEvents out;
        buttons.onKey(keyEvent(Key::Right), out);
        buttons.onKey(keyEvent('\r'), out);

        Assert::AreEqual<size_t>(2, out.size());
        Assert::IsTrue(out[1].kind == UiEvent::Kind::Activate);
        Assert::AreEqual(1, out[1].index);
    }

    TEST_METHOD(FirstLetterActivates)
    {
        ButtonRow buttons(2);
        buttons.addItem("Yes");
        buttons.addItem("No");
        UiEvents out;
        Assert::IsTrue(buttons.onKey(keyEvent('n'), out));
        Assert::IsTrue(out.back().kind == UiEvent::Kind::Activate);
        Assert::AreEqual(1, out.back().index);
        Assert::IsFalse(buttons.onKey(keyEvent('q'), out));
    }

    TEST_METHOD(ClickActivatesTheButtonUnderTheMouse)
    {
        ButtonRow buttons(2);
        buttons.layout({ 0, 0, 30, 1 });
        buttons.addItem("Yes");
        buttons.addItem("No");
        UiEvents out;
        Assert::IsTrue(buttons.onMouse(mouseEvent(MouseButton::Left, 10, 0), out));
        Assert::AreEqual(1, out.back().index);
        Assert::IsFalse(buttons.onMouse(mouseEvent(MouseButton::Left, 7, 0), out));  // the gap
    }
};

TEST_CLASS(TabBarTests)
{
public:
    TEST_METHOD(DrawsTabsWithSeparators)
    {
        TabBar tabs(2);
        tabs.layout({ 0, 0, 30, 1 });
        tabs.addItem("one");
        tabs.addItem("two");
        ScreenBuffer screen = drawn(tabs, 30, 1);

        Assert::AreEqual(std::u32string(U" one \x2502 two"), trimRight(screen.row(0)));
        Assert::IsTrue(screen.at(1, 0).style.attrs & Attr::Underline);
        Assert::IsTrue(screen.at(7, 0).style.attrs & Attr::Dim);
    }

    TEST_METHOD(ArrowsAndClicksSwitchTabs)
    {
        TabBar tabs(2);
        tabs.layout({ 0, 0, 30, 1 });
        tabs.addItem("one");
        tabs.addItem("two");
        UiEvents out;

        tabs.onKey(keyEvent(Key::Right), out);
        Assert::AreEqual(1, tabs.selected());
        Assert::IsTrue(out.back().kind == UiEvent::Kind::Select);

        tabs.onMouse(mouseEvent(MouseButton::Left, 2, 0), out);
        Assert::AreEqual(0, tabs.selected());
    }
};

TEST_CLASS(ProgressBarTests)
{
public:
    TEST_METHOD(FillsThenShowsPercentAndLabel)
    {
        ProgressBar bar(2);
        bar.layout({ 0, 0, 18, 1 });
        bar.setValue(0.5);
        bar.setLabel("tests");
        // " 50% tests" takes 10 columns, the bar the other 8.
        std::u32string expected(4, U'\x2588');
        expected += std::u32string(4, U'\x2591');
        expected += U" 50% tests";

        Assert::AreEqual(expected, row(bar, 18, 1, 0));
    }

    TEST_METHOD(PartialCellsUseEighthBlocks)
    {
        ProgressBar bar(2);
        bar.layout({ 0, 0, 9, 1 });
        bar.setValue(0.25);  // " 25%" leaves 5 cells: 10 eighths, so one full and a quarter
        ScreenBuffer screen = drawn(bar, 9, 1);
        Assert::AreEqual<uint32_t>(0x2588, screen.at(0, 0).ch);
        Assert::AreEqual<uint32_t>(0x258E, screen.at(1, 0).ch);
    }

    TEST_METHOD(ValueIsClamped)
    {
        ProgressBar bar(2);
        bar.setValue(3);
        Assert::AreEqual(1.0, bar.value());
        bar.setValue(-1);
        Assert::AreEqual(0.0, bar.value());
    }
};

TEST_CLASS(DiffViewTests)
{
public:
    TEST_METHOD(NumbersAndColorsTheLines)
    {
        TextView view(2);
        view.layout({ 0, 0, 30, 5 });
        view.setDiff("@@ -10,2 +10,2 @@\n context\n-old\n+new\n");
        ScreenBuffer screen = drawn(view, 30, 5);

        Assert::AreEqual(std::u32string(U"     @@ -10,2 +10,2 @@"), trimRight(screen.row(0)));
        Assert::AreEqual(std::u32string(U"  10  context"), trimRight(screen.row(1)));
        Assert::AreEqual(std::u32string(U"  11 -old"), trimRight(screen.row(2)));
        Assert::AreEqual(std::u32string(U"  11 +new"), trimRight(screen.row(3)));
        Assert::AreEqual(Theme::DiffRemoved, screen.at(5, 2).style.fg);
        Assert::AreEqual(Theme::DiffAdded, screen.at(5, 3).style.fg);
        Assert::AreEqual(Theme::DiffGutter, screen.at(2, 3).style.fg);
        Assert::AreEqual(Theme::DiffHunk, screen.at(5, 0).style.fg);
    }

    TEST_METHOD(DiffReplacesMarkdown)
    {
        TextView view(2);
        view.setMarkdown(true);
        view.setDiff("+**x**");
        Assert::IsFalse(view.markdown());
    }
};

TEST_CLASS(FilterTests)
{
public:
    static void fill(ListView& list)
    {
        for (const char* item : { "Endpoint", "Theme", "Keys", "About" })
            list.addItem(item);
        list.select(0);
    }

    TEST_METHOD(ListsDoNotFilterUnlessAsked)
    {
        ListView list(2);
        fill(list);
        UiEvents out;

        Assert::IsFalse(list.onKey(keyEvent('e'), out));
        Assert::AreEqual(4, list.measure(20));
    }

    TEST_METHOD(TypingFiltersAListAndKeepsTheIndices)
    {
        ListView list(2);
        list.filterable = true;
        fill(list);
        UiEvents out;

        // Only "Keys" contains "ey", whatever the case.
        send(list, "Ey", out);

        Assert::AreEqual(std::u32string(U"Ey"), list.filterText());
        Assert::AreEqual(2, list.measure(20));
        list.layout({ 0, 0, 20, 2 });
        Assert::AreEqual(std::u32string(U"Filter: Ey"), row(list, 20, 2, 0));
        Assert::AreEqual(std::u32string(U"Keys"), row(list, 20, 2, 1));
        Assert::AreEqual(2, list.selected());

        out.clear();
        list.onKey(keyEvent('\r'), out);
        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Activate);
        Assert::AreEqual(2, out[0].index);
    }

    TEST_METHOD(ArrowsSkipFilteredOutItems)
    {
        ListView list(2);
        list.filterable = true;
        fill(list);
        UiEvents out;
        send(list, "o", out);

        Assert::AreEqual(0, list.selected());
        list.onKey(keyEvent(Key::Down), out);
        Assert::AreEqual(3, list.selected());
        list.onKey(keyEvent(Key::Down), out);
        Assert::AreEqual(3, list.selected());
    }

    TEST_METHOD(EscClearsTheFilterThenIsNotOurs)
    {
        ListView list(2);
        list.filterable = true;
        fill(list);
        UiEvents out;
        send(list, "zz", out);
        // Just the filter line.
        Assert::AreEqual(1, list.measure(20));

        list.onKey(keyEvent('\b'), out);
        Assert::AreEqual(std::u32string(U"z"), list.filterText());
        Assert::IsTrue(list.onKey(keyEvent('\x1b'), out));
        Assert::AreEqual(std::u32string(), list.filterText());
        Assert::IsFalse(list.onKey(keyEvent('\x1b'), out));
    }

    TEST_METHOD(NoMatchesOpensNothing)
    {
        ListView list(2);
        list.filterable = true;
        fill(list);
        UiEvents out;
        send(list, "zz", out);
        out.clear();

        Assert::IsTrue(list.onKey(keyEvent('\r'), out));
        Assert::AreEqual<size_t>(0, out.size());
        list.layout({ 0, 0, 20, 2 });
        Assert::AreEqual(std::u32string(U"(no matches)"), row(list, 20, 2, 1));
    }

    TEST_METHOD(AClickPicksTheShownItem)
    {
        ListView list(2);
        list.filterable = true;
        fill(list);
        UiEvents out;
        send(list, "ou", out);
        list.layout({ 0, 0, 20, 3 });

        // Row 0 is the filter; About is the only match.
        list.onMouse(mouseEvent(MouseButton::Left, 1, 1), out);

        Assert::AreEqual(3, list.selected());
    }

    TEST_METHOD(DropdownsDoNotFilterUnlessAsked)
    {
        ChoiceList choice(2);
        choice.dropdown = true;
        choice.addOption("llama3");
        choice.addOption("gemma");
        choice.setCustom("Other", "type one");
        UiEvents out;
        choice.onKey(keyEvent('\r'), out);

        send(choice, "em", out);

        // As before: typing starts the custom answer.
        Assert::AreEqual(std::string("em"), choice.customText());
        Assert::AreEqual(3, choice.measure(30));
    }
};

TEST_CLASS(BigChatTests)
{
public:
    // Regression: a long chat took ~400 ms a frame (each key typed in the prompt): the scroll view
    // measured it at two widths each frame, and texts keep their wrapping for one, so the whole chat
    // was wrapped twice. Measured as the last frame had it, it's ~10 ms (Debug).
    TEST_METHOD(ARedrawOfABigChatIsQuick)
    {
        Ui ui;
        ui.resize(180, 50);
        ScrollView* log = ui.create<ScrollView>(Ui::RootId);
        log->flex = 1;
        std::string body;
        for (int i = 0; i < 30; ++i)
            body += "Some **markdown** text with `code` and words that wrap around the line at some point, line " + std::to_string(i) + "\n";
        std::string output;
        for (int i = 0; i < 300; ++i)
            output += "output line " + std::to_string(i) + " with some more text\n";
        for (int m = 0; m < 200; ++m) {
            MessageView* message = ui.create<MessageView>(log->id());
            for (int t = 0; t < 4; ++t) {
                Expander* tool = ui.create<Expander>(message->id());
                tool->boxed = true;
                tool->title = U"tool";
                tool->setExpanded(t == 0);
                TextView* text = ui.create<TextView>(tool->id());
                text->border = true;
                text->scrollbar = true;
                text->maxSize = 14;
                text->setText(output);
            }
            message->setText(body);
        }
        TextArea* prompt = ui.create<TextArea>(Ui::RootId);
        prompt->fixedSize = 3;
        ui.render();

        auto start = std::chrono::steady_clock::now();
        const int frames = 20;
        for (int i = 0; i < frames; ++i) {
            ui.markDirty();
            ui.render();
        }
        double ms = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count() / frames;
        Logger::WriteMessage(("ms per redraw: " + std::to_string(ms) + "\n").c_str());
        Assert::IsTrue(ms < 50, (L"ms per redraw: " + std::to_wstring(ms)).c_str());
    }
};
