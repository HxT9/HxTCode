#pragma once
#include "Terminal.h"

#ifdef _WIN32

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <Windows.h>

#include <atomic>
#include <deque>

class TerminalWindows : public Terminal {
public:
    ~TerminalWindows() override;

    bool initialize() override;
    void shutdown() override;

    TerminalSize getSize() override;

    bool readEvent(TerminalEvent& event, int timeoutMs = -1) override;
    bool hasPending() override { return !pending.empty(); }
    void interrupt() override;

    // Expects UTF-8, may contain VT escape sequences.
    void writeOutput(const std::string& text) override;
    // Win32 clipboard: works in any console host.
    void setClipboard(const std::string& utf8) override;
    std::string getClipboard() override;
    void flash() override;
    bool popup(const std::string& title, const std::string& body) override;

    // UTF-8 text as wide chars that fit a field of `size` (with its terminating zero).
    static std::wstring popupText(const std::string& utf8, size_t size);

    // The key a virtual key code stands for, 0 when the char it typed says it instead.
    static int virtualKey(WORD vk);
    // The console's focus record (it sends one when the window gets or loses the focus) as an event.
    static TerminalEvent focusEvent(const FOCUS_EVENT_RECORD& focus);

private:
    static BOOL WINAPI ctrlHandler(DWORD ctrlType);

    void translate(const INPUT_RECORD& record);
    void translateKey(const KEY_EVENT_RECORD& key);
    void translateMouse(const MOUSE_EVENT_RECORD& mouse);
    void checkResize();
    void removePopup();

    HANDLE in = INVALID_HANDLE_VALUE;
    HANDLE out = INVALID_HANDLE_VALUE;
    DWORD originalInMode = 0;
    DWORD originalOutMode = 0;
    UINT originalInCodePage = 0;
    UINT originalOutCodePage = 0;
    bool initialized = false;
    HANDLE wakeEvent = nullptr;
    // Owns the clipboard data we set: SetClipboardData needs a window.
    HWND clipboardOwner = nullptr;
    // Owns the tray icon popups show from; the icon stays until the window is focused again.
    HWND popupOwner = nullptr;
    bool popupShown = false;

    TerminalSize lastSize{ 0, 0 };
    wchar_t pendingHighSurrogate = 0;
    int heldButtons = 0;
    std::deque<TerminalEvent> pending;

    // Ctrl handler runs on its own thread and may outlive the instance, so its state is static.
    inline static std::atomic<bool> closeRequested{ false };
    inline static HANDLE shutdownDone = nullptr;
};

#endif
