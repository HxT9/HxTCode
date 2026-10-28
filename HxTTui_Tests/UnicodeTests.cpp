#include "TestHelpers.h"
#include "Unicode.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    std::u32string cps(std::initializer_list<char32_t> list) { return std::u32string(list); }

    // Man, ZWJ, woman, ZWJ, girl: one family glyph.
    const std::u32string family = cps({ 0x1F468, 0x200D, 0x1F469, 0x200D, 0x1F467 });
    // Regional indicators I + T: the Italian flag.
    const std::u32string flagIt = cps({ 0x1F1EE, 0x1F1F9 });
}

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

    // Regression: ZWJ emoji and flags were measured one code point at a time and misaligned.
    TEST_METHOD(ZwjSequenceIsOneClusterTwoColumns)
    {
        Assert::AreEqual<size_t>(family.size(), Unicode::nextCluster(family, 0));
        Assert::AreEqual(2, Unicode::width(family));
    }

    TEST_METHOD(FlagIsOneClusterTwoColumns)
    {
        std::u32string twoFlags = flagIt + flagIt;
        Assert::AreEqual<size_t>(2, Unicode::nextCluster(twoFlags, 0));
        Assert::AreEqual<size_t>(4, Unicode::nextCluster(twoFlags, 2));
        Assert::AreEqual(4, Unicode::width(twoFlags));
    }

    TEST_METHOD(SkinToneAndCombiningMarkJoinTheirBase)
    {
        std::u32string thumb = cps({ 0x1F44D, 0x1F3FD });
        Assert::AreEqual<size_t>(2, Unicode::nextCluster(thumb, 0));
        Assert::AreEqual(2, Unicode::width(thumb));

        std::u32string accented = cps({ U'e', 0x0301, U'x' });
        Assert::AreEqual<size_t>(2, Unicode::nextCluster(accented, 0));
        Assert::AreEqual(2, Unicode::width(accented));
    }

    TEST_METHOD(EmojiVariationSelectorMakesTextSymbolWide)
    {
        Assert::AreEqual(1, Unicode::width(cps({ 0x2764 })));
        Assert::AreEqual(2, Unicode::width(cps({ 0x2764, 0xFE0F })));
    }

    TEST_METHOD(PrevClusterStepsOverAWholeCluster)
    {
        std::u32string s = U"a" + flagIt + U"b";
        Assert::AreEqual<size_t>(3, Unicode::prevCluster(s, 4));
        Assert::AreEqual<size_t>(1, Unicode::prevCluster(s, 3));
        Assert::AreEqual<size_t>(0, Unicode::prevCluster(s, 1));
        Assert::AreEqual<size_t>(0, Unicode::prevCluster(s, 0));
    }

    TEST_METHOD(FitNeverSplitsACluster)
    {
        std::u32string s = U"a" + family;
        Assert::AreEqual<size_t>(1, Unicode::fit(s, 2).size());
        Assert::AreEqual(s.size(), Unicode::fit(s, 3).size());
    }
};
