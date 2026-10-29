#include "TestHelpers.h"
#include "TerminalWindows.h"

#include <cstring>
#include <optional>

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    std::optional<std::wstring> readClipboard()
    {
        if (!OpenClipboard(nullptr))
            return std::nullopt;
        std::optional<std::wstring> text;
        if (HANDLE data = GetClipboardData(CF_UNICODETEXT)) {
            if (auto* chars = static_cast<const wchar_t*>(GlobalLock(data))) {
                text = chars;
                GlobalUnlock(data);
            }
        }
        CloseClipboard();
        return text;
    }

    void writeClipboard(const std::wstring& text)
    {
        HGLOBAL memory = GlobalAlloc(GMEM_MOVEABLE, (text.size() + 1) * sizeof(wchar_t));
        if (!memory)
            return;
        std::memcpy(GlobalLock(memory), text.c_str(), (text.size() + 1) * sizeof(wchar_t));
        GlobalUnlock(memory);
        if (OpenClipboard(nullptr)) {
            EmptyClipboard();
            if (!SetClipboardData(CF_UNICODETEXT, memory))
                GlobalFree(memory);
            CloseClipboard();
        }
        else {
            GlobalFree(memory);
        }
    }
}

TEST_CLASS(WindowsKeyTests)
{
public:
    // The console gives Ctrl+Backspace as char 0x7F: the key, not the char, says what it is.
    TEST_METHOD(BackspaceKeyIsBackspaceWhateverTheChar)
    {
        Assert::AreEqual(static_cast<int>('\b'), TerminalWindows::virtualKey(VK_BACK));
        Assert::AreEqual(0, TerminalWindows::virtualKey('A'));
    }
};

// Integration: goes through the real Win32 clipboard. The user's clipboard text is put back afterwards.
TEST_CLASS(WindowsClipboardTests)
{
public:
    TEST_METHOD(CopiedTextLandsOnTheClipboardWithCrlf)
    {
        std::optional<std::wstring> saved = readClipboard();

        TerminalWindows terminal;
        terminal.setClipboard("one\ntwo \xE2\x82\xAC");
        std::optional<std::wstring> copied = readClipboard();

        if (saved)
            writeClipboard(*saved);

        Assert::IsTrue(copied.has_value());
        Assert::AreEqual(std::wstring(L"one\r\ntwo \x20AC"), *copied);
    }

    TEST_METHOD(ClipboardTextIsReadBackAsUtf8WithLf)
    {
        std::optional<std::wstring> saved = readClipboard();

        writeClipboard(L"one\r\ntwo \x20AC");
        TerminalWindows terminal;
        std::string read = terminal.getClipboard();

        if (saved)
            writeClipboard(*saved);

        Assert::AreEqual(std::string("one\ntwo \xE2\x82\xAC"), read);
    }
};
