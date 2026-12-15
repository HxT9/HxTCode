#include "TestHelpers.h"
#include "HxTTui.h"
#include "Terminal.h"

#include <functional>
#include <memory>

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

HxTTuiApp* HxTTui_create_on(std::unique_ptr<Terminal> terminal);

namespace {
    // Each readEvent runs the next step; past the last one it quits.
    struct FakeTerminal : Terminal {
        std::vector<std::function<bool(FakeTerminal&, TerminalEvent&)>> steps;
        int reads = 0;
        // Steps that are already waiting (a burst of keys), so hasPending says so.
        int waiting = 0;
        int writes = 0;
        bool hasPending() override { return waiting > 0 && reads < static_cast<int>(steps.size()); }

        bool initialize() override { return true; }
        void shutdown() override {}
        TerminalSize getSize() override { return { 20, 5 }; }
        void interrupt() override {}
        void writeOutput(const std::string&) override { ++writes; }
        void setClipboard(const std::string&) override {}

        bool readEvent(TerminalEvent& event, int) override
        {
            if (reads >= static_cast<int>(steps.size())) {
                event = { TerminalEventType::Quit };
                return true;
            }
            if (waiting > 0 && reads > 0)
                --waiting;
            return steps[reads++](*this, event);
        }

        bool breakDown() { return fail(); }
    };

    struct Run {
        FakeTerminal* terminal;
        HxTTuiApp* app;

        Run()
        {
            auto fake = std::make_unique<FakeTerminal>();
            terminal = fake.get();
            app = HxTTui_create_on(std::move(fake));
        }
        ~Run() { HxTTui_destroy(app); }
    };

    // A wake-up whose post already ran: interrupt() fires once per post, the loop may run several posts at once.
    bool staleWake(FakeTerminal&, TerminalEvent&) { return false; }
}

TEST_CLASS(RunLoopTests)
{
public:
    // Regression: two posts close together left a wake-up with no post behind it, and the app quit by itself.
    TEST_METHOD(AWakeUpWithNothingPostedKeepsRunning)
    {
        Run run;
        run.terminal->steps = { staleWake, staleWake };

        Assert::AreEqual(0, HxTTui_run(run.app));
        Assert::AreEqual(2, run.terminal->reads);
    }

    TEST_METHOD(ABrokenConsoleEndsTheRun)
    {
        Run run;
        run.terminal->steps = { [](FakeTerminal& t, TerminalEvent&) { return t.breakDown(); }, staleWake };

        Assert::AreEqual(-1, HxTTui_run(run.app));
        Assert::AreEqual(1, run.terminal->reads);
    }

    // Regression: a paste on one line comes as one key each, and every key drew the whole screen; with
    // a big chat that made a paste crawl in. Keys already waiting are all handled, then drawn once.
    TEST_METHOD(KeysAlreadyWaitingAreDrawnOnce)
    {
        Run run;
        long area = HxTTui_text_area_create(run.app, HxTTui_root(run.app));
        HxTTui_set_focus(run.app, area);
        auto key = [](char32_t c) {
            return [c](FakeTerminal&, TerminalEvent& e) { e = { TerminalEventType::Key, static_cast<int>(c) }; return true; };
        };
        run.terminal->steps = { key(U'a'), key(U'b'), key(U'c'), key(U'd'), key(U'e') };
        run.terminal->waiting = 4;

        HxTTui_run(run.app);

        char text[16] = {};
        HxTTui_get_text(run.app, area, text, sizeof text);
        Assert::AreEqual("abcde", text);
        // The first frame, then one for the five keys (the quit after them may draw one more).
        Assert::IsTrue(run.terminal->writes <= 3, std::to_wstring(run.terminal->writes).c_str());
    }

    TEST_METHOD(PostsRunOnTheLoop)
    {
        Run run;
        int ran = 0;
        HxTTui_post(run.app, [](HxTTuiApp*, void* count) { ++*static_cast<int*>(count); }, &ran);
        run.terminal->steps = { staleWake };

        HxTTui_run(run.app);

        Assert::AreEqual(1, ran);
    }
};
