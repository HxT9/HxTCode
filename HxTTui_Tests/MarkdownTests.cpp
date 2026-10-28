#include "TestHelpers.h"
#include "Markdown.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    struct Md {
        std::u32string text;
        std::vector<Style> styles;

        explicit Md(const char32_t* source, std::vector<Style> in = {})
        {
            std::u32string_view view(source);
            if (in.empty())
                in.assign(view.size(), Style{});
            renderMarkdown(view, in, text, styles);
        }

        const Style& at(size_t i) const { return styles[i]; }
    };
}

TEST_CLASS(MarkdownTests)
{
public:
    TEST_METHOD(PlainTextIsUnchanged)
    {
        Md md(U"hello\nworld");
        Assert::AreEqual(std::u32string(U"hello\nworld"), md.text);
        Assert::AreEqual(md.text.size(), md.styles.size());
    }

    TEST_METHOD(HeadingDropsMarkerAndIsBold)
    {
        Md md(U"## Title\nbody");
        Assert::AreEqual(std::u32string(U"Title\nbody"), md.text);
        Assert::IsTrue(md.at(0).attrs & Attr::Bold);
        Assert::AreEqual(Theme::Heading, md.at(0).fg);
        Assert::IsFalse(md.at(6).attrs & Attr::Bold);
    }

    TEST_METHOD(BoldItalicAndCodeSpans)
    {
        Md md(U"a **b** *c* `d`");
        Assert::AreEqual(std::u32string(U"a b c d"), md.text);
        Assert::IsTrue(md.at(2).attrs & Attr::Bold);
        Assert::IsTrue(md.at(4).attrs & Attr::Italic);
        Assert::AreEqual(Theme::Code, md.at(6).fg);
        Assert::AreEqual(0, static_cast<int>(md.at(0).attrs));
    }

    TEST_METHOD(UnclosedMarkersStayLiteral)
    {
        Md md(U"half **streamed");
        Assert::AreEqual(std::u32string(U"half **streamed"), md.text);
    }

    // A language highlightLine doesn't know keeps the plain code color.
    TEST_METHOD(FencesVanishAndCodeIsColored)
    {
        Md md(U"x\n```text\nint a;\n```\ny");
        Assert::AreEqual(std::u32string(U"x\nint a;\ny"), md.text);
        Assert::AreEqual(Theme::Code, md.at(2).fg);
        Assert::AreEqual(DefaultColor, md.at(md.text.size() - 1).fg);
    }

    TEST_METHOD(MarkersInsideCodeBlocksAreLiteral)
    {
        Md md(U"```\n**not bold**\n```");
        Assert::AreEqual(std::u32string(U"**not bold**\n"), md.text);
    }

    // Nested items get a hollow bullet.
    TEST_METHOD(BulletsBecomeDots)
    {
        Md md(U"- one\n  * two");
        std::u32string expected;
        expected += static_cast<char32_t>(0x2022);
        expected += U" one\n  ";
        expected += static_cast<char32_t>(0x25E6);
        expected += U" two";
        Assert::AreEqual(expected, md.text);
    }

    TEST_METHOD(QuotesGetABar)
    {
        Md md(U"> quoted");
        Assert::AreEqual<uint32_t>(0x2502, md.text[0]);
        Assert::AreEqual(std::u32string(U"quoted"), md.text.substr(2));
        Assert::IsTrue(md.at(2).attrs & Attr::Italic);
    }

    // Regression: bold spanning lines showed the raw ** markers.
    TEST_METHOD(BoldSpansLinesInAParagraph)
    {
        Md md(U"**bold\nacross**");
        Assert::AreEqual(std::u32string(U"bold\nacross"), md.text);
        Assert::IsTrue(md.at(0).attrs & Attr::Bold);
        Assert::IsTrue(md.at(5).attrs & Attr::Bold);
    }

    TEST_METHOD(BlankLineEndsTheParagraphForInlineMarkers)
    {
        Md md(U"**a\n\nb**");
        Assert::AreEqual(std::u32string(U"**a\n\nb**"), md.text);
    }

    // Regression: a multi-line quote only got the bar on its first line.
    TEST_METHOD(QuoteContinuesOnLazyLines)
    {
        Md md(U"> a\nb");
        std::u32string expected;
        expected += static_cast<char32_t>(0x2502);
        expected += U" a\n";
        expected += static_cast<char32_t>(0x2502);
        expected += U" b";
        Assert::AreEqual(expected, md.text);
        Assert::IsTrue(md.at(md.text.size() - 1).attrs & Attr::Italic);
    }

    TEST_METHOD(QuoteMarkerOnEveryLineGivesOneBarEach)
    {
        Md md(U"> a\n> b");
        Assert::AreEqual<uint32_t>(0x2502, md.text[4]);
        Assert::AreEqual(std::u32string(U"b"), md.text.substr(6));
    }

    TEST_METHOD(BlankLineEndsTheQuote)
    {
        Md md(U"> a\n\nb");
        Assert::AreEqual(std::u32string(U"\n\nb"), md.text.substr(3));
        Assert::IsFalse(md.at(md.text.size() - 1).attrs & Attr::Italic);
    }

    TEST_METHOD(BulletContinuationIsIndented)
    {
        Md md(U"- a\nb");
        std::u32string expected;
        expected += static_cast<char32_t>(0x2022);
        expected += U" a\n  b";
        Assert::AreEqual(expected, md.text);
    }

    TEST_METHOD(BoldAcrossQuoteLines)
    {
        Md md(U"> **x\n> y**");
        std::u32string expected;
        expected += static_cast<char32_t>(0x2502);
        expected += U" x\n";
        expected += static_cast<char32_t>(0x2502);
        expected += U" y";
        Assert::AreEqual(expected, md.text);
        Assert::IsTrue(md.at(2).attrs & Attr::Bold);
        Assert::IsTrue(md.at(6).attrs & Attr::Bold);
        // The bar itself isn't bold.
        Assert::IsFalse(md.at(4).attrs & Attr::Bold);
    }

    TEST_METHOD(ResumePointIsAfterTheLastBlankLineOrClosingFence)
    {
        std::u32string text, out;
        std::vector<Style> styles;
        MarkdownResume resume;

        text = U"**a**\n\nb";
        renderMarkdown(text, std::vector<Style>(text.size()), out, styles, &resume);
        Assert::AreEqual<size_t>(7, resume.source);
        Assert::AreEqual<size_t>(3, resume.output);  // "a\n\n"

        text = U"```\nx\n\n```\ny";
        renderMarkdown(text, std::vector<Style>(text.size()), out, styles, &resume);
        Assert::AreEqual<size_t>(11, resume.source);  // the blank line inside the fence doesn't count
        Assert::AreEqual<size_t>(3, resume.output);   // "x\n\n"
    }

    TEST_METHOD(NoResumePointInASingleParagraph)
    {
        std::u32string text = U"a\nb", out;
        std::vector<Style> styles;
        MarkdownResume resume;
        renderMarkdown(text, std::vector<Style>(text.size()), out, styles, &resume);
        Assert::AreEqual<size_t>(0, resume.source);
    }

    TEST_METHOD(CallerColorWinsOverMarkdownColor)
    {
        std::u32string source = U"`x`";
        std::vector<Style> styles(source.size(), Style{ 0x112233 });
        Md md(source.c_str(), styles);
        Assert::AreEqual(0x112233, md.at(0).fg);
    }
};
