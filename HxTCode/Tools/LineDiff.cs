using System.Text;

namespace HxTCode.Tools;

// What changed between two texts, line by line: "- old", "+ new", "  same" lines, only around the
// changes, each part headed "@@ line N" (its first line in the new text). Line endings don't count.
public static class LineDiff
{
    public const int Context = 2;
    public const int MaxLines = 200;
    // Bigger middles (after the common start and end) aren't matched line by line: all out, all in.
    private const long MaxCells = 4_000_000;

    public static string Of(string before, string after)
    {
        string[] a = Lines(before), b = Lines(after);
        var ops = Ops(a, b);

        var text = new StringBuilder();
        int shown = 0, cut = 0;
        int newLine = 1;
        int lastShown = -2;
        for (int i = 0; i < ops.Count; ++i) {
            bool near = false;
            for (int j = Math.Max(0, i - Context); j <= Math.Min(ops.Count - 1, i + Context) && !near; ++j)
                near = ops[j].Kind != ' ';
            if (near) {
                if (shown >= MaxLines)
                    ++cut;
                else {
                    if (lastShown != i - 1)
                        text.Append("@@ line ").Append(newLine).Append('\n');
                    text.Append(ops[i].Kind).Append(' ').Append(ops[i].Line).Append('\n');
                    ++shown;
                }
                lastShown = i;
            }
            if (ops[i].Kind != '-')
                ++newLine;
        }
        if (cut > 0)
            text.Append($"… {cut} more lines\n");
        return text.ToString();
    }

    // "+added -removed" for a diff from Of.
    public static string Summary(string diff)
    {
        int added = 0, removed = 0;
        foreach (string line in diff.Split('\n')) {
            if (line.StartsWith("+ ", StringComparison.Ordinal))
                ++added;
            else if (line.StartsWith("- ", StringComparison.Ordinal))
                ++removed;
        }
        return $"+{added} -{removed}";
    }

    private static string[] Lines(string text)
    {
        if (text.Length == 0)
            return [];
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    private static List<(char Kind, string Line)> Ops(string[] a, string[] b)
    {
        int start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start])
            ++start;
        int end = 0;
        while (end < a.Length - start && end < b.Length - start && a[^(end + 1)] == b[^(end + 1)])
            ++end;

        var ops = new List<(char, string)>();
        for (int i = 0; i < start; ++i)
            ops.Add((' ', a[i]));
        int n = a.Length - start - end, m = b.Length - start - end;
        if ((long)n * m <= MaxCells)
            Match(a.AsSpan(start, n), b.AsSpan(start, m), ops);
        else {
            for (int i = 0; i < n; ++i)
                ops.Add(('-', a[start + i]));
            for (int j = 0; j < m; ++j)
                ops.Add(('+', b[start + j]));
        }
        for (int i = a.Length - end; i < a.Length; ++i)
            ops.Add((' ', a[i]));
        return ops;
    }

    // Longest common subsequence: what's in both stays, the rest goes out (first) or comes in.
    private static void Match(ReadOnlySpan<string> a, ReadOnlySpan<string> b, List<(char, string)> ops)
    {
        int n = a.Length, m = b.Length;
        var common = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; --i)
            for (int j = m - 1; j >= 0; --j)
                common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        int x = 0, y = 0;
        while (x < n && y < m) {
            if (a[x] == b[y]) {
                ops.Add((' ', a[x++]));
                ++y;
            }
            else if (common[x + 1, y] >= common[x, y + 1])
                ops.Add(('-', a[x++]));
            else
                ops.Add(('+', b[y++]));
        }
        while (x < n)
            ops.Add(('-', a[x++]));
        while (y < m)
            ops.Add(('+', b[y++]));
    }
}
