#include "TestHelpers.h"
#include "Ui.h"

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

    TEST_METHOD(CursorHiddenWhenFocusIsOnTextView)
    {
        ChatLayout t;
        t.ui.setFocus(t.chat);

        std::string frame = t.ui.render();

        Assert::AreNotEqual(std::string::npos, frame.find("\x1b[?25l"));
    }
};
