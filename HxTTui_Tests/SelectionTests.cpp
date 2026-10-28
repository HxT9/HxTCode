#include "TestHelpers.h"
#include "Clipboard.h"
#include "Ui.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    std::string copiedText(const UiEvents& out)
    {
        for (const UiEvent& e : out)
            if (e.kind == UiEvent::Kind::Copy)
                return e.text;
        return "<nothing copied>";
    }

    struct Drag {
        UiEvents out;

        void run(Panel& panel, int fromX, int fromY, int toX, int toY)
        {
            panel.onMouse(mouseEvent(MouseButton::Left, fromX, fromY), out);
            panel.onMouse(mouseEvent(MouseButton::Left, toX, toY, MouseAction::Drag), out);
            panel.onMouse(mouseEvent(MouseButton::Left, toX, toY, MouseAction::Release), out);
        }

        std::string copied() const { return copiedText(out); }
    };

    std::unique_ptr<TextView> view(const char* text, int width = 20, int height = 3)
    {
        auto v = std::make_unique<TextView>(2);
        v->layout({ 0, 0, width, height });
        v->setText(text);
        return v;
    }
}

TEST_CLASS(SelectionTests)
{
public:
    TEST_METHOD(DragSelectsAndReleaseCopies)
    {
        auto v = view("hello world");
        Drag drag;
        drag.run(*v, 0, 0, 4, 0);

        Assert::AreEqual(std::string("hello"), drag.copied());
        Assert::AreEqual(std::string("hello"), v->selectedText());
    }

    TEST_METHOD(DraggingBackwardsSelectsTheSameText)
    {
        auto v = view("hello world");
        Drag drag;
        drag.run(*v, 10, 0, 6, 0);
        Assert::AreEqual(std::string("world"), drag.copied());
    }

    TEST_METHOD(SelectionCrossesLines)
    {
        auto v = view("ab\ncd");
        Drag drag;
        drag.run(*v, 1, 0, 0, 1);
        Assert::AreEqual(std::string("b\nc"), drag.copied());
    }

    TEST_METHOD(PastTheLineEndTakesTheLineBreak)
    {
        auto v = view("ab\ncd");
        Drag drag;
        drag.run(*v, 0, 0, 15, 0);
        Assert::AreEqual(std::string("ab\n"), drag.copied());
    }

    TEST_METHOD(SoftWrapKeepsTheSpace)
    {
        auto v = view("foo bar", 4, 3);
        Drag drag;
        drag.run(*v, 0, 0, 2, 1);
        Assert::AreEqual(std::string("foo bar"), drag.copied());
    }

    TEST_METHOD(MarkdownCopiesWhatIsShown)
    {
        auto v = view("");
        v->setMarkdown(true);
        v->setText("**bold** text");
        Drag drag;
        drag.run(*v, 0, 0, 3, 0);
        Assert::AreEqual(std::string("bold"), drag.copied());
    }

    TEST_METHOD(WideCharsAreSelectedWhole)
    {
        auto v = view("a\xE4\xBD\xA0" "b");
        Drag drag;
        drag.run(*v, 1, 0, 2, 0);  // both halves of the wide char
        Assert::AreEqual(std::string("\xE4\xBD\xA0"), drag.copied());
    }

    TEST_METHOD(ClickWithoutDragCopiesNothingAndClears)
    {
        auto v = view("hello");
        Drag drag;
        drag.run(*v, 0, 0, 2, 0);

        UiEvents out;
        v->onMouse(mouseEvent(MouseButton::Left, 1, 0), out);
        v->onMouse(mouseEvent(MouseButton::Left, 1, 0, MouseAction::Release), out);

        Assert::AreEqual<size_t>(0, out.size());
        Assert::AreEqual(std::string(), v->selectedText());
    }

    TEST_METHOD(SelectedCellsAreHighlighted)
    {
        auto v = view("hello");
        Drag drag;
        drag.run(*v, 1, 0, 2, 0);

        ScreenBuffer buffer;
        buffer.resize(20, 3);
        Painter painter(buffer, { 0, 0, 20, 3 });
        v->draw(painter, true);

        Assert::AreEqual(DefaultColor, buffer.at(0, 0).style.bg);
        Assert::AreEqual(Theme::Selection, buffer.at(1, 0).style.bg);
        Assert::AreEqual(Theme::Selection, buffer.at(2, 0).style.bg);
        Assert::AreEqual(DefaultColor, buffer.at(3, 0).style.bg);
    }

    TEST_METHOD(NewTextClearsTheSelection)
    {
        auto v = view("hello");
        Drag drag;
        drag.run(*v, 0, 0, 2, 0);
        v->setText("other");
        Assert::AreEqual(std::string(), v->selectedText());
    }

    TEST_METHOD(DraggingAboveTheViewScrollsUp)
    {
        auto v = view("1\n2\n3\n4\n5", 10, 2);
        Assert::AreEqual(3, v->scrollTop());

        UiEvents out;
        v->onMouse(mouseEvent(MouseButton::Left, 0, 1), out);
        v->onMouse(mouseEvent(MouseButton::Left, 0, -1, MouseAction::Drag), out);
        v->onMouse(mouseEvent(MouseButton::Left, 0, -1, MouseAction::Drag), out);
        v->onMouse(mouseEvent(MouseButton::Left, 0, -1, MouseAction::Release), out);

        Assert::AreEqual(1, v->scrollTop());
        Assert::AreEqual(std::string("2\n3\n4\n5"), copiedText(out));
    }
};

TEST_CLASS(SelectionThroughUiTests)
{
public:
    // The drag ends over another panel: the view that got the press still gets the drag and the release.
    TEST_METHOD(MouseIsCapturedUntilRelease)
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

        bool copied = false;
        for (const UiEvent& e : out)
            copied |= e.kind == UiEvent::Kind::Copy && e.source == chat->id() && e.text == "hello world";
        Assert::IsTrue(copied);
    }

    TEST_METHOD(SelectionIsDrawnOnScreen)
    {
        Ui ui;
        ui.resize(20, 2);
        TextView* chat = ui.create<TextView>(Ui::RootId);
        chat->setText("hello");
        ui.render();

        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::Left, 0, 0), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 1, 0, MouseAction::Drag), out);
        ui.render();

        Assert::AreEqual(Theme::Selection, ui.screen().at(1, 0).style.bg);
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
