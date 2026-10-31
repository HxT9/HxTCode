using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace HxTCode.Tools;

// A web page as the model reads it: the title, and the text as simple markdown.
public sealed record HtmlPage(string Title, string Text);

// Turns HTML into readable markdown: headings, paragraphs, lists, links, code blocks and table rows
// stay; scripts, styles, menus and footers go. Small and forgiving, not a full HTML parser: pages
// with broken tags still come out readable.
public static partial class HtmlText
{
    // Dropped with everything inside them.
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) {
        "head", "script", "style", "noscript", "template", "svg", "canvas", "iframe", "nav", "footer",
        "select", "button", "object",
    };

    // Their content is raw text, not tags: only the closing tag ends them.
    private static readonly HashSet<string> Raw = new(StringComparer.OrdinalIgnoreCase) {
        "script", "style", "textarea", "title",
    };

    // Start on a new line.
    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase) {
        "div", "section", "article", "main", "header", "aside", "ul", "ol", "dl", "dt", "dd", "table",
        "thead", "tbody", "tr", "figure", "figcaption", "form", "fieldset", "details", "summary", "address",
    };

    // Start a new paragraph (an empty line before and after).
    private static readonly HashSet<string> Paragraphs = new(StringComparer.OrdinalIgnoreCase) {
        "p", "blockquote",
    };

    // Inline styles and the markdown they become.
    private static readonly Dictionary<string, string> Marks = new(StringComparer.OrdinalIgnoreCase) {
        ["b"] = "**", ["strong"] = "**", ["i"] = "_", ["em"] = "_", ["code"] = "`", ["kbd"] = "`",
    };

    public static HtmlPage Convert(string html, Uri? page = null)
    {
        var writer = new Writer(page);
        string title = TitleRegex().Match(html) is { Success: true } m ? Collapse(WebUtility.HtmlDecode(m.Groups[1].Value)) : "";
        int i = 0;
        while (i < html.Length) {
            int tag = html.IndexOf('<', i);
            if (tag < 0) {
                writer.Text(html[i..]);
                break;
            }
            if (tag > i)
                writer.Text(html[i..tag]);
            i = Tag(html, tag, writer);
        }
        return new HtmlPage(title, writer.Done());
    }

    // Reads the tag at `at` and returns where the text goes on.
    private static int Tag(string html, int at, Writer writer)
    {
        if (string.CompareOrdinal(html, at, "<!--", 0, 4) == 0)
            return End(html.IndexOf("-->", at + 4, StringComparison.Ordinal), html, 3);
        if (TagRegex().Match(html, at) is not { Success: true } match) {
            // A tag cut off at the end of the page.
            if (html.IndexOf('>', at) < 0 && at + 1 < html.Length && (char.IsAsciiLetter(html[at + 1]) || html[at + 1] == '/'))
                return html.Length;
            // A lone "<" in the text.
            writer.Text("<");
            return at + 1;
        }
        int next = at + match.Length;
        if (html.ElementAtOrDefault(at + 1) == '!' || html.ElementAtOrDefault(at + 1) == '?')
            return next;
        bool closing = match.Groups[1].Value == "/";
        string name = match.Groups[2].Value.ToLowerInvariant();
        bool selfClosing = match.Value.EndsWith("/>");
        if (!closing && !selfClosing && (Skipped.Contains(name) || Raw.Contains(name)))
            return SkipPast(html, next, name);
        if (closing)
            writer.Close(name);
        else
            writer.Open(name, match.Groups[3].Value);
        return next;
    }

    // Past the element's closing tag (same-named ones inside count, unless it holds raw text).
    private static int SkipPast(string html, int from, string name)
    {
        var tags = new Regex($@"<(/?){Regex.Escape(name)}\b[^>]*>", RegexOptions.IgnoreCase);
        int depth = 1;
        for (Match m = tags.Match(html, from); m.Success; m = m.NextMatch()) {
            if (m.Groups[1].Value == "/")
                --depth;
            else if (!Raw.Contains(name) && !m.Value.EndsWith("/>"))
                ++depth;
            if (depth == 0)
                return m.Index + m.Length;
        }
        return html.Length;
    }

    private static int End(int found, string html, int length) => found < 0 ? html.Length : found + length;

    private static string Collapse(string text) => WhitespaceRegex().Replace(text, " ").Trim();

    internal static string? Attribute(string attributes, string name)
    {
        foreach (Match m in AttributeRegex().Matches(attributes))
            if (m.Groups[1].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                return WebUtility.HtmlDecode(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value);
        return null;
    }

    // Builds the markdown: whitespace collapses outside code blocks, blocks get their line breaks.
    private sealed class Writer(Uri? page)
    {
        private readonly StringBuilder text = new();
        private bool space;
        private int pre;
        // Open inline pieces (links, bold...): where they start and what closes them.
        private readonly List<(string Name, int Start, string? Href)> open = [];
        // Open lists: ordered or not, and the next number.
        private readonly List<(bool Ordered, int Next)> lists = [];
        // Where the open code block's ``` ends, for a language from <code class="language-x">.
        private int fence = -1;

        public void Text(string raw)
        {
            string decoded = WebUtility.HtmlDecode(raw);
            if (pre > 0) {
                decoded = decoded.Replace("\r\n", "\n");
                // A line break right after <pre> isn't part of the code.
                if (text.Length == fence && decoded.StartsWith('\n'))
                    decoded = decoded[1..];
                text.Append(decoded);
                return;
            }
            foreach (char c in decoded) {
                if (char.IsWhiteSpace(c)) {
                    space = true;
                    continue;
                }
                FlushSpace();
                text.Append(c);
            }
        }

        private void FlushSpace()
        {
            if (space && text.Length > 0 && text[^1] is not ('\n' or ' '))
                text.Append(' ');
            space = false;
        }

        // Makes sure the text ends with `lines` line breaks (none at the very start).
        private void Break(int lines)
        {
            space = false;
            while (text.Length > 0 && text[^1] == ' ')
                text.Length--;
            if (text.Length == 0)
                return;
            int have = 0;
            while (have < text.Length && text[text.Length - 1 - have] == '\n')
                ++have;
            text.Append('\n', Math.Max(0, lines - have));
        }

        public void Open(string name, string attributes)
        {
            if (pre > 0 && name != "pre") {
                if (name == "code" && fence == text.Length && text[fence - 2] == '`' && Language(attributes) is { } language) {
                    text.Insert(fence - 1, language);
                    fence = text.Length;
                }
                if (name == "br")
                    text.Append('\n');
                return;
            }
            if (name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6') {
                Break(2);
                text.Append('#', name[1] - '0').Append(' ');
            }
            else if (name == "pre") {
                if (pre++ == 0) {
                    Break(2);
                    text.Append("```\n");
                    fence = text.Length;
                }
            }
            else if (name == "br")
                Break(1);
            else if (name == "hr") {
                Break(2);
                text.Append("---");
                Break(2);
            }
            else if (name is "ul" or "ol") {
                Break(1);
                lists.Add((name == "ol", 1));
            }
            else if (name == "li")
                ListItem();
            else if (name is "td" or "th") {
                FlushSpace();
                if (text.Length > 0 && text[^1] != '\n')
                    text.Append(" | ");
            }
            else if (Paragraphs.Contains(name))
                Break(2);
            else if (Blocks.Contains(name))
                Break(1);
            else if (name == "a") {
                FlushSpace();
                open.Add((name, text.Length, Link(Attribute(attributes, "href"))));
            }
            else if (Marks.ContainsKey(name)) {
                FlushSpace();
                open.Add((name, text.Length, null));
                text.Append(Marks[name]);
            }
        }

        public void Close(string name)
        {
            if (pre > 0) {
                if (name == "pre" && --pre == 0) {
                    fence = -1;
                    while (text.Length > 0 && text[^1] == '\n')
                        text.Length--;
                    text.Append("\n```");
                    Break(2);
                }
                return;
            }
            if (name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6')
                Break(2);
            else if (name is "ul" or "ol") {
                if (lists.Count > 0)
                    lists.RemoveAt(lists.Count - 1);
                Break(lists.Count == 0 ? 2 : 1);
            }
            else if (Paragraphs.Contains(name))
                Break(2);
            else if (Blocks.Contains(name) || name == "li")
                Break(1);
            else if (name == "a" || Marks.ContainsKey(name))
                CloseInline(name);
        }

        private void ListItem()
        {
            Break(1);
            int depth = Math.Max(1, lists.Count);
            text.Append(' ', (depth - 1) * 2);
            if (lists.Count > 0 && lists[^1].Ordered) {
                var (ordered, next) = lists[^1];
                lists[^1] = (ordered, next + 1);
                text.Append(next).Append(". ");
            }
            else
                text.Append("- ");
        }

        // The innermost open piece with this name: a link becomes [text](url), a style gets its
        // closing mark; an empty one goes away.
        private void CloseInline(string name)
        {
            int index = open.FindLastIndex(o => o.Name == name);
            if (index < 0)
                return;
            var (_, start, href) = open[index];
            open.RemoveRange(index, open.Count - index);
            if (start > text.Length)
                return;
            string inside = text.ToString(start, text.Length - start);
            if (name == "a") {
                string label = inside.Trim();
                text.Length = start;
                if (label.Length == 0)
                    return;
                text.Append(href != null ? $"[{label}]({href})" : label);
                return;
            }
            string mark = Marks[name];
            if (inside.Trim().Length <= mark.Length) {
                text.Length = start;
                return;
            }
            // Spaces go outside the marks: "**bold** text", not "**bold **text".
            int trailing = inside.Length - inside.TrimEnd().Length;
            text.Length -= trailing;
            text.Append(mark);
            if (trailing > 0)
                space = true;
        }

        // A link worth keeping, made absolute; none for in-page and script links.
        private string? Link(string? href)
        {
            if (string.IsNullOrWhiteSpace(href) || href.StartsWith('#') || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                return null;
            if (page != null && Uri.TryCreate(page, href.Trim(), out Uri? absolute))
                return absolute.ToString();
            return href.Trim();
        }

        private static string? Language(string attributes) =>
            Attribute(attributes, "class") is { } classes && LanguageRegex().Match(classes) is { Success: true } m ? m.Groups[1].Value : null;

        public string Done()
        {
            string result = string.Join('\n', text.ToString().Split('\n').Select(line => line.TrimEnd()));
            return BlankLinesRegex().Replace(result, "\n\n").Trim('\n');
        }
    }

    [GeneratedRegex(@"<title[^>]*>(.*?)</title\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    // <name attributes> or </name>; also <!doctype ...> and <?xml ...?>.
    [GeneratedRegex(@"\G<(/?)([a-zA-Z][a-zA-Z0-9:-]*|[!?][^>]*)((?:[^>""']|""[^""]*""|'[^']*')*)>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"([a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))")]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"(?:^|\s)(?:language|lang)-([\w+#-]+)")]
    private static partial Regex LanguageRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLinesRegex();
}
