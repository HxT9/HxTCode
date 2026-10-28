#include "TestHelpers.h"
#include "Highlight.h"
#include "Markdown.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    struct Code {
        std::u32string line;
        std::vector<Color> colors;

        Code(std::u32string_view language, std::u32string_view text, HighlightState* carried = nullptr)
            : line(text)
        {
            HighlightState local;
            highlightLine(line, language, carried ? *carried : local, colors);
        }

        // Color of the first char of `token`.
        Color of(std::u32string_view token, size_t from = 0) const
        {
            size_t at = line.find(token, from);
            Assert::AreNotEqual(std::u32string::npos, at);
            return colors[at];
        }
    };
}

TEST_CLASS(HighlightTests)
{
public:
    TEST_METHOD(CppKeywordsNumbersAndComments)
    {
        Code code(U"cpp", U"int x = 42; // note");
        Assert::AreEqual(Theme::Keyword, code.of(U"int"));
        Assert::AreEqual(Theme::CodeText, code.of(U"x"));
        Assert::AreEqual(Theme::Number, code.of(U"42"));
        Assert::AreEqual(Theme::Comment, code.of(U"note"));
    }

    TEST_METHOD(CommentMarkersInsideStringsAreString)
    {
        Code code(U"cpp", U"auto s = \"a // b\"; f(s);");
        Assert::AreEqual(Theme::String, code.of(U"//"));
        Assert::AreEqual(Theme::Function, code.of(U"f("));
        Assert::AreEqual(Theme::CodeText, code.of(U"s)"));
    }

    TEST_METHOD(EscapedQuoteDoesNotEndTheString)
    {
        Code code(U"cs", U"var s = \"a\\\"b\"; int n;");
        Assert::AreEqual(Theme::String, code.of(U"b"));
        Assert::AreEqual(Theme::Keyword, code.of(U"int"));
    }

    TEST_METHOD(BlockCommentCarriesOverLines)
    {
        HighlightState state;
        Code first(U"cpp", U"a /* open", &state);
        Assert::AreEqual(Theme::Comment, first.of(U"open"));
        Code second(U"cpp", U"still */ int", &state);
        Assert::AreEqual(Theme::Comment, second.of(U"still"));
        Assert::AreEqual(Theme::Keyword, second.of(U"int"));
        Assert::AreEqual(0, state.open);
    }

    TEST_METHOD(PreprocessorLines)
    {
        Code code(U"c++", U"#include <vector>");
        Assert::AreEqual(Theme::Keyword, code.of(U"#include"));
        Assert::AreEqual(Theme::String, code.of(U"<vector>"));
    }

    TEST_METHOD(PythonDefsDecoratorsAndTripleQuotes)
    {
        Assert::AreEqual(Theme::Keyword, Code(U"py", U"def f(): pass").of(U"def"));
        Assert::AreEqual(Theme::Function, Code(U"python", U"@app.get").of(U"@"));
        Assert::AreEqual(Theme::Comment, Code(U"py", U"x = 1  # why").of(U"#"));

        HighlightState state;
        Code open(U"py", U"s = \"\"\"doc", &state);
        Assert::AreEqual(Theme::String, open.of(U"doc"));
        Code close(U"py", U"end\"\"\" + x", &state);
        Assert::AreEqual(Theme::String, close.of(U"end"));
        Assert::AreEqual(Theme::CodeText, close.of(U"x"));
    }

    TEST_METHOD(JsonKeysAndValues)
    {
        Code code(U"json", U"{\"k\": \"v\", \"n\": 1, \"t\": true}");
        Assert::AreEqual(Theme::Variable, code.of(U"\"k\""));
        Assert::AreEqual(Theme::String, code.of(U"\"v\""));
        Assert::AreEqual(Theme::Number, code.of(U"1"));
        Assert::AreEqual(Theme::Keyword, code.of(U"true"));
    }

    TEST_METHOD(ShellVariablesAndComments)
    {
        Code code(U"bash", U"echo $HOME ${x} a#b # c");
        Assert::AreEqual(Theme::Keyword, code.of(U"echo"));
        Assert::AreEqual(Theme::Variable, code.of(U"$HOME"));
        Assert::AreEqual(Theme::Variable, code.of(U"${x}"));
        Assert::AreEqual(Theme::CodeText, code.of(U"#b"));
        Assert::AreEqual(Theme::Comment, code.of(U"# c"));
    }

    TEST_METHOD(SqlIgnoresCase)
    {
        Code code(U"SQL", U"SELECT id FROM t -- all");
        Assert::AreEqual(Theme::Keyword, code.of(U"SELECT"));
        Assert::AreEqual(Theme::Keyword, code.of(U"FROM"));
        Assert::AreEqual(Theme::Comment, code.of(U"--"));
    }

    TEST_METHOD(DiffLines)
    {
        Assert::AreEqual(Theme::DiffAdded, Code(U"diff", U"+added").of(U"a"));
        Assert::AreEqual(Theme::DiffRemoved, Code(U"diff", U"-gone").of(U"g"));
        Assert::AreEqual(Theme::DiffHunk, Code(U"patch", U"@@ -1 +1 @@").of(U"@@"));
    }

    TEST_METHOD(UnknownLanguageGetsNoColors)
    {
        Code code(U"brainfuck", U"+++");
        Assert::IsTrue(code.colors.empty());
        Assert::IsFalse(knownLanguage(U"brainfuck"));
        Assert::IsTrue(knownLanguage(U"TypeScript"));
    }

    TEST_METHOD(FencedBlocksAreHighlighted)
    {
        std::u32string source = U"```py\ndef f():\n    return 1\n```";
        std::u32string text;
        std::vector<Style> styles;
        renderMarkdown(source, std::vector<Style>(source.size()), text, styles);
        Assert::AreEqual(std::u32string(U"def f():\n    return 1\n"), text);
        Assert::AreEqual(Theme::Keyword, styles[0].fg);
        Assert::AreEqual(Theme::Function, styles[4].fg);
        Assert::AreEqual(Theme::Number, styles[text.find(U'1')].fg);
    }

    TEST_METHOD(FenceTagMayHaveMoreAfterIt)
    {
        std::u32string source = U"```cpp title=x\nint a;\n```";
        std::u32string text;
        std::vector<Style> styles;
        renderMarkdown(source, std::vector<Style>(source.size()), text, styles);
        Assert::AreEqual(Theme::Keyword, styles[0].fg);
    }
};
