#include "TestHelpers.h"
#include "Clipboard.h"
#include "Components.h"
#include "Ui.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    constexpr int CtrlC = 0x03;

    bool anyCopy(const UiEvents& out)
    {
        for (const UiEvent& e : out)
            if (e.kind == UiEvent::Kind::Copy)
                return true;
        return false;
    }

    // A screen with one text view per line of `lines`, each one row tall.
    struct Screen {
        Ui ui;
        std::vector<TextView*> views;

        explicit Screen(std::initializer_list<const char*> lines, int width = 20)
        {
            ui.resize(width, static_cast<int>(lines.size()) + 1);
            for (const char* line : lines) {
                TextView* view = ui.create<TextView>(Ui::RootId);
                view->fixedSize = 1;
                view->setText(line);
                views.push_back(view);
            }
            ui.render();
        }

        UiEvents drag(int fromX, int fromY, int toX, int toY)
        {
            UiEvents out;
            ui.dispatch(mouseEvent(MouseButton::Left, fromX, fromY), out);
            ui.dispatch(mouseEvent(MouseButton::Left, toX, toY, MouseAction::Drag), out);
            ui.dispatch(mouseEvent(MouseButton::Left, toX, toY, MouseAction::Release), out);
            ui.render();
            return out;
        }
    };
}

TEST_CLASS(SelectionTests)
{
public:
    TEST_METHOD(DragSelectsWhatIsOnScreen)
    {
        Screen screen({ "hello world" });

        UiEvents out = screen.drag(0, 0, 4, 0);

        Assert::AreEqual(std::string("hello"), screen.ui.selectedText());
        // Selecting never copies by itself: Ctrl+C does.
        Assert::IsFalse(anyCopy(out));
    }

    // Regression: a drag over several messages kept only the first one's text.
    TEST_METHOD(SelectionSpansSeveralPanels)
    {
        Screen screen({ "first message", "second one", "third" });

        screen.drag(6, 0, 2, 2);

        Assert::AreEqual(std::string("message\nsecond one\nthi"), screen.ui.selectedText());
    }

    TEST_METHOD(DraggingBackwardsSelectsTheSameText)
    {
        Screen screen({ "hello world" });

        screen.drag(10, 0, 6, 0);

        Assert::AreEqual(std::string("world"), screen.ui.selectedText());
    }

    TEST_METHOD(RowEndsLoseTheirTrailingSpaces)
    {
        Screen screen({ "ab", "cd" });

        screen.drag(0, 0, 15, 1);

        Assert::AreEqual(std::string("ab\ncd"), screen.ui.selectedText());
    }

    TEST_METHOD(MarkdownCopiesWhatIsShown)
    {
        Screen screen({ "" });
        screen.views[0]->setMarkdown(true);
        screen.views[0]->setText("**bold** text");
        screen.ui.render();

        screen.drag(0, 0, 3, 0);

        Assert::AreEqual(std::string("bold"), screen.ui.selectedText());
    }

    TEST_METHOD(WideCharsAreSelectedWhole)
    {
        Screen screen({ "a\xE4\xBD\xA0" "b" });

        // From the right half of the wide char.
        screen.drag(2, 0, 3, 0);

        Assert::AreEqual(std::string("\xE4\xBD\xA0" "b"), screen.ui.selectedText());
    }

    TEST_METHOD(ClickWithoutDragSelectsNothingAndClears)
    {
        Screen screen({ "hello" });
        screen.drag(0, 0, 2, 0);

        UiEvents out;
        screen.ui.dispatch(mouseEvent(MouseButton::Left, 3, 0), out);
        screen.ui.dispatch(mouseEvent(MouseButton::Left, 3, 0, MouseAction::Release), out);

        Assert::IsFalse(screen.ui.hasSelection());
        Assert::AreEqual(std::string(), screen.ui.selectedText());
    }

    TEST_METHOD(SelectedCellsAreHighlighted)
    {
        Screen screen({ "hello", "world" });

        screen.drag(3, 0, 1, 1);

        const ScreenBuffer& s = screen.ui.screen();
        Assert::AreEqual(DefaultColor, s.at(2, 0).style.bg);
        Assert::AreEqual(Theme::Selection, s.at(3, 0).style.bg);
        Assert::AreEqual(Theme::Selection, s.at(19, 0).style.bg);
        Assert::AreEqual(Theme::Selection, s.at(0, 1).style.bg);
        Assert::AreEqual(Theme::Selection, s.at(1, 1).style.bg);
        Assert::AreEqual(DefaultColor, s.at(2, 1).style.bg);
    }

    TEST_METHOD(ScrollingOrResizingDropsTheSelection)
    {
        Screen screen({ "hello" });
        screen.drag(0, 0, 2, 0);
        UiEvents out;
        screen.ui.dispatch(mouseEvent(MouseButton::WheelDown, 0, 0), out);
        Assert::IsFalse(screen.ui.hasSelection());

        screen.drag(0, 0, 2, 0);
        screen.ui.dispatch(resizeEvent(30, 4), out);
        Assert::IsFalse(screen.ui.hasSelection());
    }

    TEST_METHOD(CtrlCCopiesTheSelectionAndClearsIt)
    {
        Screen screen({ "one", "two" });
        TextArea* prompt = screen.ui.create<TextArea>(Ui::RootId);
        screen.ui.setFocus(prompt);
        screen.drag(0, 0, 2, 1);

        UiEvents out;
        screen.ui.dispatch(keyEvent(CtrlC), out);

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Copy);
        Assert::AreEqual(std::string("one\ntwo"), out[0].text);
        Assert::IsFalse(screen.ui.hasSelection());
    }

    // Regression: a right click over a selection showed no "Copied".
    TEST_METHOD(RightClickCopiesTheSelectionAndClearsIt)
    {
        Screen screen({ "one", "two" });
        TextArea* prompt = screen.ui.create<TextArea>(Ui::RootId);
        screen.ui.setFocus(prompt);
        int reads = 0;
        screen.ui.readClipboard = [&reads] { ++reads; return std::string("XY"); };
        screen.drag(0, 0, 2, 1);

        UiEvents out;
        screen.ui.dispatch(mouseEvent(MouseButton::Right, 1, 0), out);

        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Copy);
        Assert::AreEqual(std::string("one\ntwo"), out[0].text);
        Assert::IsFalse(screen.ui.hasSelection());
        Assert::AreEqual(0, reads);
        Assert::AreEqual(std::string(), prompt->text());
    }

    // The drag runs past the view it started in and ends over the prompt: the prompt gets nothing.
    TEST_METHOD(TheDragBelongsToTheSelection)
    {
        Ui ui;
        ui.resize(20, 4);
        TextView* chat = ui.create<TextView>(Ui::RootId);
        chat->setText("hello world");
        TextBox* prompt = ui.create<TextBox>(Ui::RootId);
        prompt->fixedSize = 1;
        ui.render();

        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::Left, 0, 0), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 4, 3, MouseAction::Drag), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 4, 3, MouseAction::Release), out);

        Assert::AreEqual(std::string("hello world"), ui.selectedText());
        Assert::AreEqual(std::string(), prompt->text());
        Assert::IsFalse(anyCopy(out));
    }
};

TEST_CLASS(ClipboardTests)
{
public:
    TEST_METHOD(Osc52CarriesBase64Text)
    {
        Assert::AreEqual(std::string("\x1b]52;c;aGk=\x07"), osc52("hi"));
        Assert::AreEqual(std::string("\x1b]52;c;4oKs\x07"), osc52("\xE2\x82\xAC"));
        Assert::AreEqual(std::string("\x1b]52;c;YWI=\x07"), osc52("ab"));
        Assert::AreEqual(std::string("\x1b]52;c;YWJj\x07"), osc52("abc"));
    }
};

// Regression: a drag inside the prompt made a screen selection, so Backspace couldn't erase it.
TEST_CLASS(InputMouseTests)
{
public:
    TEST_METHOD(DragInsideAnInputMarksItsText)
    {
        Ui ui;
        ui.resize(20, 2);
        TextView* chat = ui.create<TextView>(Ui::RootId);
        chat->fixedSize = 1;
        chat->setText("chat");
        TextArea* prompt = ui.create<TextArea>(Ui::RootId);
        prompt->setText("hello world");
        ui.setFocus(prompt);
        ui.render();

        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::Left, 0, 1), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 5, 1, MouseAction::Drag), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 5, 1, MouseAction::Release), out);

        Assert::IsFalse(ui.hasSelection());
        Assert::AreEqual(std::string("hello"), prompt->selectedText());

        ui.dispatch(keyEvent('\b'), out);
        Assert::AreEqual(std::string(" world"), prompt->text());
    }
};
