namespace HxTCode;

// What moves behind the prompt. In the order of HxTTuiEffect.
public enum BackgroundEffect { None, Stars, Snow, Rain, Fireflies, Aurora }

// The colors of a style (0xRRGGBB, or Default for the terminal's own) and what moves behind the prompt.
public sealed record Palette
{
    public const int Default = -1;

    // The screen's text and background: a style that sets them paints every cell.
    public required int Text { get; init; }
    public required int Background { get; init; }

    // The chat: who speaks, errors, shell commands, gray text (thinking, info lines) and the prompt box.
    public required int User { get; init; }
    public required int Agent { get; init; }
    public required int Error { get; init; }
    public required int Shell { get; init; }
    public required int Dim { get; init; }
    public required int PromptBox { get; init; }

    // The widgets.
    public required int BorderFocused { get; init; }
    public required int Border { get; init; }
    public required int Selection { get; init; }
    public required int Spinner { get; init; }
    public required int Mark { get; init; }
    public required int Placeholder { get; init; }
    public required int Track { get; init; }
    public required int Thumb { get; init; }
    public required int Inactive { get; init; }
    public required int DiffGutter { get; init; }
    public required int Warning { get; init; }

    // Code blocks.
    public required int CodeText { get; init; }
    public required int Keyword { get; init; }
    public required int String { get; init; }
    public required int Comment { get; init; }
    public required int Number { get; init; }
    public required int Function { get; init; }
    public required int Variable { get; init; }
    public required int DiffAdded { get; init; }
    public required int DiffRemoved { get; init; }
    public required int DiffHunk { get; init; }

    // Markdown.
    public required int Heading { get; init; }
    public required int Code { get; init; }
    public required int Quote { get; init; }
    public required int Rule { get; init; }
    public required int Link { get; init; }
    public required int Done { get; init; }

    public BackgroundEffect Effect { get; init; }

    // A style with a light background (the terminal's own counts as dark).
    public bool IsLight => Background != Default
        && 0.299 * (Background >> 16 & 0xFF) + 0.587 * (Background >> 8 & 0xFF) + 0.114 * (Background & 0xFF) > 128;

    // The logo's "HxT": yellow, or the blue of the model's name on a light background.
    public int Logo => IsLight ? Agent : 0xFFD75F;

    // The library's theme colors, in the order of HxTTuiThemeColor.
    public int[] ThemeColors() => [
        Text, Background, BorderFocused, Border, Selection, Spinner, Mark, Placeholder, Track, Thumb,
        Inactive, DiffGutter, Warning, CodeText, Keyword, String, Comment, Number, Function, Variable,
        DiffAdded, DiffRemoved, DiffHunk, Heading, Code, Quote, Rule, Link, Done,
    ];
}

public enum StyleGroup { Dark, Light, Animated }

public static class UiStyles
{
    // As /settings lists them: dark, light, then animated.
    public static readonly (UiStyle Style, StyleGroup Group, string Name)[] Listed = [
        (UiStyle.Classic, StyleGroup.Dark, "Classic"),
        (UiStyle.Ocean, StyleGroup.Dark, "Ocean"),
        (UiStyle.Forest, StyleGroup.Dark, "Forest"),
        (UiStyle.Mono, StyleGroup.Dark, "Mono"),
        (UiStyle.Daylight, StyleGroup.Light, "Daylight"),
        (UiStyle.Paper, StyleGroup.Light, "Paper"),
        (UiStyle.StarryNight, StyleGroup.Animated, "Starry night"),
        (UiStyle.Snowfall, StyleGroup.Animated, "Snowfall"),
        (UiStyle.DigitalRain, StyleGroup.Animated, "Digital rain"),
        (UiStyle.Fireflies, StyleGroup.Animated, "Fireflies"),
        (UiStyle.Aurora, StyleGroup.Animated, "Aurora"),
    ];

    // The rows of /settings > Style, e.g. "Dark · Classic".
    public static readonly string[] Labels = Listed.Select(s => $"{s.Group} · {s.Name}").ToArray();

    public static string Name(UiStyle style) => Listed.First(s => s.Style == style).Name;

    // Where the style is in Listed (0 for an unknown one).
    public static int Row(UiStyle style) => Math.Max(0, Array.FindIndex(Listed, s => s.Style == style));

    public static Palette PaletteOf(UiStyle style) => style switch {
        UiStyle.StarryNight => Classic with { Effect = BackgroundEffect.Stars },
        UiStyle.Ocean => Ocean,
        UiStyle.Forest => Forest,
        UiStyle.Mono => Mono,
        UiStyle.Daylight => Daylight,
        UiStyle.Paper => Paper,
        UiStyle.Snowfall => Classic with { PromptBox = 0x1E2A36, Effect = BackgroundEffect.Snow },
        UiStyle.DigitalRain => Classic with {
            PromptBox = 0x0C1A10, Agent = 0x5FD75F, BorderFocused = 0x5FD75F, Spinner = 0x5FD75F, Mark = 0x5FD75F,
            Thumb = 0x5FD75F, Heading = 0x5FD75F, Selection = 0x1E4D2B, Effect = BackgroundEffect.Rain,
        },
        UiStyle.Fireflies => Classic with { PromptBox = 0x1C2216, Effect = BackgroundEffect.Fireflies },
        UiStyle.Aurora => Classic with {
            PromptBox = 0x161A2C, BorderFocused = 0xAF87FF, Mark = 0xAF87FF, Thumb = 0xAF87FF, Effect = BackgroundEffect.Aurora,
        },
        _ => Classic,
    };

    // The terminal's own text and background, the colors HxTCode always had.
    public static readonly Palette Classic = new() {
        Text = Palette.Default, Background = Palette.Default,
        User = 0x87D787, Agent = 0x5FAFFF, Error = 0xFF5F5F, Shell = 0xD7AF5F, Dim = 0x808080, PromptBox = 0x303030,
        BorderFocused = 0x5FAFFF, Border = 0x585858, Selection = 0x264F78, Spinner = 0x5FAFFF, Mark = 0x5FAFFF,
        Placeholder = 0x808080, Track = 0x585858, Thumb = 0x5FAFFF, Inactive = 0x3A3A3A, DiffGutter = 0x6C6C6C, Warning = 0xD7AF5F,
        CodeText = 0xD4D4D4, Keyword = 0xC586C0, String = 0xCE9178, Comment = 0x6A9955, Number = 0xB5CEA8,
        Function = 0xDCDCAA, Variable = 0x9CDCFE, DiffAdded = 0x87D787, DiffRemoved = 0xFF8787, DiffHunk = 0x5FD7D7,
        Heading = 0x5FAFFF, Code = 0xD7AF87, Quote = 0x8A8A8A, Rule = 0x6C6C6C, Link = 0x6CB6FF, Done = 0x87D787,
    };

    // Deep blue water.
    private static readonly Palette Ocean = new() {
        Text = 0xCFE3F0, Background = 0x0F1B26,
        User = 0x7FD9B5, Agent = 0x5FB4FF, Error = 0xFF7A7A, Shell = 0xE5C07B, Dim = 0x7F97AB, PromptBox = 0x1B2D3D,
        BorderFocused = 0x5FB4FF, Border = 0x35506A, Selection = 0x1E3D5C, Spinner = 0x5FB4FF, Mark = 0x5FB4FF,
        Placeholder = 0x7F97AB, Track = 0x35506A, Thumb = 0x5FB4FF, Inactive = 0x1F3448, DiffGutter = 0x7F97AB, Warning = 0xE5C07B,
        CodeText = 0xD4E2EC, Keyword = 0xC792EA, String = 0xF0A87E, Comment = 0x7FAF8A, Number = 0xB5CEA8,
        Function = 0xE6DB9C, Variable = 0x9CDCFE, DiffAdded = 0x7FD9B5, DiffRemoved = 0xFF8A8A, DiffHunk = 0x5FD7D7,
        Heading = 0x5FB4FF, Code = 0xE0B88A, Quote = 0x8FA5B8, Rule = 0x4A6580, Link = 0x7CC4FF, Done = 0x7FD9B5,
    };

    // Dark green woods.
    private static readonly Palette Forest = new() {
        Text = 0xD8E4D0, Background = 0x111A13,
        User = 0x9BD77F, Agent = 0x7FC8A9, Error = 0xFF7F6E, Shell = 0xDDB66B, Dim = 0x8A9C85, PromptBox = 0x1E2B20,
        BorderFocused = 0x7FC8A9, Border = 0x3C5240, Selection = 0x2F5236, Spinner = 0x9BD77F, Mark = 0x7FC8A9,
        Placeholder = 0x8A9C85, Track = 0x3C5240, Thumb = 0x7FC8A9, Inactive = 0x24352A, DiffGutter = 0x8A9C85, Warning = 0xDDB66B,
        CodeText = 0xD8E4D0, Keyword = 0xD7A0D0, String = 0xE3A77B, Comment = 0x86A872, Number = 0xC3D9A0,
        Function = 0xE6DB9C, Variable = 0xA6D8C8, DiffAdded = 0x9BD77F, DiffRemoved = 0xFF8F80, DiffHunk = 0x7FC8C8,
        Heading = 0x9BD77F, Code = 0xE0B88A, Quote = 0x93A58E, Rule = 0x4E6652, Link = 0x8FD3B8, Done = 0x9BD77F,
    };

    // Grays only, with a hint of red for errors and removed lines.
    private static readonly Palette Mono = new() {
        Text = 0xD0D0D0, Background = 0x161616,
        User = 0xF0F0F0, Agent = 0xBDBDBD, Error = 0xE89090, Shell = 0xC8C8C8, Dim = 0x8A8A8A, PromptBox = 0x2A2A2A,
        BorderFocused = 0xBDBDBD, Border = 0x4A4A4A, Selection = 0x4A4A4A, Spinner = 0xBDBDBD, Mark = 0xE0E0E0,
        Placeholder = 0x8A8A8A, Track = 0x3A3A3A, Thumb = 0xA0A0A0, Inactive = 0x333333, DiffGutter = 0x8A8A8A, Warning = 0xC8C8C8,
        CodeText = 0xD0D0D0, Keyword = 0xFFFFFF, String = 0xAAAAAA, Comment = 0x8A8A8A, Number = 0xC8C8C8,
        Function = 0xE8E8E8, Variable = 0xBEBEBE, DiffAdded = 0xF0F0F0, DiffRemoved = 0xE89090, DiffHunk = 0xA8A8A8,
        Heading = 0xFFFFFF, Code = 0xC8C8C8, Quote = 0x9A9A9A, Rule = 0x555555, Link = 0xE0E0E0, Done = 0xBDBDBD,
    };

    // Dark text on white.
    private static readonly Palette Daylight = new() {
        Text = 0x1F2328, Background = 0xFFFFFF,
        User = 0x116329, Agent = 0x0550AE, Error = 0xCF222E, Shell = 0x8A5A00, Dim = 0x656D76, PromptBox = 0xEEF1F4,
        BorderFocused = 0x0969DA, Border = 0xB8C0C8, Selection = 0xC8DFFF, Spinner = 0x0550AE, Mark = 0x0550AE,
        Placeholder = 0x656D76, Track = 0xD0D7DE, Thumb = 0x0969DA, Inactive = 0xE6EAEF, DiffGutter = 0x656D76, Warning = 0x8A5A00,
        CodeText = 0x1F2328, Keyword = 0x8250DF, String = 0x0A3069, Comment = 0x5E6A75, Number = 0x0550AE,
        Function = 0x6639BA, Variable = 0x953800, DiffAdded = 0x116329, DiffRemoved = 0xCF222E, DiffHunk = 0x0550AE,
        Heading = 0x0550AE, Code = 0x953800, Quote = 0x57606A, Rule = 0xB8C0C8, Link = 0x0550AE, Done = 0x116329,
    };

    // Warm dark brown on cream, like a printed page.
    private static readonly Palette Paper = new() {
        Text = 0x3B3228, Background = 0xF6F1E3,
        User = 0x2F5A14, Agent = 0x2A5D8A, Error = 0xB0301C, Shell = 0x7A4F00, Dim = 0x685C4B, PromptBox = 0xEAE2CC,
        BorderFocused = 0x2A5D8A, Border = 0xBEB29A, Selection = 0xE2D6B4, Spinner = 0x2A5D8A, Mark = 0x2A5D8A,
        Placeholder = 0x685C4B, Track = 0xD3C8AF, Thumb = 0x2A5D8A, Inactive = 0xE4DAC2, DiffGutter = 0x685C4B, Warning = 0x7A4F00,
        CodeText = 0x3B3228, Keyword = 0x8B2F7A, String = 0x8A3B12, Comment = 0x55663D, Number = 0x1F5F7A,
        Function = 0x6B4A12, Variable = 0x2A5D8A, DiffAdded = 0x2F5A14, DiffRemoved = 0xB0301C, DiffHunk = 0x1F5F7A,
        Heading = 0x7A3E12, Code = 0x8A3B12, Quote = 0x685C4B, Rule = 0xBEB29A, Link = 0x2A5D8A, Done = 0x2F5A14,
    };
}
