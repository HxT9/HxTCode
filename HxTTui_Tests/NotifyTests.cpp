#include "TestHelpers.h"
#include "HxTTui.h"
#include "InputParser.h"
#include "Notify.h"
#include "Terminal.h"
#include "TerminalWindows.h"

#include <functional>
#include <memory>
#include <vector>

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

HxTTuiApp* HxTTui_create_on(std::unique_ptr<Terminal> terminal);

namespace {
    // Hands out the queued events, then quits; keeps what was written and the popups, counts flashes.
    struct RecordingTerminal : Terminal {
        std::vector<TerminalEvent> events;
        size_t next = 0;
        std::string written;
        int flashes = 0;
        // Whether this terminal shows desktop popups itself.
        bool popups = false;
        std::vector<std::string> shown;

        bool initialize() override { return true; }
        void shutdown() override {}
        TerminalSize getSize() override { return { 20, 5 }; }
        void interrupt() override {}
        void writeOutput(const std::string& text) override { written += text; }
        void setClipboard(const std::string&) override {}
        void flash() override { ++flashes; }
        bool popup(const std::string& title, const std::string& body) override
        {
            if (popups)
                shown.push_back(title + "|" + body);
            return popups;
        }

        bool readEvent(TerminalEvent& event, int) override
        {
            event = next < events.size() ? events[next++] : TerminalEvent{ TerminalEventType::Quit };
            return true;
        }
    };

    struct Run {
        RecordingTerminal* terminal;
        HxTTuiApp* app;

        Run()
        {
            auto fake = std::make_unique<RecordingTerminal>();
            terminal = fake.get();
            app = HxTTui_create_on(std::move(fake));
        }
        ~Run() { HxTTui_destroy(app); }
    };

    TerminalEvent focus(bool in)
    {
        TerminalEvent e{ TerminalEventType::Focus };
        e.key = in ? 1 : 0;
        return e;
    }

    std::deque<TerminalEvent> parse(std::string_view bytes)
    {
        InputParser parser;
        std::deque<TerminalEvent> out;
        parser.feed(bytes, out);
        return out;
    }
}

TEST_CLASS(NotifyTests)
{
public:
    TEST_METHOD(TheBellIsBel)
    {
        Assert::AreEqual(std::string("\a"), Notify::sequence("HxTCode", "Done", Notify::Bell));
    }

    TEST_METHOD(SystemSendsBothNotificationForms)
    {
        Assert::AreEqual(std::string("\a\x1b]9;HxTCode: Done\x1b\\\x1b]777;notify;HxTCode;Done\x1b\\"),
            Notify::sequence("HxTCode", "Done", Notify::Bell | Notify::System));
    }

    TEST_METHOD(NothingAsksForNothing)
    {
        Assert::AreEqual(std::string(), Notify::sequence("HxTCode", "Done", 0));
    }

    TEST_METHOD(ControlCharsCantEndTheSequenceEarly)
    {
        std::string out = Notify::sequence("a;b", "x\x1b]0;evil\ay", Notify::System);

        Assert::AreEqual(std::string("\x1b]9;a;b: x ]0;evil y\x1b\\\x1b]777;notify;a b;x ]0;evil y\x1b\\"), out);
    }

    TEST_METHOD(AMessageStartingWithADigitIsNotAConEmuCommand)
    {
        std::string out = Notify::sequence("", "4 files changed", Notify::System);

        Assert::IsTrue(out.starts_with("\x1b]9;- 4 files changed\x1b\\"));
    }

    TEST_METHOD(FocusReportsAreParsed)
    {
        auto out = parse("\x1b[O\x1b[Ia");

        Assert::AreEqual<size_t>(3, out.size());
        Assert::IsTrue(out[0].type == TerminalEventType::Focus);
        Assert::AreEqual(0, out[0].key);
        Assert::IsTrue(out[1].type == TerminalEventType::Focus);
        Assert::AreEqual(1, out[1].key);
        Assert::IsTrue(out[2].type == TerminalEventType::Key);
    }

    TEST_METHOD(TheConsolesFocusRecordsBecomeFocusEvents)
    {
        FOCUS_EVENT_RECORD gained{ TRUE };
        FOCUS_EVENT_RECORD lost{ FALSE };

        Assert::IsTrue(TerminalWindows::focusEvent(gained).type == TerminalEventType::Focus);
        Assert::AreEqual(1, TerminalWindows::focusEvent(gained).key);
        Assert::AreEqual(0, TerminalWindows::focusEvent(lost).key);
    }

    TEST_METHOD(FocusChangesReachTheApp)
    {
        Run run;
        run.terminal->events = { focus(false), focus(true) };
        std::vector<int> seen;
        HxTTui_set_callback(run.app, [](const HxTTuiEvent* e, void* user) {
            if (e->type == HXTTUI_EVENT_FOCUS)
                static_cast<std::vector<int>*>(user)->push_back(e->index);
        }, &seen);

        HxTTui_run(run.app);

        Assert::AreEqual<size_t>(2, seen.size());
        Assert::AreEqual(0, seen[0]);
        Assert::AreEqual(1, seen[1]);
    }

    TEST_METHOD(NotifyWritesTheSequenceAndFlashesForSystem)
    {
        Run run;
        run.terminal->written.clear();

        HxTTui_notify(run.app, "HxTCode", "Done", HXTTUI_NOTIFY_BELL);
        Assert::AreEqual(std::string("\a"), run.terminal->written);
        Assert::AreEqual(0, run.terminal->flashes);

        HxTTui_notify(run.app, "HxTCode", "Done", HXTTUI_NOTIFY_BELL | HXTTUI_NOTIFY_SYSTEM);
        Assert::IsTrue(run.terminal->written.find("\x1b]777;notify;HxTCode;Done") != std::string::npos);
        Assert::AreEqual(1, run.terminal->flashes);
    }

    TEST_METHOD(APopupShownByTheSystemReplacesTheTerminalCodes)
    {
        Run run;
        run.terminal->popups = true;
        run.terminal->written.clear();

        HxTTui_notify(run.app, "HxTCode", "Done", HXTTUI_NOTIFY_BELL | HXTTUI_NOTIFY_SYSTEM);

        Assert::AreEqual(std::string("\a"), run.terminal->written);
        Assert::AreEqual<size_t>(1, run.terminal->shown.size());
        Assert::AreEqual(std::string("HxTCode|Done"), run.terminal->shown[0]);
        Assert::AreEqual(1, run.terminal->flashes);
    }

    TEST_METHOD(TheBellAloneShowsNoPopup)
    {
        Run run;
        run.terminal->popups = true;

        HxTTui_notify(run.app, "HxTCode", "Done", HXTTUI_NOTIFY_BELL);

        Assert::AreEqual<size_t>(0, run.terminal->shown.size());
    }

    TEST_METHOD(PopupTextIsWideAndFitsItsField)
    {
        Assert::AreEqual(std::wstring(L"Caf\u00e9 \u2713"), TerminalWindows::popupText("Caf\xc3\xa9 \xe2\x9c\x93", 64));
        // Room for 5 chars and the terminating zero.
        Assert::AreEqual(std::wstring(L"abcde"), TerminalWindows::popupText("abcdefgh", 6));
        Assert::AreEqual(std::wstring(), TerminalWindows::popupText("", 64));
    }
};
