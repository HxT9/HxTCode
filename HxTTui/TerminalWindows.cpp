#include "TerminalWindows.h"

#ifdef _WIN32

#include "InputParser.h"

#include <shellapi.h>

#include <algorithm>

namespace {
    // A burst ending in Enter waits this long for more input, in case it's the first part of a paste.
    constexpr DWORD PasteSettleMs = 15;

    bool burstEndsInEnter(const std::deque<TerminalEvent>& events, size_t from)
    {
        if (events.size() < from + 2)
            return false;
        const TerminalEvent& last = events.back();
        const TerminalEvent& before = events[events.size() - 2];
        return last.type == TerminalEventType::Key && last.key == '\r'
            && before.type == TerminalEventType::Key && before.key >= 0x20 && before.key < Key::Up;
    }

    int translateModifiers(DWORD state)
    {
        int mods = Modifier::None;
        if (state & SHIFT_PRESSED)
            mods |= Modifier::Shift;
        if (state & (LEFT_ALT_PRESSED | RIGHT_ALT_PRESSED))
            mods |= Modifier::Alt;
        if (state & (LEFT_CTRL_PRESSED | RIGHT_CTRL_PRESSED))
            mods |= Modifier::Ctrl;
        return mods;
    }

    int translateVirtualKey(WORD vk)
    {
        switch (vk) {
        case VK_UP:     return Key::Up;
        case VK_DOWN:   return Key::Down;
        case VK_LEFT:   return Key::Left;
        case VK_RIGHT:  return Key::Right;
        case VK_HOME:   return Key::Home;
        case VK_END:    return Key::End;
        case VK_PRIOR:  return Key::PageUp;
        case VK_NEXT:   return Key::PageDown;
        case VK_INSERT: return Key::Insert;
        case VK_DELETE: return Key::Delete;
        // Ctrl+Backspace types 0x7F, not 0x08: go by the key so Ctrl stays a modifier.
        case VK_BACK:   return '\b';
        }
        if (vk >= VK_F1 && vk <= VK_F12)
            return Key::F1 + (vk - VK_F1);
        return 0;
    }
}

int TerminalWindows::virtualKey(WORD vk)
{
    return translateVirtualKey(vk);
}

TerminalWindows::~TerminalWindows()
{
    shutdown();
    if (wakeEvent)
        CloseHandle(wakeEvent);
    if (clipboardOwner)
        DestroyWindow(clipboardOwner);
    removePopup();
    if (popupOwner)
        DestroyWindow(popupOwner);
}

bool TerminalWindows::initialize()
{
    if (initialized)
        return true;

    in = GetStdHandle(STD_INPUT_HANDLE);
    out = GetStdHandle(STD_OUTPUT_HANDLE);
    if (in == INVALID_HANDLE_VALUE || in == nullptr || out == INVALID_HANDLE_VALUE || out == nullptr)
        return false;

    // Fails when stdin/stdout are redirected: we need a real console.
    if (!GetConsoleMode(in, &originalInMode) || !GetConsoleMode(out, &originalOutMode))
        return false;

    originalInCodePage = GetConsoleCP();
    originalOutCodePage = GetConsoleOutputCP();

    DWORD outMode = originalOutMode | ENABLE_PROCESSED_OUTPUT | ENABLE_VIRTUAL_TERMINAL_PROCESSING | DISABLE_NEWLINE_AUTO_RETURN;
    if (!SetConsoleMode(out, outMode))
        return false;

    // Raw input: no line buffering, no echo, Ctrl+C delivered as a key, quick edit off so the mouse reaches us.
    DWORD inMode = ENABLE_WINDOW_INPUT | ENABLE_MOUSE_INPUT | ENABLE_EXTENDED_FLAGS;
    if (!SetConsoleMode(in, inMode)) {
        SetConsoleMode(out, originalOutMode);
        return false;
    }

    SetConsoleCP(CP_UTF8);
    SetConsoleOutputCP(CP_UTF8);

    if (!shutdownDone)
        shutdownDone = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    ResetEvent(shutdownDone);
    closeRequested = false;

    if (!wakeEvent)
        wakeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    ResetEvent(wakeEvent);
    SetConsoleCtrlHandler(ctrlHandler, TRUE);

    FlushConsoleInputBuffer(in);
    pending.clear();
    pendingHighSurrogate = 0;
    heldButtons = 0;
    initialized = true;

    // Alternate screen buffer, so the user's scrollback is untouched on exit.
    writeOutput("\x1b[?1049h\x1b[2J\x1b[H");
    lastSize = getSize();
    return true;
}

void TerminalWindows::shutdown()
{
    if (!initialized)
        return;

    writeOutput("\x1b[0m\x1b[?25h\x1b[?1049l");

    SetConsoleMode(in, originalInMode);
    SetConsoleMode(out, originalOutMode);
    SetConsoleCP(originalInCodePage);
    SetConsoleOutputCP(originalOutCodePage);

    initialized = false;

    // Release a pending close handler before unregistering it.
    SetEvent(shutdownDone);
    SetConsoleCtrlHandler(ctrlHandler, FALSE);
}

TerminalSize TerminalWindows::getSize()
{
    CONSOLE_SCREEN_BUFFER_INFO info;
    if (!GetConsoleScreenBufferInfo(out, &info))
        return { 0, 0 };

    return {
        info.srWindow.Right - info.srWindow.Left + 1,
        info.srWindow.Bottom - info.srWindow.Top + 1
    };
}

bool TerminalWindows::readEvent(TerminalEvent& event, int timeoutMs)
{
    if (!initialized)
        return fail();

    ULONGLONG deadline = timeoutMs >= 0 ? GetTickCount64() + timeoutMs : 0;

    while (pending.empty()) {
        if (closeRequested) {
            event = { TerminalEventType::Quit };
            return true;
        }

        // Some hosts resize the window without sending a buffer size event, so poll too.
        checkResize();
        if (!pending.empty())
            break;

        DWORD slice = 100;
        if (timeoutMs >= 0) {
            ULONGLONG now = GetTickCount64();
            if (now >= deadline) {
                event = { TerminalEventType::Tick };
                return true;
            }
            slice = static_cast<DWORD>(std::min<ULONGLONG>(slice, deadline - now));
        }

        // Input first: while posts keep coming (a streaming answer), each one wakes the loop, and with
        // the wake-up first, keys and the mouse waited until the posts stopped. A wake-up left behind
        // is seen at the next call.
        HANDLE handles[] = { in, wakeEvent };
        DWORD wait = WaitForMultipleObjects(2, handles, FALSE, slice);
        if (wait == WAIT_TIMEOUT)
            continue;
        if (wait == WAIT_OBJECT_0 + 1)
            return false;
        if (wait != WAIT_OBJECT_0)
            return fail();

        // The console has no paste markers: a paste is a burst of keys. Read all of it, then group it.
        size_t before = pending.size();
        while (true) {
            INPUT_RECORD records[64];
            DWORD count = 0;
            if (!ReadConsoleInputW(in, records, static_cast<DWORD>(std::size(records)), &count))
                return fail();
            for (DWORD i = 0; i < count; ++i)
                translate(records[i]);

            DWORD more = 0;
            if (!GetNumberOfConsoleInputEvents(in, &more))
                break;
            if (more == 0 && !(burstEndsInEnter(pending, before) && WaitForSingleObject(in, PasteSettleMs) == WAIT_OBJECT_0))
                break;
        }
        groupPastes(pending, before);
    }

    event = pending.front();
    pending.pop_front();
    return true;
}

void TerminalWindows::interrupt()
{
    if (wakeEvent)
        SetEvent(wakeEvent);
}

void TerminalWindows::writeOutput(const std::string& text)
{
    if (out == INVALID_HANDLE_VALUE || out == nullptr)
        return;

    // WriteFile reports bytes written; WriteConsoleA under CP_UTF8 can report characters instead.
    const char* data = text.data();
    size_t left = text.size();
    while (left > 0) {
        DWORD chunk = static_cast<DWORD>(std::min<size_t>(left, 1 << 20));
        DWORD written = 0;
        if (!WriteFile(out, data, chunk, &written, nullptr) || written == 0)
            return;
        data += written;
        left -= written;
    }
}

void TerminalWindows::setClipboard(const std::string& utf8)
{
    // Windows apps expect CRLF line breaks.
    std::string text;
    for (size_t i = 0; i < utf8.size(); ++i) {
        if (utf8[i] == '\n' && (i == 0 || utf8[i - 1] != '\r'))
            text += '\r';
        text += utf8[i];
    }

    int length = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    HGLOBAL memory = GlobalAlloc(GMEM_MOVEABLE, (static_cast<size_t>(length) + 1) * sizeof(wchar_t));
    if (!memory)
        return;
    auto* wide = static_cast<wchar_t*>(GlobalLock(memory));
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), wide, length);
    wide[length] = L'\0';
    GlobalUnlock(memory);

    if (!clipboardOwner)
        clipboardOwner = CreateWindowExW(0, L"STATIC", L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, nullptr, nullptr);
    if (!OpenClipboard(clipboardOwner)) {
        GlobalFree(memory);
        return;
    }
    EmptyClipboard();
    // On success the clipboard owns the memory.
    if (!SetClipboardData(CF_UNICODETEXT, memory))
        GlobalFree(memory);
    CloseClipboard();
}

std::string TerminalWindows::getClipboard()
{
    if (!clipboardOwner)
        clipboardOwner = CreateWindowExW(0, L"STATIC", L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, nullptr, nullptr);
    if (!OpenClipboard(clipboardOwner))
        return {};
    std::string text;
    if (HANDLE data = GetClipboardData(CF_UNICODETEXT)) {
        if (const auto* wide = static_cast<const wchar_t*>(GlobalLock(data))) {
            int wideLength = static_cast<int>(wcslen(wide));
            int length = WideCharToMultiByte(CP_UTF8, 0, wide, wideLength, nullptr, 0, nullptr, nullptr);
            text.resize(length);
            WideCharToMultiByte(CP_UTF8, 0, wide, wideLength, text.data(), length, nullptr, nullptr);
            GlobalUnlock(data);
        }
    }
    CloseClipboard();

    // Windows apps write CRLF.
    std::string lines;
    lines.reserve(text.size());
    for (size_t i = 0; i < text.size(); ++i)
        if (!(text[i] == '\r' && i + 1 < text.size() && text[i + 1] == '\n'))
            lines += text[i];
    return lines;
}

BOOL WINAPI TerminalWindows::ctrlHandler(DWORD ctrlType)
{
    switch (ctrlType) {
    case CTRL_C_EVENT:
    case CTRL_BREAK_EVENT:
        closeRequested = true;
        return TRUE;
    case CTRL_CLOSE_EVENT:
    case CTRL_LOGOFF_EVENT:
    case CTRL_SHUTDOWN_EVENT:
        closeRequested = true;
        // The process is killed as soon as this returns: give the app time to restore the console.
        WaitForSingleObject(shutdownDone, 4000);
        return TRUE;
    }
    return FALSE;
}

void TerminalWindows::translate(const INPUT_RECORD& record)
{
    switch (record.EventType) {
    case KEY_EVENT:
        translateKey(record.Event.KeyEvent);
        break;
    case MOUSE_EVENT:
        translateMouse(record.Event.MouseEvent);
        break;
    case WINDOW_BUFFER_SIZE_EVENT:
        checkResize();
        break;
    case FOCUS_EVENT:
        // The user is back: the popup's icon has done its job.
        if (record.Event.FocusEvent.bSetFocus)
            removePopup();
        pending.push_back(focusEvent(record.Event.FocusEvent));
        break;
    }
}

TerminalEvent TerminalWindows::focusEvent(const FOCUS_EVENT_RECORD& focus)
{
    TerminalEvent event{ TerminalEventType::Focus };
    event.key = focus.bSetFocus ? 1 : 0;
    return event;
}

void TerminalWindows::flash()
{
    // The console's window; under Windows Terminal a hidden stand-in, where this does nothing harmful.
    HWND window = GetConsoleWindow();
    if (!window)
        return;
    FLASHWINFO info{ sizeof(info) };
    info.hwnd = window;
    // Flash the taskbar button until the window comes to the front.
    info.dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG;
    FlashWindowEx(&info);
}

std::wstring TerminalWindows::popupText(const std::string& utf8, size_t size)
{
    int length = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
    std::wstring wide(length, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), wide.data(), length);
    if (wide.size() >= size)
        wide.resize(size - 1);
    return wide;
}

bool TerminalWindows::popup(const std::string& title, const std::string& body)
{
    // A tray icon's balloon: Windows shows it as a notification, whatever terminal runs the app.
    if (!popupOwner)
        popupOwner = CreateWindowExW(0, L"STATIC", L"", 0, 0, 0, 0, 0, nullptr, nullptr, nullptr, nullptr);
    if (!popupOwner)
        return false;
    NOTIFYICONDATAW data{ sizeof(data) };
    data.hWnd = popupOwner;
    data.uID = 1;
    data.uFlags = NIF_ICON | NIF_TIP | NIF_INFO;
    wchar_t exe[MAX_PATH]{};
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    data.hIcon = ExtractIconW(GetModuleHandleW(nullptr), exe, 0);
    if (!data.hIcon || data.hIcon == reinterpret_cast<HICON>(1))
        data.hIcon = LoadIconW(nullptr, IDI_APPLICATION);
    std::wstring tip = popupText(title, std::size(data.szTip));
    std::copy(tip.begin(), tip.end(), data.szTip);
    std::wstring head = popupText(title, std::size(data.szInfoTitle));
    std::copy(head.begin(), head.end(), data.szInfoTitle);
    std::wstring text = popupText(body, std::size(data.szInfo));
    std::copy(text.begin(), text.end(), data.szInfo);
    data.dwInfoFlags = NIIF_INFO | NIIF_RESPECT_QUIET_TIME;
    bool shown = Shell_NotifyIconW(popupShown ? NIM_MODIFY : NIM_ADD, &data);
    if (!shown && popupShown)
        shown = Shell_NotifyIconW(NIM_ADD, &data);
    popupShown = popupShown || shown;
    return shown;
}

void TerminalWindows::removePopup()
{
    if (!popupShown)
        return;
    NOTIFYICONDATAW data{ sizeof(data) };
    data.hWnd = popupOwner;
    data.uID = 1;
    Shell_NotifyIconW(NIM_DELETE, &data);
    popupShown = false;
}

void TerminalWindows::translateKey(const KEY_EVENT_RECORD& key)
{
    wchar_t ch = key.uChar.UnicodeChar;

    // Alt+Numpad composition delivers the character on the Alt key-up.
    bool altComposed = !key.bKeyDown && key.wVirtualKeyCode == VK_MENU && ch != 0;
    if (!key.bKeyDown && !altComposed)
        return;

    int mods = translateModifiers(key.dwControlKeyState);
    int code = translateVirtualKey(key.wVirtualKeyCode);

    if (code == 0) {
        if (ch == 0)
            return; // modifier-only press, dead key, etc.

        if (ch >= 0xD800 && ch <= 0xDBFF) {
            pendingHighSurrogate = ch;
            return;
        }
        if (ch >= 0xDC00 && ch <= 0xDFFF) {
            if (!pendingHighSurrogate)
                return;
            code = 0x10000 + ((pendingHighSurrogate - 0xD800) << 10) + (ch - 0xDC00);
        }
        else {
            code = ch;
        }
        pendingHighSurrogate = 0;

        // AltGr is reported as Ctrl+RightAlt: drop both when it produced a printable char (e.g. '@' on IT layouts).
        bool altGr = (key.dwControlKeyState & RIGHT_ALT_PRESSED) && (key.dwControlKeyState & LEFT_CTRL_PRESSED);
        if (altGr && code >= 0x20)
            mods &= ~(Modifier::Ctrl | Modifier::Alt);
        if (altComposed)
            mods &= ~Modifier::Alt;
    }

    TerminalEvent event{ TerminalEventType::Key };
    event.key = code;
    event.modifiers = mods;

    WORD repeat = std::max<WORD>(key.wRepeatCount, 1);
    for (WORD i = 0; i < repeat; ++i)
        pending.push_back(event);
}

void TerminalWindows::translateMouse(const MOUSE_EVENT_RECORD& mouse)
{
    if (mouse.dwEventFlags & MOUSE_HWHEELED)
        return;

    TerminalEvent event{ TerminalEventType::Mouse };
    event.modifiers = translateModifiers(mouse.dwControlKeyState);

    if (mouse.dwEventFlags & MOUSE_WHEELED) {
        short delta = static_cast<short>(HIWORD(mouse.dwButtonState));
        event.key = delta > 0 ? MouseButton::WheelUp : MouseButton::WheelDown;
        event.mouse = MouseAction::Wheel;
    }
    else {
        int held = MouseButton::None;
        if (mouse.dwButtonState & FROM_LEFT_1ST_BUTTON_PRESSED)
            held |= MouseButton::Left;
        if (mouse.dwButtonState & RIGHTMOST_BUTTON_PRESSED)
            held |= MouseButton::Right;
        if (mouse.dwButtonState & FROM_LEFT_2ND_BUTTON_PRESSED)
            held |= MouseButton::Middle;

        int previous = heldButtons;
        heldButtons = held;

        if (mouse.dwEventFlags & MOUSE_MOVED) {
            // Hover without buttons is noise for now.
            if (held == MouseButton::None)
                return;
            event.key = held;
            event.mouse = MouseAction::Drag;
        }
        else if (int pressed = held & ~previous) {
            event.key = pressed;
            event.mouse = MouseAction::Press;
        }
        else if (int released = previous & ~held) {
            event.key = released;
            event.mouse = MouseAction::Release;
        }
        else if (mouse.dwEventFlags & DOUBLE_CLICK) {
            // Second click of a double click: buttons look unchanged, but it's a press.
            event.key = held;
            event.mouse = MouseAction::Press;
        }
        else {
            return;
        }
    }

    // Mouse coordinates are buffer-relative; convert to the visible window.
    CONSOLE_SCREEN_BUFFER_INFO info;
    SHORT left = 0, top = 0;
    if (GetConsoleScreenBufferInfo(out, &info)) {
        left = info.srWindow.Left;
        top = info.srWindow.Top;
    }
    event.x = mouse.dwMousePosition.X - left;
    event.y = mouse.dwMousePosition.Y - top;

    pending.push_back(event);
}

void TerminalWindows::checkResize()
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

#endif
