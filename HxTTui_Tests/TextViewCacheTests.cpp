#include "TestHelpers.h"
#include "Widgets.h"

#include <chrono>

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    const std::string sampleMarkdown =
        "# Title\n"
        "Intro with **bold that\n"
        "spans lines** and `code`.\n"
        "\n"
        "- item one\n"
        "continued\n"
        "- item *two*\n"
        "\n"
        "> quote\n"
        "lazy line\n"
        "\n"
        "```\n"
        "code line\n"
        "\n"
        "**not bold**\n"
        "```\n"
        "after the fence\n"
        "\n\n"
        "wide \xE4\xBD\xA0\xE5\xA5\xBD end\n";

    constexpr int Width = 12;
    constexpr int Height = 60;

    std::vector<std::u32string> screen(const TextView& view)
    {
        ScreenBuffer buffer;
        buffer.resize(Width, Height);
        Painter painter(buffer, { 0, 0, Width, Height });
        view.draw(painter, false);
        std::vector<std::u32string> rows;
        for (int y = 0; y < Height; ++y)
            rows.push_back(buffer.row(y));
        return rows;
    }

    // UTF-8 safe pieces of `text`, `size` bytes or a bit more.
    std::vector<std::string> chunks(const std::string& text, size_t size)
    {
        std::vector<std::string> out;
        for (size_t pos = 0; pos < text.size();) {
            size_t end = std::min(text.size(), pos + size);
            while (end < text.size() && (static_cast<unsigned char>(text[end]) & 0xC0) == 0x80)
                ++end;
            out.push_back(text.substr(pos, end - pos));
            pos = end;
        }
        return out;
    }

    void assertStreamedMatchesWhole(bool markdown, size_t chunkSize)
    {
        TextView streamed(2);
        streamed.layout({ 0, 0, Width, Height });
        streamed.setMarkdown(markdown);
        std::string sofar;

        for (const std::string& piece : chunks(sampleMarkdown, chunkSize)) {
            streamed.append(piece);
            sofar += piece;

            TextView whole(3);
            whole.layout({ 0, 0, Width, Height });
            whole.setMarkdown(markdown);
            whole.setText(sofar);

            Assert::AreEqual(whole.lineCount(), streamed.lineCount());
            Assert::IsTrue(screen(whole) == screen(streamed), L"screens differ");
        }
    }
}

// TextView only redoes the tail of its text on append. It must look exactly like a fresh render.
TEST_CLASS(TextViewCacheTests)
{
public:
    TEST_METHOD(StreamedMarkdownMatchesAFreshRender)
    {
        assertStreamedMatchesWhole(true, 1);
        assertStreamedMatchesWhole(true, 7);
    }

    TEST_METHOD(StreamedPlainTextMatchesAFreshRender)
    {
        assertStreamedMatchesWhole(false, 1);
        assertStreamedMatchesWhole(false, 5);
    }

    TEST_METHOD(WidthChangeRewrapsEverything)
    {
        TextView view(2);
        view.setMarkdown(true);
        view.layout({ 0, 0, 40, 10 });
        view.append("aaaa bbbb cccc\n\n");
        view.append("dddd eeee");
        Assert::AreEqual(3, view.lineCount());

        view.layout({ 0, 0, 5, 10 });
        Assert::AreEqual(6, view.lineCount());
    }

    TEST_METHOD(SetTextAndMarkdownToggleStartOver)
    {
        TextView view(2);
        view.layout({ 0, 0, 20, 5 });
        view.setMarkdown(true);
        view.append("**a**\n\nb");
        Assert::AreEqual(3, view.lineCount());

        view.setText("x");
        Assert::AreEqual(1, view.lineCount());

        view.append("\n\n**y**");
        view.setMarkdown(false);
        Assert::AreEqual(std::u32string(U"**y**"), trimRight(screen(view)[2]));
    }

    // Streaming a long answer redrew everything per chunk, so it got slower as the chat grew.
    TEST_METHOD(StreamingALongChatStaysFast)
    {
        TextView view(2);
        view.layout({ 0, 0, 80, 40 });
        view.setMarkdown(true);
        std::string paragraph = "Some **bold** words and `code` in a line that wraps around the view.\n";

        auto start = std::chrono::steady_clock::now();
        for (int i = 0; i < 3000; ++i) {
            view.append(i % 4 == 3 ? "\n" : paragraph);
            view.scrollTop();  // renders, like the UI does after each chunk
        }
        auto ms = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - start).count();

        Logger::WriteMessage(("streamed 3000 chunks in " + std::to_string(ms) + " ms").c_str());
        Assert::IsTrue(ms < 1000, L"streaming is too slow");
    }
};
