#include "TestHelpers.h"
#include "Unicode.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

TEST_CLASS(UnicodeTests)
{
public:
    TEST_METHOD(AsciiAndLatinAreOneColumn)
    {
        Assert::AreEqual(1, Unicode::width(U'a'));
        Assert::AreEqual(1, Unicode::width(static_cast<char32_t>(0xE8)));  // e-grave
        Assert::AreEqual(1, Unicode::width(static_cast<char32_t>(0x2500)));  // box drawing
    }

    TEST_METHOD(CjkAndEmojiAreTwoColumns)
    {
        Assert::AreEqual(2, Unicode::width(static_cast<char32_t>(0x4F60)));
        Assert::AreEqual(2, Unicode::width(static_cast<char32_t>(0xAC00)));
        Assert::AreEqual(2, Unicode::width(static_cast<char32_t>(0x1F600)));
        Assert::AreEqual(2, Unicode::width(static_cast<char32_t>(0xFF21)));  // fullwidth A
    }

    TEST_METHOD(ControlAndCombiningAreZero)
    {
        Assert::AreEqual(0, Unicode::width(U'\n'));
        Assert::AreEqual(0, Unicode::width(static_cast<char32_t>(0x7F)));
        Assert::AreEqual(0, Unicode::width(static_cast<char32_t>(0x0301)));  // combining acute
        Assert::AreEqual(0, Unicode::width(static_cast<char32_t>(0x200D)));  // zero-width joiner
        Assert::AreEqual(0, Unicode::width(static_cast<char32_t>(0xFE0F)));  // variation selector
    }

    TEST_METHOD(StringWidthSumsColumns)
    {
        std::u32string s = U"a";
        s += static_cast<char32_t>(0x4F60);
        s += U'b';
        Assert::AreEqual(4, Unicode::width(s));
    }

    TEST_METHOD(FitStopsBeforeAWideCharThatWouldOverflow)
    {
        std::u32string s = U"ab";
        s += static_cast<char32_t>(0x4F60);
        Assert::AreEqual<size_t>(2, Unicode::fit(s, 3).size());
        Assert::AreEqual<size_t>(3, Unicode::fit(s, 4).size());
    }
};
