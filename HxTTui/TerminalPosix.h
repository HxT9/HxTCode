#pragma once
#include "Terminal.h"

#ifndef _WIN32

#include "InputParser.h"

#include <atomic>
#include <csignal>
#include <deque>
#include <termios.h>

class TerminalPosix : public Terminal {
public:
    ~TerminalPosix() override;

    bool initialize() override;
    void shutdown() override;

    TerminalSize getSize() override;

    bool readEvent(TerminalEvent& event, int timeoutMs = -1) override;
    bool hasPending() override { return !pending.empty(); }
    void interrupt() override;

    // Expects UTF-8, may contain VT escape sequences.
    void writeOutput(const std::string& text) override;
    // Through the terminal (OSC 52), so it also works over SSH.
    void setClipboard(const std::string& utf8) override;
    std::string getClipboard() override;

private:
    static void signalHandler(int signal);
    void checkResize();
    void drainWakePipe();

    termios originalTermios{};
    bool initialized = false;
    TerminalSize lastSize{ 0, 0 };
    InputParser parser;
    std::deque<TerminalEvent> pending;
    std::atomic<bool> interruptRequested{ false };

    // Signal handlers can only reach static state.
    inline static int wakeRead = -1;
    inline static int wakeWrite = -1;
    inline static volatile sig_atomic_t resized = 0;
    inline static volatile sig_atomic_t closeRequested = 0;
};

#endif
