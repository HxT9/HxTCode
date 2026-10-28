#include "TestHelpers.h"
#include "Markdown.h"
#include "Widgets.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    struct Md {
        std::u32string text;
        std::vector<Style> styles;
        bool usesWidth = false;

        explicit Md(std::u32string_view source, int width = 0)
        {
            renderMarkdown(source, std::vector<Style>(source.size()), text, styles, nullptr, width, &usesWidth);
        }

        const Style& at(size_t i) const { return styles[i]; }
        size_t find(std::u32string_view s) const { return text.find(s); }
    };

    // Table art in ASCII: [ ^ ] top corners and tee, < + > middle row, { _ } bottom, - and | lines.
    std::u32string art(std::string_view ascii)
    {
        std::u32string out;
        for (char ch : ascii) {
            switch (ch) {
            case '[': out += U'\x250C'; break;
            case '^': out += U'\x252C'; break;
            case ']': out += U'\x2510'; break;
            case '<': out += U'\x251C'; break;
            case '+': out += U'\x253C'; break;
            case '>': out += U'\x2524'; break;
            case '{': out += U'\x2514'; break;
            case '_': out += U'\x2534'; break;
            case '}': out += U'\x2518'; break;
            case '-': out += U'\x2500'; break;
            case '|': out += U'\x2502'; break;
            default:  out += static_cast<char32_t>(ch); break;
            }
        }
        return out;
    }
}

TEST_CLASS(MarkdownTableTests)
{
public:
    TEST_METHOD(TableIsBoxDrawnAtItsNaturalSize)
    {
        Md md(U"| a | bb |\n|---|---:|\n| ccc | d |");
        Assert::AreEqual(art(
            "[-----^----]\n"
            "| a   | bb |\n"
            "<-----+---->\n"
            "| ccc |  d |\n"
            "{-----_----}"), md.text);
    }

    TEST_METHOD(HeaderIsBoldAndBordersAreDim)
    {
        Md md(U"| a |\n|---|\n| b |");
        size_t a = md.find(U"a");
        size_t b = md.find(U"b");
        Assert::IsTrue(md.at(a).attrs & Attr::Bold);
        Assert::IsFalse(md.at(b).attrs & Attr::Bold);
        Assert::AreEqual(Theme::Rule, md.at(0).fg);
    }

    TEST_METHOD(CenteredColumn)
    {
        Md md(U"| title |\n|:---:|\n| x |");
        Assert::AreEqual(art("|   x   |"), md.text.substr(md.find(art("|   x"))).substr(0, 9));
    }

    TEST_METHOD(TooWideTableShrinksAndWrapsCells)
    {
        Md md(U"| aaaa bbbb | c |\n|---|---|\n| x | y |", 12);
        Assert::AreEqual(art(
            "[------^---]\n"
            "| aaaa | c |\n"
            "| bbbb |   |\n"
            "<------+--->\n"
            "| x    | y |\n"
            "{------_---}"), md.text);
        Assert::IsTrue(md.usesWidth);
    }

    TEST_METHOD(WithoutTheDelimiterRowItIsJustText)
    {
        Md md(U"| a | b |");
        Assert::AreEqual(std::u32string(U"| a | b |"), md.text);
        Assert::IsFalse(md.usesWidth);
    }

    TEST_METHOD(PipesInCodeAndEscapedPipesStayInTheCell)
    {
        Md md(U"| `a|b` | c\\|d |\n|-|-|");
        std::u32string header = md.text.substr(md.find(U"\n") + 1);
        header = header.substr(0, header.find(U'\n'));
        Assert::AreEqual(std::u32string(U"\x2502 a|b \x2502 c|d \x2502"), header);
        Assert::AreEqual(Theme::Code, md.at(md.find(U"a|b")).fg);
    }

    TEST_METHOD(MissingCellsAreEmpty)
    {
        Md md(U"| a | b |\n|---|---|\n| x |");
        Assert::AreNotEqual(std::u32string::npos, md.find(art("| x |   |")));
    }

    TEST_METHOD(TableCanFollowAParagraphLine)
    {
        Md md(U"text\n| a |\n|---|");
        Assert::AreEqual(std::u32string(U"text\n"), md.text.substr(0, 5));
        Assert::AreEqual<uint32_t>(0x250C, md.text[5]);
    }

    TEST_METHOD(TableEndsAtALineWithoutAPipe)
    {
        Md md(U"| a |\n|---|\n| b |\nafter");
        Assert::AreEqual(std::u32string(U"\nafter"), md.text.substr(md.text.size() - 6));
    }

    TEST_METHOD(ResumingAfterATableGivesTheSameResult)
    {
        std::u32string text = U"intro\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\nmore **text**";
        std::u32string full, tail;
        std::vector<Style> styles, tailStyles;
        MarkdownResume resume;
        renderMarkdown(text, std::vector<Style>(text.size()), full, styles, &resume, 20);
        Assert::IsTrue(resume.source > 0);

        std::u32string_view rest = std::u32string_view(text).substr(resume.source);
        renderMarkdown(rest, std::vector<Style>(rest.size()), tail, tailStyles, nullptr, 20);
        Assert::AreEqual(full, full.substr(0, resume.output) + tail);
    }

    // The view lays a table out again when its width changes.
    TEST_METHOD(TextViewRedoesTablesOnResize)
    {
        TextView view(2);
        view.setMarkdown(true);
        view.setText("| aaaa bbbb | c |\n|---|---|\n| x | y |");
        view.layout({ 0, 0, 30, 10 });
        Assert::AreEqual(5, view.lineCount());
        view.layout({ 0, 0, 12, 10 });
        Assert::AreEqual(6, view.lineCount());
        view.layout({ 0, 0, 30, 10 });
        Assert::AreEqual(5, view.lineCount());
    }
};

TEST_CLASS(MarkdownListTests)
{
public:
    TEST_METHOD(NumberedItemsKeepTheirNumbers)
    {
        Md md(U"1. one\n2. two");
        Assert::AreEqual(std::u32string(U"1. one\n2. two"), md.text);
    }

    TEST_METHOD(NumberedContinuationLinesUpUnderTheText)
    {
        Md md(U"10) a\nb");
        Assert::AreEqual(std::u32string(U"10) a\n    b"), md.text);
    }

    TEST_METHOD(NestingFollowsTheIndent)
    {
        Md md(U"- a\n    - b\n      - c\n- d");
        Assert::AreEqual(std::u32string(U"\x2022 a\n  \x25E6 b\n    \x25AA c\n\x2022 d"), md.text);
    }

    TEST_METHOD(NumbersAndBulletsNest)
    {
        Md md(U"1. step\n   - detail\n2. next");
        Assert::AreEqual(std::u32string(U"1. step\n  \x25E6 detail\n2. next"), md.text);
    }

    TEST_METHOD(NestingSurvivesABlankLine)
    {
        Md md(U"- a\n\n  - b");
        Assert::AreEqual(std::u32string(U"\x2022 a\n\n  \x25E6 b"), md.text);
    }

    TEST_METHOD(NoResumePointInsideAList)
    {
        std::u32string text = U"- a\n\n  - b", out;
        std::vector<Style> styles;
        MarkdownResume resume;
        renderMarkdown(text, std::vector<Style>(text.size()), out, styles, &resume);
        Assert::AreEqual<size_t>(0, resume.source);
    }

    TEST_METHOD(TaskBoxes)
    {
        Md md(U"- [ ] todo\n- [x] done");
        Assert::AreEqual(std::u32string(U"\x2610 todo\n\x2612 done"), md.text);
        Assert::AreEqual(Theme::Done, md.at(md.find(U"\x2612")).fg);
        Assert::IsTrue(md.at(md.find(U"done")).attrs & Attr::Dim);
        Assert::IsFalse(md.at(md.find(U"todo")).attrs & Attr::Dim);
    }

    TEST_METHOD(BracketsThatArentABoxStayText)
    {
        Md md(U"- [ab] x");
        Assert::AreEqual(std::u32string(U"\x2022 [ab] x"), md.text);
    }

    TEST_METHOD(RuleFillsTheWidth)
    {
        Md md(U"a\n\n---\nb", 5);
        Assert::AreEqual(std::u32string(U"a\n\n\x2500\x2500\x2500\x2500\x2500\nb"), md.text);
        Assert::IsTrue(md.usesWidth);
        Assert::AreEqual(std::u32string(U"\x2500\x2500\x2500"), Md(U"* * *").text);
    }

    TEST_METHOD(DashBulletIsNotARule)
    {
        Md md(U"- x");
        Assert::AreEqual(std::u32string(U"\x2022 x"), md.text);
    }
};

TEST_CLASS(MarkdownInlineTests)
{
public:
    TEST_METHOD(Strikethrough)
    {
        Md md(U"a ~~gone~~ b");
        Assert::AreEqual(std::u32string(U"a gone b"), md.text);
        Assert::IsTrue(md.at(2).attrs & Attr::Strike);
        Assert::IsFalse(md.at(0).attrs & Attr::Strike);
    }

    TEST_METHOD(LinkShowsItsTextAndCarriesTheUrl)
    {
        Md md(U"see [the docs](https://x.io/a) now");
        Assert::AreEqual(std::u32string(U"see the docs now"), md.text);
        uint32_t link = md.at(4).link;
        Assert::AreNotEqual(0u, link);
        Assert::AreEqual(std::string("https://x.io/a"), linkUrl(link));
        Assert::AreEqual(link, md.at(11).link);
        Assert::IsTrue(md.at(4).attrs & Attr::Underline);
        Assert::AreEqual(Theme::Link, md.at(4).fg);
        Assert::AreEqual(0u, md.at(0).link);
        Assert::AreEqual(0u, md.at(13).link);
    }

    TEST_METHOD(LinkTitleIsDropped)
    {
        Md md(U"[t](https://a.b \"Title\")");
        Assert::AreEqual(std::u32string(U"t"), md.text);
        Assert::AreEqual(std::string("https://a.b"), linkUrl(md.at(0).link));
    }

    TEST_METHOD(BoldInsideALink)
    {
        Md md(U"[**b**](https://a.b)");
        Assert::AreEqual(std::u32string(U"b"), md.text);
        Assert::IsTrue(md.at(0).attrs & Attr::Bold);
        Assert::AreNotEqual(0u, md.at(0).link);
    }

    TEST_METHOD(BareUrlLeavesTrailingPunctuationOut)
    {
        Md md(U"go to https://a.b/c.");
        Assert::AreEqual(std::u32string(U"go to https://a.b/c."), md.text);
        Assert::AreEqual(std::string("https://a.b/c"), linkUrl(md.at(6).link));
        Assert::AreEqual(0u, md.at(md.text.size() - 1).link);
    }

    TEST_METHOD(BareUrlKeepsBalancedParentheses)
    {
        Md md(U"(see https://w.org/A_(b))");
        Assert::AreEqual(std::string("https://w.org/A_(b)"), linkUrl(md.at(5).link));
    }

    TEST_METHOD(AngleBracketAutolink)
    {
        Md md(U"<https://a.b>");
        Assert::AreEqual(std::u32string(U"https://a.b"), md.text);
        Assert::AreEqual(std::string("https://a.b"), linkUrl(md.at(0).link));
    }

    TEST_METHOD(HalfStreamedLinkStaysLiteral)
    {
        Md md(U"[text](https://a");
        Assert::AreEqual(std::u32string(U"[text](https://a"), md.text);
    }

    TEST_METHOD(UrlsInCodeAreNotLinks)
    {
        Md md(U"`https://a.b`");
        Assert::AreEqual(0u, md.at(0).link);
    }

    TEST_METHOD(SameUrlSameId)
    {
        Assert::AreEqual(linkId(U"https://same"), linkId(U"https://same"));
        Assert::AreNotEqual(linkId(U"https://same"), linkId(U"https://other"));
        Assert::AreEqual(0u, linkId(U""));
        Assert::AreEqual(std::string(), linkUrl(0));
    }
};
