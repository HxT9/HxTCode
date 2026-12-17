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

    // The logo's "HxT".
    public int Logo => 0xFFD866;

    // The library's theme colors, in the order of HxTTuiThemeColor.
    public int[] ThemeColors() => [
        Text, Background, BorderFocused, Border, Selection, Spinner, Mark, Placeholder, Track, Thumb,
        Inactive, DiffGutter, Warning, CodeText, Keyword, String, Comment, Number, Function, Variable,
        DiffAdded, DiffRemoved, DiffHunk, Heading, Code, Quote, Rule, Link, Done,
    ];
}

public static class UiStyles
{
    // As /settings lists them. Only these two for now: the colors are tuned for a dark terminal.
    public static readonly (UiStyle Style, string Name)[] Listed = [
        (UiStyle.Dark, "Dark"),
        (UiStyle.Starry, "Starry"),
    ];

    // The rows of /settings > Style.
    public static readonly string[] Labels = Listed.Select(s => s.Name).ToArray();

    public static string Name(UiStyle style) => Listed.First(s => s.Style == style).Name;

    // Where the style is in Listed (0 for an unknown one).
    public static int Row(UiStyle style) => Math.Max(0, Array.FindIndex(Listed, s => s.Style == style));

    // The context's percent: green under half, yellow, orange from 75%, red from 85%.
    public static int ContextColor(int percent, Palette palette) =>
        percent >= 85 ? palette.Error : percent >= 75 ? Orange : percent >= 50 ? palette.Warning : palette.User;

    private const int Orange = 0xFF9F43;

    // Starry: the same colors, with stars moving behind the prompt box (only there).
    public static Palette PaletteOf(UiStyle style) => style == UiStyle.Starry ? Dark with { Effect = BackgroundEffect.Stars } : Dark;

    // The terminal's own text and background; vivid accents. The library starts with the same (Theme.h).
    public static readonly Palette Dark = new() {
        Text = Palette.Default, Background = Palette.Default,
        User = 0x6FE08A, Agent = 0x40A9FF, Error = 0xFF5F5F, Shell = 0xFFD866, Dim = 0x808080, PromptBox = 0x303030,
        BorderFocused = 0x40A9FF, Border = 0x585858, Selection = 0x264F78, Spinner = 0x40A9FF, Mark = 0x40A9FF,
        Placeholder = 0x808080, Track = 0x585858, Thumb = 0x40A9FF, Inactive = 0x3A3A3A, DiffGutter = 0x6C6C6C, Warning = 0xFFD866,
        CodeText = 0xD4D4D4, Keyword = 0xD47CFF, String = 0xCE9178, Comment = 0x6A9955, Number = 0xB5CEA8,
        Function = 0xDCDCAA, Variable = 0x9CDCFE, DiffAdded = 0x6FE08A, DiffRemoved = 0xFF8787, DiffHunk = 0x5FD7D7,
        Heading = 0x40A9FF, Code = 0x5ED0FF, Quote = 0x8A8A8A, Rule = 0x6C6C6C, Link = 0x58B8FF, Done = 0x6FE08A,
    };
}
