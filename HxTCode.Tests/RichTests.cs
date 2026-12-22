using HxTCode.Telegram;

namespace HxTCode.Tests;

// The model's markdown as Telegram shows it.
public sealed class RichTests
{
    // Each style as Type:text (and a link's address, a code block's language).
    private static string[] Styles(Rich rich) => [.. rich.Styles.OrderBy(s => s.Offset).ThenByDescending(s => s.Length)
        .Select(s => $"{s.Type}:{rich.Text.Substring(s.Offset, s.Length)}{(s.Url ?? s.Language) switch { { } more => "|" + more, _ => "" }}")];

    [Theory]
    [InlineData("See [the docs](https://x.io/a_b) now", "See the docs now", "TextLink:the docs|https://x.io/a_b")]
    [InlineData("[w](https://x.io/a_(b) \"title\")", "w", "TextLink:w|https://x.io/a_(b)")]
    [InlineData("😀 **bold** x", "😀 bold x", "Bold:bold")]
    [InlineData("*it* and _it_", "it and it", "Italic:it", "Italic:it")]
    [InlineData("***both***", "both", "Bold:both", "Italic:both")]
    [InlineData("**a *b* c**", "a b c", "Bold:a b c", "Italic:b")]
    [InlineData("~~old~~", "old", "Strikethrough:old")]
    [InlineData("run `a**b**` ok", "run a**b** ok", "Code:a**b**")]
    [InlineData("## Title ##\ntext", "Title\ntext", "Bold:Title")]
    [InlineData("- one\n  * two\n- [x] done\n- [ ] todo", "• one\n  • two\n☑ done\n☐ todo")]
    [InlineData("> a\n> b\nc", "a\nb\nc", "Blockquote:a\nb")]
    [InlineData("a\n```cs\nint *x*;\n```\nb", "a\nint *x*;\nb", "Pre:int *x*;|cs")]
    [InlineData("|a|b|\n|-|-|\n|1|2|\nend", "|a|b|\n|-|-|\n|1|2|\nend", "Pre:|a|b|\n|-|-|\n|1|2|")]
    public void MarkdownBecomesStyles(string source, string text, params string[] styles)
    {
        Rich rich = Rich.Markdown(source);

        Assert.Equal(text, rich.Text);
        Assert.Equal(styles.Order(), Styles(rich).Order());
    }

    [Theory]
    [InlineData("snake_case_name and __x")]
    [InlineData("2*3*4, *.cs and *.h")]
    [InlineData("half **bold")]
    [InlineData("half [link](https://x.io")]
    [InlineData("https://x.io/_a_/*")]
    // Telegram can't open these: the address must stay in sight.
    [InlineData("[App](src/App.cs)")]
    [InlineData("[app](http://localhost:3000)")]
    [InlineData("[x](file:///C:/x.exe)")]
    [InlineData("<a href=\"https://x.io\">x</a>")]
    public void WhatIsNoStyleStaysAsWritten(string source)
    {
        Rich rich = Rich.Markdown(source);

        Assert.Equal(source, rich.Text);
        Assert.Empty(rich.Styles);
    }

    [Fact]
    public void RawTextIsLeftAlone()
    {
        Rich rich = Rich.Markdown("**a**" + Rich.Raw("\n$ echo **b** `c`\n") + "**d**");

        Assert.Equal("a\n$ echo **b** `c`\nd", rich.Text);
        Assert.Equal(["Bold:a", "Bold:d"], Styles(rich));
    }

    [Fact]
    public void ACutInACodeBlockGoesOnAsCode()
    {
        Assert.Equal("```cs\n", Rich.Carry("x\n```cs\nint a;"));
        Assert.Equal("", Rich.Carry("x\n```cs\nint a;\n```\ny"));
        Assert.Equal("**b**", Rich.Markdown(Rich.Carry(Rich.Raw("$ a\nb")[..^1]) + "**b**").Text);
    }

    [Fact]
    public void ASliceKeepsItsPartOfAStyle()
    {
        Rich slice = Rich.Markdown("ab **cdef**").Slice(5, 7);

        Assert.Equal("ef", slice.Text);
        Assert.Equal(["Bold:ef"], Styles(slice));
    }

    // Only web pages open from a click: Windows would run the rest.
    [Theory]
    [InlineData("https://x.io/a?b=1", "https://x.io/a?b=1")]
    [InlineData("http://localhost:3000/", "http://localhost:3000/")]
    [InlineData("file:///C:/Windows/System32/calc.exe", null)]
    [InlineData("C:\\Windows\\System32\\calc.exe", null)]
    [InlineData("ms-settings:display", null)]
    [InlineData("calc.exe", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyWebPagesOpenFromAClick(string? link, string? page) => Assert.Equal(page, Browser.WebPage(link));
}
