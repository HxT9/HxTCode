using HxTTui;

namespace HxTCode.Tests;

public sealed class StyleTests
{
    public static TheoryData<UiStyle> AllStyles() => [.. Enum.GetValues<UiStyle>()];

    private static IEnumerable<(string Name, int Color)> Colors(Palette palette) =>
        typeof(Palette).GetProperties()
            .Where(p => p.PropertyType == typeof(int))
            .Select(p => (p.Name, (int)p.GetValue(palette)!));

    // WCAG relative luminance and contrast ratio.
    private static double Luminance(int rgb)
    {
        double Channel(int shift)
        {
            double c = ((rgb >> shift) & 0xFF) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(16) + 0.7152 * Channel(8) + 0.0722 * Channel(0);
    }

    private static double Contrast(int a, int b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    // Colors text is drawn in, on the screen's background.
    private static readonly string[] TextRoles = [
        "Text", "User", "Agent", "Error", "Shell", "Dim", "Spinner", "Mark", "Placeholder", "DiffGutter", "Warning",
        "CodeText", "Keyword", "String", "Comment", "Number", "Function", "Variable", "DiffAdded", "DiffRemoved",
        "DiffHunk", "Heading", "Code", "Quote", "Link", "Done",
    ];

    [Fact]
    public void EveryStyleIsListedOnceWithAName()
    {
        Assert.Equal(Enum.GetValues<UiStyle>().Order(), UiStyles.Listed.Select(s => s.Style).Order());
        Assert.Equal(["Dark", "Starry"], UiStyles.Labels);
    }

    [Theory]
    [MemberData(nameof(AllStyles))]
    public void EveryStyleDefinesEveryColor(UiStyle style)
    {
        Palette palette = UiStyles.PaletteOf(style);
        foreach (var (name, color) in Colors(palette)) {
            Assert.InRange(color, Palette.Default, 0xFFFFFF);
            // Only the screen's own text and background may be left to the terminal.
            if (name is not ("Text" or "Background"))
                Assert.True(color != Palette.Default, $"{style}: {name}");
        }
        // As many as HXTTUI_THEME_COUNT.
        Assert.Equal(29, palette.ThemeColors().Length);
    }

    [Fact]
    public void OnlyStarryMoves()
    {
        Assert.Equal(BackgroundEffect.None, UiStyles.PaletteOf(UiStyle.Dark).Effect);
        Assert.Equal(BackgroundEffect.Stars, UiStyles.PaletteOf(UiStyle.Starry).Effect);
    }

    // Vivid: a bright yellow, blue and purple; the library starts with the same colors.
    [Fact]
    public void DarkIsTheLibrarysOwnTheme()
    {
        Palette dark = UiStyles.PaletteOf(UiStyle.Dark);
        Assert.Equal((Palette.Default, Palette.Default), (dark.Text, dark.Background));
        Assert.Equal((0x6FE08A, 0x40A9FF, 0xFF5F5F, 0xFFD866, 0x808080, 0x303030),
            (dark.User, dark.Agent, dark.Error, dark.Shell, dark.Dim, dark.PromptBox));
        // The library's built-in theme, in HxTTuiThemeColor order.
        int[] library = [
            -1, -1, 0x40A9FF, 0x585858, 0x264F78, 0x40A9FF, 0x40A9FF, 0x808080, 0x585858, 0x40A9FF,
            0x3A3A3A, 0x6C6C6C, 0xFFD866, 0xD4D4D4, 0xD47CFF, 0xCE9178, 0x6A9955, 0xB5CEA8, 0xDCDCAA, 0x9CDCFE,
            0x6FE08A, 0xFF8787, 0x5FD7D7, 0x40A9FF, 0x5ED0FF, 0x8A8A8A, 0x6C6C6C, 0x58B8FF, 0x6FE08A,
        ];
        Assert.Equal(library, dark.ThemeColors());
    }

    [Fact]
    public void StarryIsDarkWithStars() =>
        Assert.Equal(UiStyles.Dark with { Effect = BackgroundEffect.Stars }, UiStyles.PaletteOf(UiStyle.Starry));

    // Every style that paints its own background (all light ones do) keeps its text readable:
    // at least 4.5:1, on the screen, in the prompt box, and on selected rows.
    [Theory]
    [MemberData(nameof(AllStyles))]
    public void TextIsReadableOnItsBackgrounds(UiStyle style)
    {
        Palette palette = UiStyles.PaletteOf(style);
        if (palette.Background == Palette.Default)
            return;
        var colors = Colors(palette).ToDictionary(c => c.Name, c => c.Color);
        foreach (string role in TextRoles)
            Assert.True(Contrast(colors[role], palette.Background) >= 4.5,
                $"{style}: {role} on the background is {Contrast(colors[role], palette.Background):0.00}");
        foreach (var (name, background) in new[] { ("PromptBox", palette.PromptBox), ("Selection", palette.Selection), ("Inactive", palette.Inactive) })
            foreach (var (role, text) in new[] { ("Text", palette.Text), ("User", palette.User), ("Agent", palette.Agent) })
                Assert.True(Contrast(text, background) >= 4.5,
                    $"{style}: {role} on {name} is {Contrast(text, background):0.00}");
    }

    [Fact]
    public void AStyleIsSavedByName()
    {
        string path = Path.Combine(Path.GetTempPath(), "HxTCodeTests", Guid.NewGuid().ToString("N"), "settings.json");
        try {
            new Settings { Style = UiStyle.Starry }.Save(path);
            Assert.Contains("\"Starry\"", File.ReadAllText(path));
            Assert.Equal(UiStyle.Starry, Settings.Load(path).Style);
        }
        finally {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    // The styles that were dropped: a file that names one still loads, as the closest one left.
    [Theory]
    [InlineData("StarryNight", UiStyle.Starry)]
    [InlineData("Classic", UiStyle.Dark)]
    [InlineData("Ocean", UiStyle.Dark)]
    [InlineData("DigitalRain", UiStyle.Dark)]
    public void AnOldStyleNameStillLoads(string saved, UiStyle loaded)
    {
        string path = Path.Combine(Path.GetTempPath(), "HxTCodeTests", Guid.NewGuid().ToString("N"), "settings.json");
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"{{\"Style\":\"{saved}\"}}");
            Assert.Equal(loaded, Settings.Load(path).Style);
        }
        finally {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
