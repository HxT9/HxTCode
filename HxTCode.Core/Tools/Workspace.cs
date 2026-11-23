using System.Text;
using System.Text.RegularExpressions;

namespace HxTCode.Tools;

public class ToolException(string message) : Exception(message);

// A path outside the workspace and the folders allowed so far. Folder is where it really is (links
// followed): the folder to ask the user about.
public sealed class OutsideException(string path, string folder) : ToolException($"{path} is outside the workspace.")
{
    public string Folder { get; } = folder;
}

// The folder the tools may look into, plus any the user allowed. Paths are relative to it (or
// absolute); a link counts where it points, so one can't lead outside unasked.
public sealed class Workspace
{
    // Folders nobody wants searched: build output, packages, and hidden ones (.git, .vs...).
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules" };

    private static readonly StringComparison PathCase =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public string Root { get; }

    // Where the root and the allowed folders really are, links followed.
    private readonly string realRoot;
    private readonly List<string> allowed = [];

    public Workspace(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        realRoot = RealPath(Root);
    }

    // The full path for `path` (relative or absolute), if it really lies inside the workspace or an
    // allowed folder.
    public string Resolve(string? path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Root, path ?? "")));
        string real = RealPath(full);
        bool inside = Within(real, realRoot);
        lock (allowed)
            inside |= allowed.Any(folder => Within(real, folder));
        if (!inside)
            throw new OutsideException(path ?? "", Directory.Exists(real) ? real : Path.GetDirectoryName(real) ?? real);
        return full;
    }

    // The full path for a file to change, and where it really is when that's outside the workspace
    // itself (its folder, links followed; folders allowed for reading don't count), else null.
    public (string Full, string? Outside) ResolveForChange(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Root, path)));
        if (full.Equals(Root, PathCase))
            throw new ToolException($"{path} is the project folder, not a file.");
        string real = RealPath(full);
        return (full, Within(real, realRoot) ? null : Path.GetDirectoryName(real) ?? real);
    }

    // True when `path` is `folder` or under it.
    public static bool IsUnder(string path, string folder) => Within(path, folder);

    // Lets the tools into `folder` and everything under it, until Forget.
    public void Allow(string folder)
    {
        lock (allowed)
            allowed.Add(RealPath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))));
    }

    // The folders allowed so far (where they really are).
    public IReadOnlyList<string> AllowedFolders
    {
        get {
            lock (allowed)
                return allowed.ToList();
        }
    }

    public void Forget(string folder)
    {
        lock (allowed)
            allowed.Remove(RealPath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))));
    }

    private static bool Within(string path, string folder) =>
        path.Equals(folder, PathCase) || path.StartsWith(folder + Path.DirectorySeparatorChar, PathCase);

    // `full` with every link on the way (symlink, junction) replaced by where it points.
    internal static string RealPath(string full)
    {
        string root = Path.GetPathRoot(full) ?? "";
        string current = root;
        foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)) {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            try {
                if (info.Exists && info.LinkTarget != null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                    current = Path.TrimEndingDirectorySeparator(target.FullName);
            }
            // A link we can't follow (broken, no rights) stays as it is: then it's checked by its own path.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return current;
    }

    // "src/App.cs" for a full path inside the workspace, "." for the root itself; outside it, the
    // full path (with '/').
    public string Relative(string full)
    {
        if (!Within(full, Root))
            return full.Replace('\\', '/');
        string relative = Path.GetRelativePath(Root, full).Replace('\\', '/');
        return relative.Length == 0 ? "." : relative;
    }

    // A path the model gave, for the screen: from the project folder inside it, in full outside it.
    public string Shown(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "?";
        try {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Root, path)));
            return Within(full, Root) ? Relative(full) : full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) {
            return path;
        }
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
