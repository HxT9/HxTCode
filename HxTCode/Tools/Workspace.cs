using System.Text;
using System.Text.RegularExpressions;

namespace HxTCode.Tools;

public sealed class ToolException(string message) : Exception(message);

// The folder the tools may look into. Paths are relative to it; nothing outside it is reachable.
public sealed class Workspace
{
    // Folders nobody wants searched: build output, packages, and hidden ones (.git, .vs...).
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules" };

    private static readonly StringComparison PathCase =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public string Root { get; }

    public Workspace(string root) => Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    // The full path for `path` (relative or absolute), if it lies inside the workspace.
    public string Resolve(string? path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Root, path ?? "")));
        if (!full.Equals(Root, PathCase) && !full.StartsWith(Root + Path.DirectorySeparatorChar, PathCase))
            throw new ToolException($"{path} is outside the workspace.");
        return full;
    }

    // "src/App.cs" for a full path inside the workspace; "." for the root itself.
    public string Relative(string full)
    {
        string relative = Path.GetRelativePath(Root, full).Replace('\\', '/');
        return relative.Length == 0 ? "." : relative;
    }

    // Every file under `folder`, as workspace-relative paths with '/', in a stable order.
    public IEnumerable<string> Files(string folder, CancellationToken cancel = default)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0) {
            cancel.ThrowIfCancellationRequested();
            string current = pending.Pop();
            string[] files, folders;
            try {
                files = Directory.GetFiles(current, "*", options);
                folders = Directory.GetDirectories(current, "*", options);
            }
            catch (IOException) {
                continue;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
                yield return Relative(file);
            Array.Sort(folders, StringComparer.OrdinalIgnoreCase);
            for (int i = folders.Length - 1; i >= 0; --i) {
                string name = Path.GetFileName(folders[i]);
                if (!name.StartsWith('.') && !Skipped.Contains(name))
                    pending.Push(folders[i]);
            }
        }
    }

    // A glob as a regex over '/'-separated paths: "*" stays inside one folder, "**" crosses folders,
    // "?" is one character, "{a,b}" is either. A pattern without '/' matches file names at any depth.
    public static Regex Glob(string pattern)
    {
        pattern = pattern.Replace('\\', '/').TrimStart('/');
        if (pattern.StartsWith("./", StringComparison.Ordinal))
            pattern = pattern[2..];
        if (!pattern.Contains('/'))
            pattern = "**/" + pattern;

        var regex = new StringBuilder("^");
        int braces = 0;
        for (int i = 0; i < pattern.Length; ++i) {
            char c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*') {
                // "**/" is zero or more folders; a bare "**" is anything.
                bool slash = i + 2 < pattern.Length && pattern[i + 2] == '/';
                regex.Append(slash ? "(?:.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else if (c == '*')
                regex.Append("[^/]*");
            else if (c == '?')
                regex.Append("[^/]");
            else if (c == '{') {
                ++braces;
                regex.Append("(?:");
            }
            else if (c == '}' && braces > 0) {
                --braces;
                regex.Append(')');
            }
            else if (c == ',' && braces > 0)
                regex.Append('|');
            else
                regex.Append(Regex.Escape(c.ToString()));
        }
        regex.Append(')', braces).Append('$');
        return new Regex(regex.ToString(), OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
    }

    // True when the start of the file looks like text.
    public static bool IsText(string full)
    {
        Span<byte> head = stackalloc byte[8000];
        using FileStream stream = File.OpenRead(full);
        int read = stream.Read(head);
        return head[..read].IndexOf((byte)0) < 0;
    }
}
