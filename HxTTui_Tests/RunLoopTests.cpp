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

        bool initialize() override { return true; }
        void shutdown() override {}
        TerminalSize getSize() override { return { 20, 5 }; }
        void interrupt() override {}
        void writeOutput(const std::string&) override {}
        void setClipboard(const std::string&) override {}

        bool readEvent(TerminalEvent& event, int) override
        {
            if (reads >= static_cast<int>(steps.size())) {
                event = { TerminalEventType::Quit };
                return true;
            }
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
