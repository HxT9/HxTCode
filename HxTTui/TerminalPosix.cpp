#include "TerminalPosix.h"

#ifndef _WIN32

#include "Clipboard.h"

#include <algorithm>
#include <cerrno>
#include <cstdio>
#include <chrono>
#include <csignal>
#include <iterator>
#include <fcntl.h>
#include <poll.h>
#include <sys/ioctl.h>
#include <unistd.h>

namespace {
    // How long a lone ESC waits for the rest of a sequence before it counts as the Esc key.
    constexpr int EscapeTimeoutMs = 30;

    // Alternate screen, mouse (clicks, drags, SGR encoding with no 223-column limit), bracketed paste,
    // focus reports.
    constexpr const char* EnterSequence = "\x1b[?1049h\x1b[2J\x1b[H\x1b[?1000h\x1b[?1002h\x1b[?1006h\x1b[?2004h\x1b[?1004h";
    constexpr const char* LeaveSequence = "\x1b[?1004l\x1b[?2004l\x1b[?1006l\x1b[?1002l\x1b[?1000l\x1b[0m\x1b[?25h\x1b[?1049l";

    constexpr int handledSignals[] = { SIGWINCH, SIGTERM, SIGHUP, SIGINT, SIGQUIT };
    struct sigaction previousActions[std::size(handledSignals)];

    int64_t nowMs()
    {
        using namespace std::chrono;
        return duration_cast<milliseconds>(steady_clock::now().time_since_epoch()).count();
    }

    bool makePipe(int& readEnd, int& writeEnd)
    {
        int fds[2];
        if (pipe(fds) != 0)
            return false;
        for (int fd : fds) {
            fcntl(fd, F_SETFL, fcntl(fd, F_GETFL) | O_NONBLOCK);
            fcntl(fd, F_SETFD, FD_CLOEXEC);
        }
        readEnd = fds[0];
        writeEnd = fds[1];
        return true;
    }
}

TerminalPosix::~TerminalPosix()
{
    shutdown();
}

void TerminalPosix::signalHandler(int signal)
{
    if (signal == SIGWINCH)
        resized = 1;
    else
        closeRequested = 1;

    // Only async-signal-safe calls in here.
    int savedErrno = errno;
    if (wakeWrite >= 0) {
        char byte = 's';
        [[maybe_unused]] ssize_t ignored = write(wakeWrite, &byte, 1);
    }
    errno = savedErrno;
}

bool TerminalPosix::initialize()
{
    if (initialized)
        return true;

    if (!isatty(STDIN_FILENO) || !isatty(STDOUT_FILENO))
        return false;
    if (tcgetattr(STDIN_FILENO, &originalTermios) != 0)
        return false;
    if (!makePipe(wakeRead, wakeWrite))
        return false;

    // Raw mode: no echo, no line buffering, Ctrl+C/Ctrl+Z as keys, no output post-processing
    // (\n doesn't return the carriage, like the Windows backend).
    termios raw = originalTermios;
    raw.c_iflag &= ~(BRKINT | ICRNL | INPCK | ISTRIP | IXON);
    raw.c_oflag &= ~OPOST;
    raw.c_cflag |= CS8;
    raw.c_lflag &= ~(ECHO | ICANON | IEXTEN | ISIG);
    raw.c_cc[VMIN] = 1;
    raw.c_cc[VTIME] = 0;
    if (tcsetattr(STDIN_FILENO, TCSAFLUSH, &raw) != 0) {
        close(wakeRead);
        close(wakeWrite);
        wakeRead = wakeWrite = -1;
        return false;
    }

    resized = 0;
    closeRequested = 0;
    interruptRequested = false;
    struct sigaction action {};
    action.sa_handler = signalHandler;
    sigemptyset(&action.sa_mask);
    for (size_t i = 0; i < std::size(handledSignals); ++i)
        sigaction(handledSignals[i], &action, &previousActions[i]);

    pending.clear();
    parser = InputParser();
    initialized = true;

    writeOutput(EnterSequence);
    lastSize = getSize();
    return true;
}

void TerminalPosix::shutdown()
{
    if (!initialized)
        return;

    writeOutput(LeaveSequence);
    tcsetattr(STDIN_FILENO, TCSAFLUSH, &originalTermios);

    for (size_t i = 0; i < std::size(handledSignals); ++i)
        sigaction(handledSignals[i], &previousActions[i], nullptr);

    int readEnd = wakeRead;
    int writeEnd = wakeWrite;
    wakeRead = wakeWrite = -1;
    close(readEnd);
    close(writeEnd);

    initialized = false;
}

TerminalSize TerminalPosix::getSize()
{
    winsize size{};
    if (ioctl(STDOUT_FILENO, TIOCGWINSZ, &size) != 0)
        return { 0, 0 };
    return { size.ws_col, size.ws_row };
}

void TerminalPosix::checkResize()
{
    TerminalSize size = getSize();
    if (size.width == lastSize.width && size.height == lastSize.height)
        return;

    lastSize = size;

    TerminalEvent event{ TerminalEventType::Resize };
    event.width = size.width;
    event.height = size.height;
    pending.push_back(event);
}

void TerminalPosix::drainWakePipe()
{
    char bytes[64];
    while (read(wakeRead, bytes, sizeof(bytes)) > 0) {
    }
}

bool TerminalPosix::readEvent(TerminalEvent& event, int timeoutMs)
{
    if (!initialized)
        return fail();

    int64_t deadline = timeoutMs >= 0 ? nowMs() + timeoutMs : 0;

    while (pending.empty()) {
        if (closeRequested) {
            event = { TerminalEventType::Quit };
            return true;
        }
        if (resized) {
            resized = 0;
            checkResize();
            continue;
        }

        int wait = -1;
        if (timeoutMs >= 0) {
            int64_t left = deadline - nowMs();
            if (left <= 0 && !parser.pending()) {
                event = { TerminalEventType::Tick };
                return true;
            }
            wait = static_cast<int>(left > 0 ? left : 0);
        }
        if (parser.pending())
            wait = wait < 0 ? EscapeTimeoutMs : std::min(wait, EscapeTimeoutMs);

        pollfd fds[2] = {
            { wakeRead, POLLIN, 0 },
            { STDIN_FILENO, POLLIN, 0 },
        };
        int ready = poll(fds, 2, wait);
        if (ready < 0) {
            if (errno == EINTR)
                continue;
            return fail();
        }

        if (ready == 0) {
            // A half sequence went quiet: take it literally (lone ESC = Esc key).
            if (parser.pending())
                parser.flush(pending);
            continue;
        }

        if (fds[1].revents & (POLLIN | POLLHUP)) {
            char bytes[4096];
            ssize_t count = read(STDIN_FILENO, bytes, sizeof(bytes));
            if (count < 0) {
                if (errno == EINTR || errno == EAGAIN)
                    continue;
                return fail();
            }
            if (count == 0) {
                // The terminal went away.
                event = { TerminalEventType::Quit };
                return true;
            }
            parser.feed(std::string_view(bytes, static_cast<size_t>(count)), pending);
        }

        // Input first: while posts keep coming (a streaming answer), each one wakes the loop, and with
        // the wake-up first, keys and the mouse waited until the posts stopped. A wake-up left behind
        // is seen at the next call (the pipe stays readable).
        if (pending.empty() && (fds[0].revents & POLLIN)) {
            drainWakePipe();
            if (interruptRequested.exchange(false))
                return false;
        }
    }

    event = pending.front();
    pending.pop_front();
    return true;
}

void TerminalPosix::interrupt()
{
    interruptRequested = true;
    int fd = wakeWrite;
    if (fd >= 0) {
        char byte = 'i';
        [[maybe_unused]] ssize_t ignored = write(fd, &byte, 1);
    }
}

void TerminalPosix::setClipboard(const std::string& utf8)
{
    writeOutput(osc52(utf8));
}

std::string TerminalPosix::getClipboard()
{
    // Terminals rarely let apps read the clipboard (OSC 52 queries), so ask the desktop's tools.
    static const char* const readers[] = {
        "wl-paste --no-newline 2>/dev/null",
        "xclip -selection clipboard -o 2>/dev/null",
        "xsel --clipboard --output 2>/dev/null",
        "pbpaste 2>/dev/null",
    };
    for (const char* command : readers) {
        FILE* pipe = popen(command, "r");
        if (!pipe)
            continue;
        std::string text;
        char buffer[4096];
        size_t read;
        while ((read = fread(buffer, 1, sizeof buffer, pipe)) > 0)
            text.append(buffer, read);
        if (pclose(pipe) == 0 && !text.empty())
            return text;
    }
    return {};
}

void TerminalPosix::writeOutput(const std::string& text)
{
    const char* data = text.data();
    size_t left = text.size();
    while (left > 0) {
        ssize_t written = write(STDOUT_FILENO, data, left);
        if (written < 0) {
            if (errno == EINTR)
                continue;
            return;
        }
        data += written;
        left -= static_cast<size_t>(written);
    }
}

#endif
