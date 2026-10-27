#include "TestHelpers.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

TEST_CLASS(Utf8Tests)
{
public:
    TEST_METHOD(RoundTripsAsciiAccentsAndEmoji)
    {
        // "a", e-grave, euro sign, U+1F600
        std::string text = "a\xC3\xA8\xE2\x82\xAC\xF0\x9F\x98\x80";
        std::u32string decoded = Utf8::decode(text);

        Assert::AreEqual<size_t>(4, decoded.size());
        Assert::AreEqual<uint32_t>(0x61, decoded[0]);
        Assert::AreEqual<uint32_t>(0xE8, decoded[1]);
        Assert::AreEqual<uint32_t>(0x20AC, decoded[2]);
        Assert::AreEqual<uint32_t>(0x1F600, decoded[3]);
        Assert::AreEqual(text, Utf8::encode(decoded));
    }

    TEST_METHOD(InvalidLeadByteBecomesReplacementChar)
    {
        std::u32string decoded = Utf8::decode("a\xFF" "b");

        Assert::AreEqual<size_t>(3, decoded.size());
        Assert::AreEqual<uint32_t>(0xFFFD, decoded[1]);
        Assert::AreEqual<uint32_t>('b', decoded[2]);
    }

    TEST_METHOD(BrokenContinuationKeepsFollowingChar)
    {
        std::u32string decoded = Utf8::decode("\xC3" "a");

        Assert::AreEqual<size_t>(2, decoded.size());
        Assert::AreEqual<uint32_t>(0xFFFD, decoded[0]);
        Assert::AreEqual<uint32_t>('a', decoded[1]);
    }

    TEST_METHOD(TruncatedSequenceAtEndBecomesReplacementChar)
    {
        std::u32string decoded = Utf8::decode("a\xE2\x82");

        Assert::AreEqual<size_t>(2, decoded.size());
        Assert::AreEqual<uint32_t>(0xFFFD, decoded[1]);
    }
};
