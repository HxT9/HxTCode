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
        Assert.All(UiStyles.Listed, s => Assert.False(string.IsNullOrWhiteSpace(s.Name)));
        Assert.Equal("Dark · Classic", UiStyles.Labels[UiStyles.Row(UiStyle.Classic)]);
    }

    [Fact]
    public void ListedDarkThenLightThenAnimated()
    {
        StyleGroup[] groups = UiStyles.Listed.Select(s => s.Group).ToArray();
        Assert.Equal(groups.Order(), groups);
    }

    [Fact]
    public void ThereAreDarkLightAndAnimatedStyles()
    {
        Assert.True(UiStyles.Listed.Count(s => s.Group == StyleGroup.Dark) >= 3);
        Assert.True(UiStyles.Listed.Count(s => s.Group == StyleGroup.Light) >= 2);
        Assert.True(UiStyles.Listed.Count(s => s.Group == StyleGroup.Animated) >= 4);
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

    [Theory]
    [MemberData(nameof(AllStyles))]
    public void OnlyAnimatedStylesMove(UiStyle style)
    {
        var listed = UiStyles.Listed.Single(s => s.Style == style);
        Assert.Equal(listed.Group == StyleGroup.Animated, UiStyles.PaletteOf(style).Effect != BackgroundEffect.None);
    }

    [Fact]
    public void ClassicKeepsTheColorsItAlwaysHad()
    {
        Palette classic = UiStyles.PaletteOf(UiStyle.Classic);
        Assert.Equal((Palette.Default, Palette.Default), (classic.Text, classic.Background));
        Assert.Equal((0x87D787, 0x5FAFFF, 0xFF5F5F, 0xD7AF5F, 0x808080, 0x303030),
            (classic.User, classic.Agent, classic.Error, classic.Shell, classic.Dim, classic.PromptBox));
        Assert.Equal(BackgroundEffect.None, classic.Effect);
        // The library's built-in theme, in HxTTuiThemeColor order.
        int[] library = [
            -1, -1, 0x5FAFFF, 0x585858, 0x264F78, 0x5FAFFF, 0x5FAFFF, 0x808080, 0x585858, 0x5FAFFF,
            0x3A3A3A, 0x6C6C6C, 0xD7AF5F, 0xD4D4D4, 0xC586C0, 0xCE9178, 0x6A9955, 0xB5CEA8, 0xDCDCAA, 0x9CDCFE,
            0x87D787, 0xFF8787, 0x5FD7D7, 0x5FAFFF, 0xD7AF87, 0x8A8A8A, 0x6C6C6C, 0x6CB6FF, 0x87D787,
        ];
        Assert.Equal(library, classic.ThemeColors());
    }

    [Fact]
    public void StarryNightIsClassicWithStars() =>
        Assert.Equal(UiStyles.Classic with { Effect = BackgroundEffect.Stars }, UiStyles.PaletteOf(UiStyle.StarryNight));

    [Theory]
    [MemberData(nameof(AllStyles))]
    public void LightStylesPaintALightScreen(UiStyle style)
    {
        if (UiStyles.Listed.Single(s => s.Style == style).Group != StyleGroup.Light)
            return;
        Palette palette = UiStyles.PaletteOf(style);
        Assert.NotEqual(Palette.Default, palette.Text);
        Assert.NotEqual(Palette.Default, palette.Background);
        Assert.True(Luminance(palette.Background) > 0.7, $"{style} background isn't light");
    }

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
    public void ANewStyleIsSavedByName()
    {
        string path = Path.Combine(Path.GetTempPath(), "HxTCodeTests", Guid.NewGuid().ToString("N"), "settings.json");
        try {
            new Settings { Style = UiStyle.DigitalRain }.Save(path);
            Assert.Contains("\"DigitalRain\"", File.ReadAllText(path));
            Assert.Equal(UiStyle.DigitalRain, Settings.Load(path).Style);
        }
        finally {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
