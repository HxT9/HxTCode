#include "TestHelpers.h"
#include "Components.h"
#include "Ui.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    constexpr int Width = 50;

    // "Language" (pick one, with Other) and "Tests" (pick many).
    void fill(QuestionForm& form)
    {
        int language = form.addQuestion("Language", "Which language?", false);
        form.question(language)->addOption("C++");
        form.question(language)->addOption("C#");
        form.question(language)->addOption("Python");
        form.question(language)->setCustom("Other", "type an answer");

        int tests = form.addQuestion("Tests", "Which tests?", true);
        form.question(tests)->addOption("Unit");
        form.question(tests)->addOption("E2E");
    }

    struct Form {
        QuestionForm form{ 2 };
        UiEvents out;

        Form()
        {
            fill(form);
            form.layout({ 0, 0, Width, form.measure(Width) });
        }

        void keys(std::initializer_list<int> list)
        {
            for (int key : list)
                form.onKey(keyEvent(key), out);
        }

        std::u32string row(int y) const
        {
            ScreenBuffer buffer;
            buffer.resize(Width, 12);
            Painter painter(buffer, { 0, 0, Width, 12 });
            form.draw(painter, true);
            return trimRight(buffer.row(y));
        }
    };
}

TEST_CLASS(QuestionFormTests)
{
public:
    TEST_METHOD(StepBarListsTheQuestionsThenSubmit)
    {
        Form t;
        Assert::AreEqual(std::u32string(U" \x2610 Language   \x2610 Tests   \x2714 Submit"), t.row(0));
    }

    TEST_METHOD(EachQuestionIsAPage)
    {
        Form t;
        Assert::AreEqual(std::u32string(U"Which language?"), t.row(2));
        Assert::AreEqual(std::u32string(U"( ) C++"), t.row(3));
        Assert::AreEqual(std::u32string(U"( ) Other: type an answer"), t.row(6));

        t.keys({ Key::Right });
        Assert::AreEqual(std::u32string(U"Which tests?"), t.row(2));
        Assert::AreEqual(std::u32string(U"[ ] Unit"), t.row(3));
    }

    TEST_METHOD(EnterChecksAndMovesOnForPickOne)
    {
        Form t;
        t.keys({ Key::Down, '\r' });

        Assert::IsTrue(t.form.question(0)->checked(1));
        Assert::AreEqual(1, t.form.step());
        Assert::AreEqual<size_t>(0, t.out.size());
    }

    TEST_METHOD(EnterFlipsWithoutMovingForPickMany)
    {
        Form t;
        t.form.setStep(1);
        t.keys({ '\r', Key::Down, '\r' });

        Assert::IsTrue(t.form.question(1)->checked(0));
        Assert::IsTrue(t.form.question(1)->checked(1));
        Assert::AreEqual(1, t.form.step());
        Assert::AreEqual<size_t>(0, t.out.size());
    }

    TEST_METHOD(AnsweredQuestionsAreTicked)
    {
        Form t;
        t.keys({ '\r' });
        Assert::AreEqual(std::u32string(U" \x2612 Language   \x2610 Tests   \x2714 Submit"), t.row(0));
    }

    TEST_METHOD(LeftAndRightSwitchPagesButEditACustomAnswer)
    {
        Form t;
        t.keys({ Key::Right });
        Assert::AreEqual(1, t.form.step());
        t.keys({ Key::Left, Key::Left });
        Assert::AreEqual(0, t.form.step());

        t.keys({ Key::Down, Key::Down, Key::Down, 'z', 'g', Key::Left, 'i' });

        Assert::AreEqual(0, t.form.step());
        Assert::AreEqual(std::string("zig"), t.form.question(0)->customText());
        Assert::IsTrue(t.form.question(0)->checked(3));
    }

    TEST_METHOD(TabStaysInsideTheForm)
    {
        Form t;
        Assert::IsTrue(t.form.onKey(keyEvent('\t'), t.out));
        Assert::AreEqual(1, t.form.step());
        Assert::IsTrue(t.form.onKey(keyEvent('\t', Modifier::Shift), t.out));
        Assert::AreEqual(0, t.form.step());
    }

    TEST_METHOD(LastPageRecapsTheAnswersAndSubmits)
    {
        Form t;
        t.keys({ Key::Down, '\r' });         // C#, moves on
        t.keys({ '\r', Key::Down, '\r' });   // Unit and E2E
        t.keys({ Key::Right });

        Assert::AreEqual(std::u32string(U"Review your answers"), t.row(2));
        Assert::AreEqual(std::u32string(U"  Language: C#"), t.row(3));
        Assert::AreEqual(std::u32string(U"  Tests: Unit, E2E"), t.row(4));
        Assert::AreEqual(std::u32string(U"\x203A Submit answers"), t.row(6));
        Assert::AreEqual(std::u32string(U"  Cancel"), t.row(7));

        t.keys({ '\r' });

        Assert::AreEqual<size_t>(1, t.out.size());
        Assert::IsTrue(t.out[0].kind == UiEvent::Kind::Submit);
        Assert::AreEqual(std::string("Language: C#\nTests: Unit, E2E"), t.out[0].text);
    }

    TEST_METHOD(CustomAnswerAndMissingAnswersInTheRecap)
    {
        Form t;
        t.form.question(0)->setCustomText("zig");
        Assert::AreEqual(std::string("Language: zig\nTests: (no answer)"), t.form.recap());
    }

    TEST_METHOD(CancelRowAndEscCancel)
    {
        Form t;
        t.form.setStep(2);
        t.keys({ Key::Down, '\r' });
        Assert::IsTrue(t.out.back().kind == UiEvent::Kind::Cancel);

        t.form.setStep(0);
        t.keys({ 0x1B });
        Assert::AreEqual<size_t>(2, t.out.size());
        Assert::IsTrue(t.out.back().kind == UiEvent::Kind::Cancel);
    }

    TEST_METHOD(ClicksSwitchPagesAndPick)
    {
        Form t;
        t.form.onMouse(mouseEvent(MouseButton::Left, 16, 0), t.out);  // "Tests" in the step bar
        Assert::AreEqual(1, t.form.step());

        t.form.setStep(0);
        t.form.onMouse(mouseEvent(MouseButton::Left, 4, 5), t.out);   // Python
        Assert::IsTrue(t.form.question(0)->checked(2));
        Assert::AreEqual(1, t.form.step());
    }

    TEST_METHOD(IsAsTallAsItsTallestPage)
    {
        Form t;
        // Submit page: step bar, blank, title, 2 answers, blank, 2 choices, blank, hint.
        Assert::AreEqual(10, t.form.measure(Width));
        t.form.border = true;
        Assert::AreEqual(12, t.form.measure(Width));
    }

    // A yes/no box in the prompt's place: bordered column of question text and buttons, sized to fit.
    TEST_METHOD(YesNoBoxFitsUnderTheChat)
    {
        Ui ui;
        ui.resize(Width, 20);
        ScrollView* chat = ui.create<ScrollView>(Ui::RootId);
        Panel* box = ui.create<Panel>(Ui::RootId);
        box->border = true;
        box->fixedSize = Panel::FitContent;
        TextView* question = ui.create<TextView>(box->id());
        question->fixedSize = Panel::FitContent;
        question->setText("Allow rm -rf build?");
        ButtonRow* buttons = ui.create<ButtonRow>(box->id());
        buttons->fixedSize = 1;
        buttons->addItem("Yes");
        buttons->addItem("No");
        ui.setFocus(buttons);
        ui.render();

        Assert::IsTrue(Rect{ 0, 0, Width, 16 } == chat->rect());
        Assert::IsTrue(Rect{ 0, 16, Width, 4 } == box->rect());
        Assert::AreEqual(std::u32string(U"\x2502" U"Allow rm -rf build?"), ui.screen().row(17).substr(0, 20));
        Assert::AreEqual(std::u32string(U"\x2502[ Yes ]  [ No ]"), ui.screen().row(18).substr(0, 16));

        UiEvents out;
        ui.dispatch(keyEvent('n'), out);
        Assert::IsTrue(out.back().kind == UiEvent::Kind::Activate);
        Assert::AreEqual(1, out.back().index);
    }

    // The form stands in for the prompt box under the chat, sized to its content.
    TEST_METHOD(FitsUnderTheChatLikeThePrompt)
    {
        Ui ui;
        ui.resize(Width, 20);
        ScrollView* chat = ui.create<ScrollView>(Ui::RootId);
        QuestionForm* form = ui.create<QuestionForm>(Ui::RootId);
        fill(*form);
        form->fixedSize = Panel::FitContent;
        ui.setFocus(form);
        ui.render();

        Assert::IsTrue(Rect{ 0, 0, Width, 10 } == chat->rect());
        Assert::IsTrue(Rect{ 0, 10, Width, 10 } == form->rect());

        UiEvents out;
        ui.dispatch(keyEvent('\t'), out);
        Assert::IsTrue(ui.focus() == form);
        Assert::AreEqual(1, form->step());
    }
};
