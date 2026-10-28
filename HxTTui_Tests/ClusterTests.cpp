#include "TestHelpers.h"
#include "Widgets.h"

using namespace Microsoft::VisualStudio::CppUnitTestFramework;

namespace {
    const std::string familyUtf8 = "\xF0\x9F\x91\xA8\xE2\x80\x8D\xF0\x9F\x91\xA9\xE2\x80\x8D\xF0\x9F\x91\xA7";
    const std::string flagItUtf8 = "\xF0\x9F\x87\xAE\xF0\x9F\x87\xB9";

    void typeUtf8(Panel& panel, const std::string& utf8)
    {
        UiEvents out;
        for (char32_t ch : Utf8::decode(utf8))
            panel.onKey(keyEvent(static_cast<int>(ch)), out);
    }
}

// Emoji built from several code points (ZWJ sequences, flags) behave as one character.
TEST_CLASS(ClusterEditingTests)
{
public:
    TEST_METHOD(BackspaceDeletesAWholeFlag)
    {
        TextBox box(2);
        box.layout({ 0, 0, 20, 1 });
        typeUtf8(box, "a" + flagItUtf8);
        UiEvents out;

        box.onKey(keyEvent('\b'), out);

        Assert::AreEqual(std::string("a"), box.text());
    }

    TEST_METHOD(LeftAndDeleteStepOverAZwjSequence)
    {
        TextBox box(2);
        box.layout({ 0, 0, 20, 1 });
        typeUtf8(box, familyUtf8 + "x");
        UiEvents out;

        box.onKey(keyEvent(Key::Left), out);
        box.onKey(keyEvent(Key::Left), out);
        Assert::AreEqual(0, box.cursorPos());

        box.onKey(keyEvent(Key::Delete), out);
        Assert::AreEqual(std::string("x"), box.text());
    }

    TEST_METHOD(TextBoxCursorCountsAClusterAsTwoColumns)
    {
        TextBox box(2);
        box.layout({ 0, 0, 20, 1 });
        typeUtf8(box, familyUtf8);

        int x = 0, y = 0;
        Assert::IsTrue(box.cursor(x, y));
        Assert::AreEqual(2, x);
    }

    TEST_METHOD(TextAreaBackspaceDeletesAWholeCluster)
    {
        TextArea area(2);
        area.layout({ 0, 0, 20, 3 });
        typeUtf8(area, "a" + familyUtf8);
        UiEvents out;

        area.onKey(keyEvent('\b'), out);

        Assert::AreEqual(std::string("a"), area.text());
    }

    TEST_METHOD(WrapNeverSplitsACluster)
    {
        std::u32string text = U"ab" + Utf8::decode(familyUtf8);

        auto lines = wrapText(text, 3);

        Assert::AreEqual<size_t>(2, lines.size());
        Assert::AreEqual(std::u32string(U"ab"), lines[0]);
        Assert::AreEqual(Utf8::decode(familyUtf8), lines[1]);
    }

    TEST_METHOD(TextViewKeepsTheLineAlignedAfterAZwjEmoji)
    {
        TextView view(2);
        view.layout({ 0, 0, 10, 1 });
        view.setText(familyUtf8 + "x");

        ScreenBuffer buffer;
        buffer.resize(10, 1);
        Painter painter(buffer, { 0, 0, 10, 1 });
        view.draw(painter, false);

        Assert::AreEqual<uint32_t>('x', buffer.at(2, 0).ch);
    }
};
