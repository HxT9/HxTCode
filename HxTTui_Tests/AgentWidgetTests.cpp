#include "TestHelpers.h"
#include "AgentWidgets.h"
#include "Ui.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    // Draws a lone panel at (0, 0) and returns its rows.
    struct Drawn {
        ScreenBuffer buffer;

        Drawn(Panel& panel, int width, int height)
        {
            panel.layout({ 0, 0, width, height });
            buffer.resize(width, height);
            Painter painter(buffer, { 0, 0, width, height });
            panel.draw(painter, false);
        }

        std::u32string row(int y) const { return trimRight(buffer.row(y)); }
        const Style& style(int x, int y) const { return buffer.at(x, y).style; }
    };

    void type(Ui& ui, std::u32string_view keys, UiEvents& out)
    {
        for (char32_t key : keys)
            ui.dispatch(keyEvent(static_cast<int>(key)), out);
    }

    bool hasEvent(const UiEvents& out, UiEvent::Kind kind, const std::string& text)
    {
        for (const UiEvent& e : out)
            if (e.kind == kind && e.text == text)
                return true;
        return false;
    }

    // A prompt with a "/" command completer right above it.
    struct Prompt {
        Ui ui;
        Completer* commands;
        TextArea* area;
        UiEvents out;

        Prompt()
        {
            ui.resize(40, 12);
            ui.create<Panel>(Ui::RootId);  // the chat
            commands = ui.create<Completer>(Ui::RootId);
            commands->fixedSize = Panel::FitContent;
            area = ui.create<TextArea>(Ui::RootId);
            area->fixedSize = 1;
            area->addCompleter(commands);
            commands->addEntry("help", "Show help");
            commands->addEntry("history", "Past prompts");
            commands->addEntry("clear", "Clear the chat");
            ui.setFocus(area);
        }

        void keys(std::u32string_view text) { type(ui, text, out); }
        void key(int k) { ui.dispatch(keyEvent(k), out); }
        std::u32string row(int y) { ui.render(); return trimRight(ui.screen().row(y)); }
    };
}

TEST_CLASS(TodoListTests)
{
public:
    TEST_METHOD(EachStateHasItsBox)
    {
        TodoList todo(2);
        todo.addItem("Plan", TodoList::State::Done);
        todo.addItem("Build", TodoList::State::Active);
        todo.addItem("Ship");
        Drawn d(todo, 20, 3);

        Assert::AreEqual(std::u32string(U"\x2612 Plan"), d.row(0));
        Assert::AreEqual(std::u32string(U"\x25D0 Build"), d.row(1));
        Assert::AreEqual(std::u32string(U"\x2610 Ship"), d.row(2));
        Assert::IsTrue(d.style(2, 0).attrs & Attr::Strike);
        Assert::AreEqual(Theme::Done, d.style(0, 0).fg);
        Assert::IsTrue(d.style(2, 1).attrs & Attr::Bold);
        Assert::AreEqual(0, static_cast<int>(d.style(2, 2).attrs));
    }

    TEST_METHOD(LongItemsWrapUnderTheirText)
    {
        TodoList todo(2);
        todo.addItem("aaa bbb");
        Assert::AreEqual(2, todo.measure(6));
        Drawn d(todo, 6, 2);
        Assert::AreEqual(std::u32string(U"  bbb"), d.row(1));
    }

    TEST_METHOD(StateAndTextChange)
    {
        TodoList todo(2);
        int i = todo.addItem("x");
        todo.setState(i, TodoList::State::Active);
        todo.setItem(i, "y");
        Assert::IsTrue(todo.state(i) == TodoList::State::Active);
        Assert::AreEqual(std::u32string(U"y"), todo.item(i));
        todo.setState(5, TodoList::State::Done);  // out of range: ignored
        todo.clear();
        Assert::AreEqual(0, todo.count());
    }
};

TEST_CLASS(ToolCardTests)
{
public:
    TEST_METHOD(RunningCardSpins)
    {
        ToolCard card(2);
        card.name = U"Read";
        card.detail = U"a.cpp";
        Assert::IsTrue(card.animating());
        Drawn d(card, 30, 1);
        Assert::AreEqual(std::u32string(U"  \x280B Read(a.cpp)"), d.row(0));

        Assert::IsTrue(card.animate(Spinner::FrameMs));
        Assert::AreEqual(1, card.frame());
    }

    TEST_METHOD(DoneAndFailedCards)
    {
        ToolCard card(2);
        card.name = U"Bash";
        card.summary = U"exit 1";
        card.setStatus(ToolCard::Status::Failed);
        Assert::IsFalse(card.animating());
        Drawn failed(card, 30, 1);
        Assert::AreEqual(std::u32string(U"  \x2718 Bash  exit 1"), failed.row(0));
        Assert::AreEqual(Theme::DiffRemoved, failed.style(2, 0).fg);

        card.setStatus(ToolCard::Status::Done);
        Drawn done(card, 30, 1);
        Assert::AreEqual(Theme::Done, done.style(2, 0).fg);
    }

    TEST_METHOD(OutputFoldsOpen)
    {
        Ui ui;
        ui.resize(30, 6);
        ToolCard* card = ui.create<ToolCard>(Ui::RootId);
        card->fixedSize = Panel::FitContent;
        card->name = U"Edit";
        card->setStatus(ToolCard::Status::Done);
        TextView* output = ui.create<TextView>(card->id());
        output->fixedSize = Panel::FitContent;
        output->setText("changed");
        ui.setFocus(card);
        ui.render();
        Assert::AreEqual(std::u32string(U"\x25B8 \x2714 Edit"), trimRight(ui.screen().row(0)));
        Assert::AreEqual(1, card->rect().height);

        UiEvents out;
        ui.dispatch(keyEvent('\r'), out);
        ui.render();
        Assert::AreEqual(std::u32string(U"\x25BE \x2714 Edit"), trimRight(ui.screen().row(0)));
        Assert::AreEqual(std::u32string(U"  changed"), trimRight(ui.screen().row(1)));
    }
};

TEST_CLASS(StatusBarTests)
{
public:
    TEST_METHOD(CountsAreShort)
    {
        Assert::AreEqual(std::u32string(U"950"), StatusBar::formatCount(950));
        Assert::AreEqual(std::u32string(U"1k"), StatusBar::formatCount(1000));
        Assert::AreEqual(std::u32string(U"1.2k"), StatusBar::formatCount(1234));
        Assert::AreEqual(std::u32string(U"12k"), StatusBar::formatCount(12345));
        Assert::AreEqual(std::u32string(U"999k"), StatusBar::formatCount(999'400));
        Assert::AreEqual(std::u32string(U"1M"), StatusBar::formatCount(999'600));
        Assert::AreEqual(std::u32string(U"1.3M"), StatusBar::formatCount(1'260'000));
        Assert::AreEqual(std::u32string(U"25M"), StatusBar::formatCount(25'000'000));
        Assert::AreEqual(std::u32string(U"0"), StatusBar::formatCount(-5));
    }

    TEST_METHOD(TokenText)
    {
        StatusBar bar(2);
        Assert::AreEqual(std::u32string(), bar.tokenText());
        bar.setTokens(950, 0);
        Assert::AreEqual(std::u32string(U"950 tokens"), bar.tokenText());
        bar.setTokens(12345, 200000);
        Assert::AreEqual(std::u32string(U"12k / 200k (6%)"), bar.tokenText());
    }

    TEST_METHOD(LeftTextRightTextAndMeter)
    {
        StatusBar bar(2);
        bar.setLeft("main");
        bar.setRight("ok");
        bar.setTokens(100000, 200000);
        Drawn d(bar, 40, 1);
        std::u32string row = d.row(0);
        Assert::AreEqual(std::u32string(U"main"), row.substr(0, 4));
        Assert::AreEqual(std::u32string(U"100k / 200k (50%)"), row.substr(row.size() - 17));
        // "ok", two spaces, then the half-full bar.
        int barX = 40 - 17 - 1 - StatusBar::BarWidth;
        Assert::AreEqual(std::u32string(U"ok  "), row.substr(barX - 4, 4));
        Assert::AreEqual<uint32_t>(0x2588, d.buffer.at(barX, 0).ch);
        Assert::AreEqual<uint32_t>(U' ', d.buffer.at(barX + 4, 0).ch);
        Assert::AreEqual(Theme::Warning, d.style(barX, 0).fg);
    }

    TEST_METHOD(MeterColorFollowsUse)
    {
        StatusBar bar(2);
        bar.setTokens(10, 100);
        Drawn green(bar, 40, 1);
        int barX = 40 - static_cast<int>(bar.tokenText().size()) - 1 - StatusBar::BarWidth;
        Assert::AreEqual(Theme::Done, green.style(barX, 0).fg);

        bar.setTokens(90, 100);
        Drawn red(bar, 40, 1);
        Assert::AreEqual(Theme::DiffRemoved, red.style(barX, 0).fg);
    }

    TEST_METHOD(LeftColorPaintsOnlyTheLeftText)
    {
        StatusBar bar(2);
        bar.setLeft("model");
        bar.setRight("quit");
        bar.setLeftColor(0x5FAFFF);
        Drawn d(bar, 20, 1);
        Assert::AreEqual<Color>(0x5FAFFF, d.style(0, 0).fg);
        Assert::AreEqual<Color>(0x5FAFFF, d.style(4, 0).fg);
        Assert::AreEqual(DefaultColor, d.style(19, 0).fg);
    }

    TEST_METHOD(LeftTextIsCutFirst)
    {
        StatusBar bar(2);
        bar.setLeft("a very long branch name");
        bar.setRight("right");
        Drawn d(bar, 12, 1);
        Assert::AreEqual(std::u32string(U"a very right"), d.row(0));
    }
};

TEST_CLASS(CompleterTests)
{
public:
    TEST_METHOD(HiddenUntilTheTriggerIsTyped)
    {
        Prompt p;
        p.ui.render();
        Assert::IsFalse(p.commands->visible);
        Assert::AreEqual(0, p.commands->rect().height);

        p.keys(U"/");
        Assert::IsTrue(p.commands->visible);
        Assert::AreEqual(3, p.commands->count());
        p.ui.render();
        // Its rows are kept while it's open, empty ones too: the prompt doesn't move as matches change.
        Assert::AreEqual(p.commands->maxRows, p.commands->rect().height);
        Assert::IsTrue(hasEvent(p.out, UiEvent::Kind::Query, ""));
    }

    // Regression: a command put back in the prompt by Up (history) opened the list, so the next Up stayed in it.
    TEST_METHOD(TextSetFromOutsideKeepsItClosedUntilEdited)
    {
        Prompt p;
        p.area->setText("/clear");
        p.ui.render();
        Assert::IsFalse(p.commands->visible);

        p.key(Key::Up);
        Assert::IsTrue(hasEvent(p.out, UiEvent::Kind::Terminal, ""));
        Assert::IsFalse(p.commands->visible);
        p.key(Key::Left);
        Assert::IsFalse(p.commands->visible);

        p.key('\b');
        Assert::IsTrue(p.commands->visible);
    }

    TEST_METHOD(FiltersByPrefixThenSubstringThenLetters)
    {
        Prompt p;
        p.keys(U"/h");
        Assert::AreEqual(2, p.commands->count());
        Assert::AreEqual(std::u32string(U"help"), p.commands->selectedLabel());
        Assert::IsTrue(hasEvent(p.out, UiEvent::Kind::Query, "h"));

        p.keys(U"y");
        Assert::AreEqual(1, p.commands->count());
        Assert::AreEqual(std::u32string(U"history"), p.commands->selectedLabel());
    }

    TEST_METHOD(DescriptionsMatchToo)
    {
        Prompt p;
        p.keys(U"/chat");
        Assert::AreEqual(1, p.commands->count());
        Assert::AreEqual(std::u32string(U"clear"), p.commands->selectedLabel());
    }

    // Regression: the list hid when nothing matched (and while entries were refilled), and came back
    // on the next key: the prompt jumped up and down. It stays, same rows, and says so; Enter is the
    // prompt's again, Esc closes it.
    TEST_METHOD(NoMatchKeepsItsRows)
    {
        Prompt p;
        p.keys(U"/h");
        p.ui.render();
        int y = p.area->rect().y;
        p.keys(U"zz");
        Assert::IsTrue(p.commands->visible);
        Assert::AreEqual(0, p.commands->count());
        Assert::AreEqual(y, p.area->rect().y);
        Assert::IsTrue(p.row(p.commands->rect().y).find(U"No matches") != std::u32string::npos);

        p.key('\r');
        Assert::IsTrue(hasEvent(p.out, UiEvent::Kind::Submit, "/hzz"));
    }

    TEST_METHOD(EscClosesAnEmptyList)
    {
        Prompt p;
        p.keys(U"/zz");
        p.key(0x1B);
        Assert::IsFalse(p.commands->visible);
    }

    TEST_METHOD(TabPutsThePickIn)
    {
        Prompt p;
        p.keys(U"/he");
        p.key('\t');
        Assert::AreEqual(std::string("/help "), p.area->text());
        Assert::IsFalse(p.commands->visible);
        Assert::IsTrue(p.ui.focus() == p.area);
    }

    // "/command [args]": the arguments show after the name, dimmed, but only the name goes in.
    TEST_METHOD(ArgumentsShowAfterTheNameButOnlyTheNameGoesIn)
    {
        Prompt p;
        p.commands->addEntry("compact", "Free context", "[focus]");
        p.keys(U"/comp");
        p.ui.render();
        int y = p.commands->rect().y;
        Assert::IsTrue(p.row(y).find(U"/compact [focus]") != std::u32string::npos);
        Assert::IsTrue(p.row(y).find(U"Free context") != std::u32string::npos);

        p.key('	');
        Assert::AreEqual(std::string("/compact "), p.area->text());
    }

    // The arguments aren't matched: "/focus" finds nothing by them.
    TEST_METHOD(ArgumentsAreNotMatched)
    {
        Prompt p;
        p.commands->addEntry("compact", "Free context", "[focus]");
        p.keys(U"/focus");
        Assert::AreEqual(0, p.commands->count());
    }

    // After "/command ", its arguments stay shown while they're typed; Enter sends what's typed.
    TEST_METHOD(ArgumentsStayShownAfterTheCommand)
    {
        Prompt p;
        p.commands->addEntry("compact", "Free context", "[focus]");
        p.keys(U"/compact so");
        Assert::IsTrue(p.commands->visible);
        p.ui.render();
        int y = p.commands->rect().y;
        Assert::IsTrue(p.row(y).find(U"/compact [focus]") != std::u32string::npos);
        Assert::IsTrue(p.row(y).find(U"Free context") != std::u32string::npos);

        p.key('\t');
        Assert::AreEqual(std::string("/compact so"), p.area->text());
        p.key('\r');
        Assert::IsTrue(hasEvent(p.out, UiEvent::Kind::Submit, "/compact so"));
    }

    // Arguments with set values: the typed word filters them, Tab puts the pick in.
    TEST_METHOD(ArgumentChoicesFilterAndTabPutsThemIn)
    {
        Prompt p;
        p.commands->addEntry("mcp", "MCP servers", "[reload]");
        p.commands->setChoices("mcp", { "reload", "restart" });
        p.keys(U"/mcp ");
        Assert::AreEqual(2, p.commands->count());
        p.ui.render();
        int y = p.commands->rect().y;
        Assert::IsTrue(p.row(y).find(U"/mcp reload") != std::u32string::npos);

        p.keys(U"rel");
        Assert::AreEqual(1, p.commands->count());
        p.key('\t');
        Assert::AreEqual(std::string("/mcp reload "), p.area->text());
    }

    // Typed after "/name" while the list shows: Tab picks the command, then its arguments show.
    TEST_METHOD(TabOnACommandShowsItsArguments)
    {
        Prompt p;
        p.commands->addEntry("mcp", "MCP servers", "[reload]");
        p.commands->setChoices("mcp", { "reload" });
        p.keys(U"/mc");
        p.key('\t');
        Assert::AreEqual(std::string("/mcp "), p.area->text());
        Assert::IsTrue(p.commands->visible);
        Assert::AreEqual(1, p.commands->count());
    }

    TEST_METHOD(NoArgumentsNothingShowsAfterTheCommand)
    {
        Prompt p;
        p.keys(U"/help ");
        Assert::IsFalse(p.commands->visible);
    }

    TEST_METHOD(EscHidesTheArgumentsUntilTheCommandIsLeft)
    {
        Prompt p;
        p.commands->addEntry("compact", "Free context", "[focus]");
        p.keys(U"/compact a");
        p.key(0x1B);
        Assert::IsFalse(p.commands->visible);
        p.keys(U"b");
        Assert::IsFalse(p.commands->visible);
    }

    // With only a hint showing, Up and Down are the text's (history).
    TEST_METHOD(AHintLeavesUpAndDownToTheText)
    {
        Prompt p;
        p.commands->addEntry("compact", "Free context", "[focus]");
        p.keys(U"/compact a");
        p.ui.render();
        p.key(Key::Up);
        Assert::IsTrue(hasEvent(p.out, UiEvent::Kind::Terminal, ""));
    }

    TEST_METHOD(DownPicksTheNextOne)
    {
        Prompt p;
        p.keys(U"/");
        p.key(Key::Down);
        p.key('\t');
        Assert::AreEqual(std::string("/history "), p.area->text());
    }

    TEST_METHOD(EnterInsertsOrSubmits)
    {
        Prompt p;
        p.keys(U"/cl");
        p.key('\r');
        Assert::AreEqual(std::string("/clear "), p.area->text());
        Assert::IsFalse(hasEvent(p.out, UiEvent::Kind::Submit, "/clear"));

        p.area->setText("");
        p.commands->submitOnAccept = true;
        p.keys(U"/cl");
        p.key('\r');
        Assert::IsTrue(hasEvent(p.out, UiEvent::Kind::Submit, "/clear"));
        Assert::AreEqual(std::string(), p.area->text());
    }

    TEST_METHOD(EscClosesItForThatWord)
    {
        Prompt p;
        p.keys(U"/h");
        p.key(0x1B);
        Assert::IsFalse(p.commands->visible);
        p.keys(U"e");
        Assert::IsFalse(p.commands->visible);

        // Typing the trigger again brings it back.
        p.key('\b');
        p.key('\b');
        p.key('\b');
        p.keys(U"/");
        Assert::IsTrue(p.commands->visible);
    }

    TEST_METHOD(CommandsOnlyAtTheStart)
    {
        Prompt p;
        p.keys(U"x /h");
        Assert::IsFalse(p.commands->visible);
    }

    TEST_METHOD(FileCompleterWorksInAnyWord)
    {
        Prompt p;
        Completer* files = p.ui.create<Completer>(Ui::RootId);
        files->trigger = U'@';
        files->startOnly = false;
        p.area->addCompleter(files);
        files->addEntry("main.cpp");
        files->addEntry("Makefile");
        files->addEntry("README.md");

        p.keys(U"see @ma");
        Assert::AreEqual(2, files->count());
        p.key('\t');
        Assert::AreEqual(std::string("see @main.cpp "), p.area->text());
    }

    TEST_METHOD(EntriesAddedAfterAQueryShowUp)
    {
        Prompt p;
        p.commands->clearEntries();
        p.keys(U"/x");
        Assert::AreEqual(0, p.commands->count());
        p.commands->addEntry("xray");
        Assert::IsTrue(p.commands->visible);
    }

    TEST_METHOD(UpAndDownAreForTheTextWhenItsClosed)
    {
        Prompt p;
        p.area->setText("a\nb");
        p.key(Key::Up);
        Assert::AreEqual(1, p.area->cursorPos());
    }

    TEST_METHOD(ClickPicks)
    {
        Prompt p;
        p.keys(U"/");
        p.ui.render();
        Rect r = p.commands->contentRect();
        p.ui.dispatch(mouseEvent(MouseButton::Left, r.x + 3, r.y + 2), p.out);
        Assert::AreEqual(std::string("/clear "), p.area->text());
        Assert::IsTrue(p.ui.focus() == p.area);
    }

    TEST_METHOD(RowsShowTriggerLabelAndDescription)
    {
        Prompt p;
        p.keys(U"/");
        p.ui.render();
        int y = p.commands->rect().y;
        std::u32string row = trimRight(p.ui.screen().row(y));
        Assert::AreEqual(std::u32string(U" /help"), row.substr(0, 6));
        Assert::AreNotEqual(std::u32string::npos, row.find(U"Show help"));
    }

    TEST_METHOD(DestroyingEitherSideUnlinks)
    {
        Prompt p;
        p.ui.destroy(p.commands->id());
        p.keys(U"/h");
        Assert::AreEqual(std::string("/h"), p.area->text());

        Prompt q;
        Completer* commands = q.commands;
        q.ui.destroy(q.area->id());
        Assert::IsTrue(commands->owner == nullptr);
    }
};

TEST_CLASS(ToastTests)
{
public:
    TEST_METHOD(ShowsInTheTopRightCorner)
    {
        Ui ui;
        ui.resize(30, 8);
        ui.toast("Saved");
        ui.render();
        Assert::AreEqual(std::u32string(), trimRight(ui.screen().row(0)));
        std::u32string row = trimRight(ui.screen().row(2));
        Assert::AreEqual(std::u32string(U"\x2502 Saved \x2502"), row.substr(row.size() - 9));
        Assert::AreEqual(29, static_cast<int>(row.size()));
    }

    TEST_METHOD(GoesAwayAfterItsTime)
    {
        Ui ui;
        ui.resize(30, 8);
        ui.toast("Saved", 3000);
        Assert::IsTrue(ui.animating());
        ui.render();

        ui.tick(1000);
        ui.tick(3999);
        Assert::AreEqual(1, ui.toastCount());
        ui.tick(4000);
        Assert::AreEqual(0, ui.toastCount());
        Assert::IsTrue(ui.isDirty());
        Assert::IsFalse(ui.animating());
        ui.render();
        Assert::AreEqual(std::u32string(), trimRight(ui.screen().row(2)));
    }

    TEST_METHOD(OnlyTheNewestStay)
    {
        Ui ui;
        ui.resize(30, 20);
        for (int i = 0; i < Ui::MaxToasts + 1; ++i)
            ui.toast(std::to_string(i));
        Assert::AreEqual(Ui::MaxToasts, ui.toastCount());
        ui.render();
        // Oldest gone, so the first box holds "1"; boxes stack three rows apart.
        Assert::AreEqual<uint32_t>(U'1', ui.screen().row(2)[26]);
        Assert::AreEqual<uint32_t>(U'2', ui.screen().row(5)[26]);
    }

    TEST_METHOD(LongTextWraps)
    {
        Ui ui;
        ui.resize(20, 10);
        ui.toast("one two three four");
        ui.render();
        Assert::AreNotEqual(std::u32string::npos, ui.screen().row(2).find(U"one two"));
        Assert::AreNotEqual(std::u32string::npos, ui.screen().row(3).find(U"four"));
    }
};
