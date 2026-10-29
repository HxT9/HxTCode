#include "TestHelpers.h"
#include "ScreenBuffer.h"
#include "Ui.h"
#include "Widgets.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    std::unique_ptr<TextView> markdownView(const char* text)
    {
        auto v = std::make_unique<TextView>(2);
        v->setMarkdown(true);
        v->layout({ 0, 0, 30, 3 });
        v->setText(text);
        return v;
    }

    void click(Panel& panel, int x, int y, UiEvents& out)
    {
        panel.onMouse(mouseEvent(MouseButton::Left, x, y), out);
        panel.onMouse(mouseEvent(MouseButton::Left, x, y, MouseAction::Release), out);
    }
}

TEST_CLASS(LinkTests)
{
public:
    TEST_METHOD(LinkedCellsAreWrappedInOsc8)
    {
        ScreenBuffer front, back;
        front.resize(4, 1);
        back.resize(4, 1);
        Style linked;
        linked.link = linkId(U"https://osc.test");
        back.set(1, 0, U'a', linked);
        back.set(2, 0, U'b', linked);

        std::string out = renderDiff(front, back);
        size_t open = out.find("\x1b]8;;https://osc.test\x1b\\");
        size_t close = out.find("\x1b]8;;\x1b\\");
        Assert::AreNotEqual(std::string::npos, open);
        Assert::AreNotEqual(std::string::npos, close);
        Assert::IsTrue(open < out.find('a') && out.find('b') < close);
    }

    TEST_METHOD(NoLinkNoOsc8)
    {
        ScreenBuffer front, back;
        front.resize(2, 1);
        back.resize(2, 1);
        back.set(0, 0, U'a', Style{});
        Assert::AreEqual(std::string::npos, renderDiff(front, back).find("\x1b]8"));
    }

    TEST_METHOD(StrikeIsSgr9)
    {
        ScreenBuffer front, back;
        front.resize(1, 1);
        back.resize(1, 1);
        back.set(0, 0, U'a', Style{ DefaultColor, DefaultColor, Attr::Strike });
        Assert::AreNotEqual(std::string::npos, renderDiff(front, back).find("\x1b[0;9m"));
    }

    TEST_METHOD(ClickOnALinkRaisesLink)
    {
        auto v = markdownView("go [here](https://click.test) now");
        UiEvents out;
        click(*v, 4, 0, out);
        Assert::AreEqual<size_t>(1, out.size());
        Assert::IsTrue(out[0].kind == UiEvent::Kind::Link);
        Assert::AreEqual(std::string("https://click.test"), out[0].text);
    }

    TEST_METHOD(ClickBesideALinkDoesNothing)
    {
        auto v = markdownView("go [here](https://click.test) now");
        UiEvents out;
        click(*v, 0, 0, out);
        Assert::AreEqual<size_t>(0, out.size());
    }

    TEST_METHOD(DraggingOverALinkSelectsInstead)
    {
        Ui ui;
        ui.resize(30, 3);
        TextView* v = ui.create<TextView>(Ui::RootId);
        v->setMarkdown(true);
        v->setText("go [here](https://click.test) now");
        ui.render();
        UiEvents out;
        ui.dispatch(mouseEvent(MouseButton::Left, 3, 0), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 6, 0, MouseAction::Drag), out);
        ui.dispatch(mouseEvent(MouseButton::Left, 6, 0, MouseAction::Release), out);
        ui.render();
        for (const UiEvent& e : out)
            Assert::IsFalse(e.kind == UiEvent::Kind::Link);
        Assert::AreEqual(std::string("here"), ui.selectedText());
    }

    TEST_METHOD(LinksAreDrawnIntoTheBuffer)
    {
        auto v = markdownView("[x](https://draw.test)");
        ScreenBuffer buffer;
        buffer.resize(30, 3);
        Painter painter(buffer, { 0, 0, 30, 3 });
        v->draw(painter, false);
        Assert::AreEqual(std::string("https://draw.test"), linkUrl(buffer.at(0, 0).style.link));
        Assert::AreEqual(0u, buffer.at(1, 0).style.link);
    }
};
