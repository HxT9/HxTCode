using System.Text;
using System.Text.RegularExpressions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace HxTCode.Telegram;

// A message's text with its styles (bold, links, code...). They go as ranges, not as marks in the
// text: half an answer, with a ** still open, is never something Telegram refuses.
public sealed partial record Rich(string Text, IReadOnlyList<MessageEntity> Styles)
{
    public static implicit operator Rich(string text) => new(text, []);

    // Around text that isn't markdown (a command, a path, its output) inside some that is.
    // Unicode keeps these two for a program's own use: no text has them.
    private const char RawStart = '\uFDD0', RawEnd = '\uFDD1';

    public static string Raw(string text) => RawStart + text + RawEnd;

    // The model's markdown, as far as Telegram can show it: a table stays as written, in fixed width.
    public static Rich Markdown(string source)
    {
        var writer = new Writer();
        foreach ((string part, bool raw) in Parts(source))
            if (raw)
                writer.Out.Append(part);
            else
                writer.Blocks(part);
        string text = writer.Out.ToString();
        return new Rich(text, writer.Styles).Slice(0, text.TrimEnd().Length);
    }

    // What the rest of `source` must start with to go on the same way in a message of its own.
    public static string Carry(string source)
    {
        if (source.LastIndexOf(RawStart) > source.LastIndexOf(RawEnd))
            return RawStart.ToString();
        if (Parts(source).LastOrDefault() is not { Text: { } last, Raw: false })
            return "";
        Match? open = null;
        foreach (string line in last.Split('\n'))
            open = open == null ? Fence(line) : Closes(line, open) ? null : open;
        return open is { Value.Length: < 100 } ? open.Value.TrimEnd() + "\n" : "";
    }

    public Rich Slice(int from, int to) => new(Text[from..to], [.. Styles
        .Select(s => (Style: s, From: Math.Max(s.Offset, from), To: Math.Min(s.Offset + s.Length, to)))
        .Where(s => s.To > s.From)
        .Select(s => Style(s.Style.Type, s.From - from, s.To - s.From, s.Style.Url, s.Style.Language))]);

    public bool Same(Rich? other) => other != null && Text == other.Text && Styles.Count == other.Styles.Count
        && Styles.Zip(other.Styles).All(p => (p.First.Type, p.First.Offset, p.First.Length, p.First.Url, p.First.Language)
            == (p.Second.Type, p.Second.Offset, p.Second.Length, p.Second.Url, p.Second.Language));

    private static MessageEntity Style(MessageEntityType type, int offset, int length, string? url = null, string? language = null) =>
        new() { Type = type, Offset = offset, Length = length, Url = url, Language = language };

    private static List<(string Text, bool Raw)> Parts(string source)
    {
        var parts = new List<(string, bool)>();
        bool raw = false;
        int from = 0;
        for (int i = 0; i <= source.Length; ++i) {
            if (i < source.Length && source[i] is not (RawStart or RawEnd))
                continue;
            if (i > from)
                parts.Add((source[from..i], raw));
            if (i < source.Length)
                raw = source[i] == RawStart;
            from = i + 1;
        }
        return parts;
    }

    private static Match? Fence(string line) => FenceLine().Match(line) is { Success: true } match ? match : null;

    private static bool Closes(string line, Match open)
    {
        string mark = open.Groups["mark"].Value, trimmed = line.Trim();
        return trimmed.Length >= mark.Length && trimmed.All(c => c == mark[0]);
    }

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?<mark>`{3,}|~{3,})[ \t]*(?<language>[^\s`]*)[^`]*$")]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"^ {0,3}#{1,6}[ \t]+(?<text>.*?)[ \t]*#*[ \t]*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(?<indent>[ \t]*)[-*+][ \t]+(?:\[(?<task>[ xX])\][ \t]+)?")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"^[ \t]*\|?[ \t]*:?-+:?[ \t]*(\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*$")]
    private static partial Regex TableRule();

    private sealed class Writer
    {
        public readonly StringBuilder Out = new();
        public readonly List<MessageEntity> Styles = [];

        private void Add(MessageEntityType type, int start, string? url = null, string? language = null)
        {
            int end = Out.Length;
            while (end > start && Out[end - 1] == '\n')
                --end;
            if (end > start)
                Styles.Add(Style(type, start, end - start, url, language));
        }

        public void Blocks(string source)
        {
            string[] lines = source.Split('\n');
            for (int i = 0; i < lines.Length; ++i) {
                string line = lines[i];
                int start = Out.Length;
                if (Fence(line) is { } open) {
                    int indent = open.Groups["indent"].Length;
                    for (++i; i < lines.Length && !Closes(lines[i], open); ++i) {
                        int drop = 0;
                        while (drop < indent && drop < lines[i].Length && lines[i][drop] is ' ' or '\t')
                            ++drop;
                        Out.Append(lines[i], drop, lines[i].Length - drop).Append('\n');
                    }
                    string language = open.Groups["language"].Value;
                    Add(MessageEntityType.Pre, start, language: language.Length > 0 ? language : null);
                    continue;
                }
                if (line.Contains('|') && i + 1 < lines.Length && lines[i + 1].Contains('|') && TableRule().IsMatch(lines[i + 1])) {
                    for (; i < lines.Length && lines[i].Contains('|'); ++i)
                        Out.Append(lines[i]).Append('\n');
                    --i;
                    Add(MessageEntityType.Pre, start);
                    continue;
                }
                if (line.StartsWith('>')) {
                    for (; i < lines.Length && lines[i].StartsWith('>'); ++i) {
                        Inline(lines[i][1..].TrimStart());
                        Out.Append('\n');
                    }
                    --i;
                    Add(MessageEntityType.Blockquote, start);
                    continue;
                }
                if (Heading().Match(line) is { Success: true } heading) {
                    Inline(heading.Groups["text"].Value);
                    Add(MessageEntityType.Bold, start);
                }
                else if (Bullet().Match(line) is { Success: true } bullet) {
                    Out.Append(bullet.Groups["indent"].Value)
                        .Append(!bullet.Groups["task"].Success ? "• " : bullet.Groups["task"].Value == " " ? "☐ " : "☑ ");
                    Inline(line[bullet.Length..]);
                }
                else
                    Inline(line);
                if (i < lines.Length - 1)
                    Out.Append('\n');
            }
        }

        private void Inline(string s, bool inLink = false)
        {
            for (int p = 0; p < s.Length;) {
                int start = Out.Length;
                if (s[p] == '`') {
                    int marks = Run(s, p);
                    int close = CodeEnd(s, p, marks);
                    if (close < 0) {
                        Out.Append(s, p, marks);
                        p += marks;
                        continue;
                    }
                    string code = s[(p + marks)..close];
                    Out.Append(marks > 1 ? code.Trim() : code);
                    Add(MessageEntityType.Code, start);
                    p = close + marks;
                    continue;
                }
                if (!inLink && s[p] == '[' && Link(s, p) is { } link) {
                    Inline(link.Label, inLink: true);
                    Add(MessageEntityType.TextLink, start, link.Url);
                    p = link.End;
                    continue;
                }
                // A bare address: Telegram makes it a link; a _ or * in it isn't a style.
                if (s.AsSpan(p).StartsWith("http://") || s.AsSpan(p).StartsWith("https://")) {
                    int end = p;
                    while (end < s.Length && !char.IsWhiteSpace(s[end]) && s[end] is not ('<' or '>' or '`' or '*' or ')' or ']'))
                        ++end;
                    Out.Append(s, p, end - p);
                    p = end;
                    continue;
                }
                if (s[p] is '*' or '_' or '~') {
                    int marks = Run(s, p);
                    int size = marks >= 2 ? 2 : 1;
                    int close = marks > 3 || (s[p] == '~' && marks != 2) ? -1 : StyleEnd(s, p, size);
                    if (close < 0) {
                        Out.Append(s, p, marks);
                        p += marks;
                        continue;
                    }
                    Inline(s[(p + size)..close], inLink);
                    Add(s[p] == '~' ? MessageEntityType.Strikethrough : size == 2 ? MessageEntityType.Bold : MessageEntityType.Italic, start);
                    p = close + size;
                    continue;
                }
                Out.Append(s[p++]);
            }
        }

        private static int Run(string s, int p)
        {
            int end = p;
            while (end < s.Length && s[end] == s[p])
                ++end;
            return end - p;
        }

        private static int CodeEnd(string s, int p, int marks)
        {
            for (int q = p + marks; q < s.Length; ++q)
                if (s[q] == '`') {
                    int run = Run(s, q);
                    if (run == marks)
                        return q;
                    q += run - 1;
                }
            return -1;
        }

        // Where the style opened at `p` closes; -1 when it's no style (2*3, snake_case, *.cs).
        private static int StyleEnd(string s, int p, int size)
        {
            char mark = s[p];
            int from = p + size;
            if (from >= s.Length || char.IsWhiteSpace(s[from]) || (p > 0 && char.IsLetterOrDigit(s[p - 1]) && (size == 1 || mark == '_')))
                return -1;
            for (int q = from; q < s.Length; ++q) {
                if (s[q] == '`') {
                    int ticks = Run(s, q), end = CodeEnd(s, q, ticks);
                    q = (end < 0 ? q : end) + ticks - 1;
                    continue;
                }
                if (s[q] != mark)
                    continue;
                int run = Run(s, q);
                // ***both***: the inner style closes first.
                int at = run == 3 ? q + 3 - size : q;
                int after = at + size;
                if ((run == size || run == 3) && q > from && !char.IsWhiteSpace(s[q - 1])
                    && (after >= s.Length || !char.IsLetterOrDigit(s[after]) || (size == 2 && mark != '_')))
                    return at;
                q += run - 1;
            }
            return -1;
        }

        // [label](https://...). One Telegram can't open (a file, localhost) stays as written: the
        // address would be lost.
        private static (string Label, string Url, int End)? Link(string s, int p)
        {
            int close = s.IndexOf("](", p, StringComparison.Ordinal);
            if (close <= p + 1)
                return null;
            int end = close + 2;
            for (int open = 0; end < s.Length && (s[end] != ')' || open > 0); ++end)
                open += s[end] == '(' ? 1 : s[end] == ')' ? -1 : 0;
            if (end >= s.Length)
                return null;
            // [text](url "title")
            string url = s[(close + 2)..end].Trim().Split(' ')[0].Trim('<', '>');
            return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.')
                ? (s[(p + 1)..close], url, end + 1) : null;
        }
    }
}
