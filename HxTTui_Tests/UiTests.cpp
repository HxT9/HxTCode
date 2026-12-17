#include "TestHelpers.h"
#include "Ui.h"
#include "Components.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    // The agent CLI shape: chat log, prompt box, status line.
    struct ChatLayout {
        Ui ui;
        TextView* chat;
        TextBox* prompt;
        TextView* status;

        ChatLayout(int width = 30, int height = 10)
        {
            ui.resize(width, height);
            chat = ui.create<TextView>(Ui::RootId);
            chat->border = true;
            prompt = ui.create<TextBox>(Ui::RootId);
            prompt->border = true;
            prompt->fixedSize = 3;
            status = ui.create<TextView>(Ui::RootId);
            status->fixedSize = 1;
            status->canFocus = false;
            ui.setFocus(prompt);
            ui.render();
        }

        UiEvents send(const TerminalEvent& event)
        {
            UiEvents out;
            ui.dispatch(event, out);
            ui.render();
            return out;
        }

        void type(const char* text)
        {
            for (const char* c = text; *c; ++c)
                send(keyEvent(*c));
        }

        std::u32string row(int y) const { return trimRight(ui.screen().row(y)); }
    };
}

TEST_CLASS(UiTests)
{
public:
    TEST_METHOD(CreateUnderMissingParentFails)
    {
        Ui ui;
        Assert::IsNull(ui.create<TextBox>(999));
    }

    TEST_METHOD(CreatedPanelsAreFindableWithUniqueIds)
    {
        Ui ui;
        TextBox* a = ui.create<TextBox>(Ui::RootId);
        TextView* b = ui.create<TextView>(Ui::RootId);

        Assert::AreNotEqual(a->id(), b->id());
        Assert::IsTrue(ui.find(a->id()) == a);
        Assert::IsTrue(ui.find(b->id()) == b);
    }

    TEST_METHOD(TabCyclesFocusSkippingUnfocusable)
    {
        ChatLayout t;

        t.send(keyEvent('\t'));
        Assert::IsTrue(t.ui.focus() == t.chat);

        t.send(keyEvent('\t'));
        Assert::IsTrue(t.ui.focus() == t.prompt);

        t.send(keyEvent('\t', Modifier::Shift));
        Assert::IsTrue(t.ui.focus() == t.chat);
    }

    // A panel that wants Shift+Tab (the prompt cycling modes) gets it as a key; Tab still moves on.
    TEST_METHOD(ShiftTabReachesTheAppWhenThePanelAsks)
    {
        ChatLayout t;
        t.prompt->shiftTabToApp = true;

        auto out = t.send(keyEvent('\t', Modifier::Shift));
        Assert::IsTrue(t.ui.focus() == t.prompt);
        Assert::AreEqual<size_t>(1, out.size());
        Assert::AreEqual(static_cast<int>('\t'), out[0].terminal.key);
        Assert::AreEqual(static_cast<int>(Modifier::Shift), out[0].terminal.modifiers);
        Assert::AreEqual(t.prompt->id(), out[0].source);

        t.send(keyEvent('\t'));
        Assert::IsTrue(t.ui.focus() == t.chat);
    }

    TEST_METHOD(ClickFocusesWidgetUnderMouse)
    {
        ChatLayout t;

        auto out = t.send(mouseEvent(MouseButton::Left, 3, 2));

        Assert::IsTrue(t.ui.focus() == t.chat);
        Assert::AreEqual<size_t>(1, out.size());
        Assert::AreEqual(t.chat->id(), out[0].source);
    }

    TEST_METHOD(UnhandledKeyReachesAppWithFocusedSource)
    {
        ChatLayout t;

        auto out = t.send(keyEvent(0x03));

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Terminal);
        Assert::AreEqual(0x03, out[0].terminal.key);
        Assert::AreEqual(t.prompt->id(), out[0].source);
    }

    TEST_METHOD(HandledKeyIsNotForwarded)
    {
        ChatLayout t;
        Assert::AreEqual<size_t>(0, t.send(keyEvent('x')).size());
    }

    TEST_METHOD(ResizeRelaysOutAndForwards)
    {
        ChatLayout t;

        auto out = t.send(resizeEvent(40, 12));

        Assert::AreEqual<size_t>(1, out.size());
        Assert::AreEqual(40, t.ui.screen().width());
        Assert::AreEqual(40, t.prompt->rect().width);
        Assert::AreEqual(8, t.prompt->rect().y);
    }

    TEST_METHOD(RenderIsEmptyWhenNothingChanged)
    {
        ChatLayout t;
        Assert::AreEqual(std::string(), t.ui.render());
    }

    TEST_METHOD(HiddenFocusedPanelLosesFocus)
    {
        ChatLayout t;
        t.prompt->visible = false;

        auto out = t.send(keyEvent('x'));

        Assert::IsNull(t.ui.focus());
        Assert::AreEqual<size_t>(1, out.size());
    }

    // End to end through Ui: type, submit, append the answer, check what lands on screen.
    TEST_METHOD(TypingAndSubmittingShowsOnScreen)
    {
        ChatLayout t;

        t.type("hello");
        // Prompt box sits at rows 6..8, its text on row 7 inside the border.
        Assert::AreEqual(std::u32string(U"hello"), t.row(7).substr(1, 5));

        auto out = t.send(keyEvent('\r'));
        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Submit);
        Assert::AreEqual(std::string("hello"), out[0].text);

        t.chat->append("> hello");
        t.ui.markDirty();
        t.ui.render();

        Assert::AreEqual(std::u32string(U"> hello"), t.row(1).substr(1, 7));
        Assert::AreEqual(std::u32string(U"\x2502"), t.row(7).substr(0, 1));
        Assert::AreEqual(std::u32string(), trimRight(t.row(7).substr(1, 28)));
    }

    TEST_METHOD(CursorFollowsFocusedTextBox)
    {
        ChatLayout t;
        t.type("ab");
        t.ui.markDirty();

        std::string frame = t.ui.render();

        Assert::AreNotEqual(std::string::npos, frame.find("\x1b[8;4H\x1b[?25h"));
    }

    TEST_METHOD(DestroyRemovesSubtreeAndFocus)
    {
        Ui ui;
        ui.resize(20, 10);
        Panel* box = ui.create<Panel>(Ui::RootId);
        TextBox* input = ui.create<TextBox>(box->id());
        long boxId = box->id();
        long inputId = input->id();
        ui.setFocus(input);

        Assert::IsTrue(ui.destroy(boxId));

        Assert::IsNull(ui.find(boxId));
        Assert::IsNull(ui.find(inputId));
        Assert::IsNull(ui.focus());
        Assert::AreEqual<size_t>(0, ui.root().children().size());
    }

    TEST_METHOD(RootCannotBeDestroyed)
    {
        Ui ui;
        Assert::IsFalse(ui.destroy(Ui::RootId));
        Assert::IsFalse(ui.destroy(12345));
        Assert::IsNotNull(ui.find(Ui::RootId));
    }

    TEST_METHOD(DestroyedPanelDisappearsFromScreen)
    {
        ChatLayout t;
        t.chat->append("visible");
        t.ui.markDirty();
        t.ui.render();
        Assert::AreEqual(std::u32string(U"visible"), t.row(1).substr(1, 7));

        t.ui.destroy(t.chat->id());
        t.ui.render();

        // The prompt box now takes the space at the top.
        Assert::AreEqual<uint32_t>(0x256D, t.row(0)[0]);
        Assert::AreEqual(std::u32string::npos, t.row(1).find(U"visible"));
    }

    TEST_METHOD(SpinnerAnimatesOnlyWhileVisibleAndActive)
    {
        Ui ui;
        ui.resize(20, 2);
        Spinner* spinner = ui.create<Spinner>(Ui::RootId);
        ui.render();
        Assert::IsTrue(ui.animating());

        ui.tick(Spinner::FrameMs);
        Assert::IsTrue(ui.isDirty());
        ui.render();

        spinner->visible = false;
        Assert::IsFalse(ui.animating());
        spinner->visible = true;
        spinner->setActive(false);
        Assert::IsFalse(ui.animating());
    }

    TEST_METHOD(TickEventsAreNotForwarded)
    {
        ChatLayout t;
        auto out = t.send(TerminalEvent{ TerminalEventType::Tick });
        Assert::AreEqual<size_t>(0, out.size());
    }

    TEST_METHOD(DragDoesNotMoveFocus)
    {
        ChatLayout t;
        t.send(mouseEvent(MouseButton::Left, 3, 2, MouseAction::Drag));
        Assert::IsTrue(t.ui.focus() == t.prompt);
    }

    TEST_METHOD(ListEventsReachAppWithListSource)
    {
        Ui ui;
        ui.resize(20, 5);
        ListView* list = ui.create<ListView>(Ui::RootId);
        list->addItem("a");
        list->addItem("b");
        ui.setFocus(list);
        ui.render();

        UiEvents out;
        ui.dispatch(keyEvent(Key::Down), out);

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Select);
        Assert::AreEqual(list->id(), out[0].source);
    }

    // Checks our side of the "boxed ?" report: wide chars must leave as intact UTF-8, back to back.
    TEST_METHOD(WideCharsReachTheTerminalAsValidUtf8)
    {
        Ui ui;
        ui.resize(20, 1);
        TextView* view = ui.create<TextView>(Ui::RootId);
        view->setText("\xE4\xBD\xA0\xE5\xA5\xBD\xF0\x9F\x98\x80!");

        std::string frame = ui.render();

        Assert::AreNotEqual(std::string::npos, frame.find("\xE4\xBD\xA0\xE5\xA5\xBD\xF0\x9F\x98\x80!"));
        Assert::AreEqual(std::string::npos, frame.find("\xEF\xBF\xBD"));  // no U+FFFD
    }

    TEST_METHOD(CursorHiddenWhenFocusIsOnTextView)
    {
        ChatLayout t;
        t.ui.setFocus(t.chat);

        std::string frame = t.ui.render();

        Assert::AreNotEqual(std::string::npos, frame.find("\x1b[?25l"));
    }
};

namespace {
    // A settings-like page:
    //   [ top box            ]
    //   [ left ] [ right ]      two choice lists in a row
    //   [ below-left ] [ below-right ]
    struct ArrowLayout {
        Ui ui;
        TextBox* top;
        ChoiceList* left;
        ChoiceList* right;
        TextBox* belowLeft;
        TextBox* belowRight;

        ArrowLayout()
        {
            ui.resize(40, 12);
            top = ui.create<TextBox>(Ui::RootId);
            top->border = true;
            top->fixedSize = 3;

            Panel* row = ui.create<Panel>(Ui::RootId);
            row->direction = Direction::Row;
            row->fixedSize = 3;
            left = ui.create<ChoiceList>(row->id());
            left->border = true;
            left->addOption("a");
            right = ui.create<ChoiceList>(row->id());
            right->border = true;
            right->addOption("b");

            Panel* bottom = ui.create<Panel>(Ui::RootId);
            bottom->direction = Direction::Row;
            bottom->fixedSize = 3;
            belowLeft = ui.create<TextBox>(bottom->id());
            belowLeft->border = true;
            belowRight = ui.create<TextBox>(bottom->id());
            belowRight->border = true;
            ui.render();
        }

        UiEvents press(int key, int modifiers = Modifier::None)
        {
            UiEvents out;
            ui.dispatch(keyEvent(key, modifiers), out);
            ui.render();
            return out;
        }
    };
}

// A fitted panel that shrinks: as tall as its content while there's room, and never pushing the
// panels after it off screen (a chat log above its prompt).
// A question that waits for its answer: while it's modal, the focus stays in it.
TEST_CLASS(ModalTests)
{
    struct Screen {
        Ui ui;
        ListView* question;
        TextArea* prompt;

        Screen()
        {
            ui.resize(20, 6);
            question = ui.create<ListView>(Ui::RootId);
            question->fixedSize = 3;
            question->addItem("yes");
            question->addItem("no");
            prompt = ui.create<TextArea>(Ui::RootId);
            prompt->fixedSize = 1;
            ui.render();
            ui.setFocus(question);
            ui.setModal(question);
        }
    };

public:
    TEST_METHOD(ClicksAndTabDontTakeTheFocusAway)
    {
        Screen s;
        UiEvents out;
        s.ui.dispatch(mouseEvent(MouseButton::Left, 2, 3), out);
        s.ui.dispatch(mouseEvent(MouseButton::Left, 2, 3, MouseAction::Release), out);
        Assert::IsTrue(s.ui.focus() == s.question);

        s.ui.dispatch(keyEvent('\t'), out);
        Assert::IsTrue(s.ui.focus() == s.question);

        s.ui.setFocus(s.prompt);
        Assert::IsTrue(s.ui.focus() == s.question);
    }

    TEST_METHOD(OnceHiddenItLetsGo)
    {
        Screen s;
        s.question->visible = false;
        s.ui.render();

        // The prompt moved up into the question's place.
        UiEvents out;
        s.ui.dispatch(mouseEvent(MouseButton::Left, 2, 0), out);
        Assert::IsTrue(s.ui.focus() == s.prompt);
    }

    TEST_METHOD(ClearedItLetsGo)
    {
        Screen s;
        s.ui.setModal(nullptr);

        s.ui.setFocus(s.prompt);
        Assert::IsTrue(s.ui.focus() == s.prompt);
    }
};

TEST_CLASS(ShrinkLayoutTests)
{
    struct Chat {
        Ui ui;
        Panel* log;
        Panel* prompt;
        Panel* filler;

        explicit Chat(int lines)
        {
            ui.resize(20, 10);
            log = ui.create<Panel>(Ui::RootId);
            log->fixedSize = Panel::FitContent;
            log->shrinks = true;
            for (int i = 0; i < lines; ++i)
                ui.create<Panel>(log->id())->fixedSize = 1;
            prompt = ui.create<Panel>(Ui::RootId);
            prompt->fixedSize = 2;
            filler = ui.create<Panel>(Ui::RootId);
            ui.render();
        }
    };

public:
    TEST_METHOD(ShortContentLeavesTheRestBelow)
    {
        Chat chat(3);
        Assert::AreEqual(3, chat.log->rect().height);
        Assert::AreEqual(3, chat.prompt->rect().y);
        Assert::AreEqual(2, chat.prompt->rect().height);
        Assert::AreEqual(5, chat.filler->rect().height);
    }

    TEST_METHOD(LongContentShrinksAndThePromptStays)
    {
        Chat chat(15);
        Assert::AreEqual(8, chat.log->rect().height);
        Assert::AreEqual(8, chat.prompt->rect().y);
        Assert::AreEqual(2, chat.prompt->rect().height);
        Assert::AreEqual(0, chat.filler->rect().height);
    }
};

// Arrows no widget uses move the focus to the nearest panel that way.
TEST_CLASS(ArrowFocusTests)
{
public:
    TEST_METHOD(DownGoesToThePanelBelow)
    {
        ArrowLayout t;
        t.ui.setFocus(t.top);

        Assert::AreEqual<size_t>(0, t.press(Key::Down).size());

        Assert::IsTrue(t.ui.focus() == t.left);
    }

    TEST_METHOD(UpComesBack)
    {
        ArrowLayout t;
        t.ui.setFocus(t.left);

        t.press(Key::Up);

        Assert::IsTrue(t.ui.focus() == t.top);
    }

    TEST_METHOD(LeftAndRightGoSideways)
    {
        ArrowLayout t;
        t.ui.setFocus(t.left);

        t.press(Key::Right);
        Assert::IsTrue(t.ui.focus() == t.right);

        t.press(Key::Left);
        Assert::IsTrue(t.ui.focus() == t.left);
    }

    TEST_METHOD(DownPicksThePanelRightBelow)
    {
        ArrowLayout t;
        t.ui.setFocus(t.right);

        t.press(Key::Down);

        Assert::IsTrue(t.ui.focus() == t.belowRight);
    }

    TEST_METHOD(NothingThatWayLetsTheKeyReachTheApp)
    {
        ArrowLayout t;
        t.ui.setFocus(t.belowLeft);

        UiEvents out = t.press(Key::Down);

        Assert::IsTrue(t.ui.focus() == t.belowLeft);
        Assert::AreEqual<size_t>(1, out.size());
        Assert::AreEqual(static_cast<int>(Key::Down), out[0].terminal.key);
    }

    TEST_METHOD(AWidgetThatUsesTheArrowKeepsIt)
    {
        ArrowLayout t;
        t.left->addOption("second");
        t.ui.setFocus(t.left);

        t.press(Key::Down);
        Assert::IsTrue(t.ui.focus() == t.left);

        t.press(Key::Down);
        Assert::IsTrue(t.ui.focus() == t.belowLeft);
    }

    TEST_METHOD(HiddenAndUnfocusablePanelsAreSkipped)
    {
        ArrowLayout t;
        t.left->visible = false;
        t.right->canFocus = false;
        t.ui.render();
        t.ui.setFocus(t.top);

        t.press(Key::Down);

        Assert::IsTrue(t.ui.focus() == t.belowLeft);
    }

    TEST_METHOD(ArrowsWithModifiersDontMoveFocus)
    {
        ArrowLayout t;
        t.ui.setFocus(t.top);

        t.press(Key::Down, Modifier::Shift);

        Assert::IsTrue(t.ui.focus() == t.top);
    }

    // Up/Down at a prompt's edge are the app's (history), so a text area never jumps away.
    TEST_METHOD(TextAreaKeepsUpAndDownForTheApp)
    {
        Ui ui;
        ui.resize(30, 8);
        TextBox* above = ui.create<TextBox>(Ui::RootId);
        above->fixedSize = 1;
        TextArea* prompt = ui.create<TextArea>(Ui::RootId);
        ui.setFocus(prompt);
        ui.render();

        UiEvents out;
        ui.dispatch(keyEvent(Key::Up), out);

        Assert::IsTrue(ui.focus() == prompt);
        Assert::AreEqual<size_t>(1, out.size());
        Assert::AreEqual(static_cast<int>(Key::Up), out[0].terminal.key);
    }
};

TEST_CLASS(CopyPasteTests)
{
    static constexpr int CtrlC = 0x03;

public:
    TEST_METHOD(CtrlCCopiesTheInputsMarkedText)
    {
        Ui ui;
        ui.resize(30, 5);
        TextBox* box = ui.create<TextBox>(Ui::RootId);
        box->setText("hello world");
        ui.setFocus(box);
        UiEvents out;
        ui.dispatch(keyEvent(Key::Home, Modifier::Shift), out);
        Assert::AreEqual(std::string("hello world"), box->selectedText());

        out.clear();
        ui.dispatch(keyEvent(CtrlC), out);

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Copy);
        Assert::AreEqual(std::string("hello world"), out[0].text);
        Assert::AreEqual(std::string("hello world"), box->text());
    }

    TEST_METHOD(CtrlCCopiesAMouseSelectionInATextView)
    {
        Ui ui;
        ui.resize(30, 5);
        TextView* view = ui.create<TextView>(Ui::RootId);
        view->setText("copy me please");
        view->fixedSize = 1;
        TextArea* prompt = ui.create<TextArea>(Ui::RootId);
        ui.render();
        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::Left, 0, 0), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 6, 0, MouseAction::Drag), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 6, 0, MouseAction::Release), out);
        ui.setFocus(prompt);

        out.clear();
        ui.dispatch(keyEvent(CtrlC), out);

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Copy);
        Assert::AreEqual(std::string("copy me"), out[0].text);
    }

    TEST_METHOD(CtrlCWithNothingSelectedGoesToTheApp)
    {
        Ui ui;
        ui.resize(30, 5);
        TextBox* box = ui.create<TextBox>(Ui::RootId);
        box->setText("hello");
        ui.setFocus(box);
        UiEvents out;

        ui.dispatch(keyEvent(CtrlC), out);

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Terminal);
        Assert::AreEqual(CtrlC, out[0].terminal.key);
    }

    TEST_METHOD(RightClickOnAnInputFocusesItAndPastes)
    {
        Ui ui;
        ui.resize(30, 5);
        TextBox* first = ui.create<TextBox>(Ui::RootId);
        first->fixedSize = 1;
        TextBox* second = ui.create<TextBox>(Ui::RootId);
        second->fixedSize = 1;
        second->setText("ab");
        ui.readClipboard = [] { return std::string("XY"); };
        ui.setFocus(first);
        ui.render();
        UiEvents out;

        ui.dispatch(mouseEvent(MouseButton::Right, 0, 1), out);

        Assert::IsTrue(ui.focus() == second);
        Assert::AreEqual(std::string("abXY"), second->text());
        Assert::AreEqual(std::string(""), first->text());
    }

    // Regression: a right click on the messages pasted nothing.
    TEST_METHOD(RightClickElsewherePastesIntoTheFocusedInput)
    {
        Ui ui;
        ui.resize(30, 5);
        TextView* view = ui.create<TextView>(Ui::RootId);
        view->fixedSize = 1;
        view->canFocus = false;
        TextBox* box = ui.create<TextBox>(Ui::RootId);
        box->fixedSize = 1;
        int reads = 0;
        ui.readClipboard = [&reads] { ++reads; return std::string("XY"); };
        ui.setFocus(box);
        ui.render();
        UiEvents out;

        ui.dispatch(mouseEvent(MouseButton::Right, 0, 0), out);

        Assert::AreEqual(1, reads);
        Assert::IsTrue(ui.focus() == box);
        Assert::AreEqual(std::string("XY"), box->text());
    }
};

// The wheel stays with what it scrolls: a box that comes under the mouse while the chat scrolls
// doesn't take it. Only a pause or a move of the mouse starts a new scroll where the mouse is.
TEST_CLASS(WheelTests)
{
    struct Chat {
        Ui ui;
        int64_t now = 0;
        ScrollView* chat;
        TextView* box;
        int boxEnd = 0;

        Chat()
        {
            ui.resize(30, 10);
            ui.now = [this] { return now; };
            chat = ui.create<ScrollView>(Ui::RootId);
            for (int i = 0; i < 20; ++i)
                ui.create<TextView>(chat->id())->setText("line");
            box = ui.create<TextView>(chat->id());
            box->border = true;
            box->scrollbar = true;
            box->maxSize = 5;
            std::string many;
            for (int i = 0; i < 30; ++i)
                many += "row\n";
            box->setText(many);
            for (int i = 0; i < 20; ++i)
                ui.create<TextView>(chat->id())->setText("line");
            ui.render();
            boxEnd = box->scrollTop();
        }

        void wheel(int y, int64_t at)
        {
            now = at;
            UiEvents out;
            ui.dispatch(mouseEvent(MouseButton::WheelUp, 5, y), out);
            ui.render();
        }

        // Turns the wheel over the chat until the box is under the mouse (row 5).
        void scrollToTheBox(int64_t& at)
        {
            while (!boxUnderTheMouse(5)) {
                wheel(5, at += 50);
                Assert::IsTrue(at < 5000, (L"the box never came under the mouse; chat at " + std::to_wstring(chat->scrollTop()) +
                    L", box at " + std::to_wstring(box->rect().y)).c_str());
            }
        }

        bool boxUnderTheMouse(int y) const { return box->rect().y <= y && y < box->rect().y + box->rect().height; }
    };

    TEST_METHOD(TheChatKeepsTheWheelWhenABoxComesUnderTheMouse)
    {
        Chat t;
        int64_t at = 0;
        t.scrollToTheBox(at);
        int chatTop = t.chat->scrollTop();

        t.wheel(5, at += 50);

        Assert::AreEqual(t.boxEnd, t.box->scrollTop());
        Assert::IsTrue(t.chat->scrollTop() < chatTop);
    }

    TEST_METHOD(AfterAPauseTheBoxUnderTheMouseScrolls)
    {
        Chat t;
        int64_t at = 0;
        t.scrollToTheBox(at);

        t.wheel(5, at += 1000);

        Assert::IsTrue(t.box->scrollTop() < t.boxEnd);
    }

    TEST_METHOD(MovingTheMouseStartsANewScroll)
    {
        Chat t;
        int64_t at = 0;
        t.scrollToTheBox(at);
        Assert::IsTrue(t.boxUnderTheMouse(7));

        t.wheel(7, at += 50);

        Assert::IsTrue(t.box->scrollTop() < t.boxEnd);
    }
};
