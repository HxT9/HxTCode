using System.Text;
using HxTCode.Tools;

namespace HxTCode;

// One thing the model remembers across sessions, kept as a markdown file with a small header.
public sealed record Memory(string Name, string Description, string Type, string Content, string Path);

// The project's memories: <sessions folder>/memory/<name>.md, one per memory, each starting with
//   ---
//   name: ...
//   description: ...
//   type: user|feedback|project|reference
//   ---
// and MEMORY.md, the index: one "- [name](file.md) (type): description" line per memory. The index
// goes in the system prompt; the model reads a whole memory when it needs it.
public sealed class MemoryStore(string folder)
{
    public const string IndexName = "MEMORY.md";
    public static readonly string[] Types = ["user", "feedback", "project", "reference"];
    // The index is in every request: it can't grow without end.
    public const int MaxIndexChars = 8_000;

    public string Folder { get; } = folder;
    public string IndexPath => Path.Combine(Folder, IndexName);

    // Next to the project's sessions.
    public static MemoryStore For(SessionStore sessions) => new(Path.Combine(sessions.Folder, "memory"));

    public IReadOnlyList<Memory> List()
    {
        if (!Directory.Exists(Folder))
            return [];
        return Directory.EnumerateFiles(Folder, "*.md")
            .Where(f => !Path.GetFileName(f).Equals(IndexName, StringComparison.OrdinalIgnoreCase))
            .Select(Load)
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Memory? Find(string name)
    {
        string path = PathOf(name);
        return File.Exists(path) ? Load(path) : null;
    }

    // Makes the memory, or replaces the one with that name; true when it was there already.
    public bool Save(string name, string description, string type, string content)
    {
        name = OneLine(name);
        description = OneLine(description);
        type = type.Trim().ToLowerInvariant();
        if (!Types.Contains(type))
            throw new ToolException($"type must be one of: {string.Join(", ", Types)}.");
        string path = PathOf(name);
        bool existed = File.Exists(path);
        Directory.CreateDirectory(Folder);
        File.WriteAllText(path, $"---\nname: {name}\ndescription: {description}\ntype: {type}\n---\n{content.Trim()}\n");
        SetIndexLine(Path.GetFileName(path), $"- [{name}]({Path.GetFileName(path)}) ({type}): {description}");
        return existed;
    }

    // False when there was no such memory.
    public bool Forget(string name)
    {
        string path = PathOf(name);
        bool existed = File.Exists(path);
        if (existed)
            File.Delete(path);
        SetIndexLine(Path.GetFileName(path), null);
        return existed;
    }

    // MEMORY.md as it is, cut when too long; "" without one.
    public string Index()
    {
        if (!File.Exists(IndexPath))
            return "";
        string text = File.ReadAllText(IndexPath).Trim();
        return text.Length <= MaxIndexChars ? text : text[..MaxIndexChars] + "\n(cut: the index is too long; forget what is no longer useful)";
    }

    // The file a name is kept in: letters and digits, the rest '-'.
    public string PathOf(string name)
    {
        var slug = new StringBuilder();
        foreach (char c in name.Trim().ToLowerInvariant()) {
            bool keep = char.IsAsciiLetterOrDigit(c);
            if (keep)
                slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }
        string file = slug.ToString().Trim('-');
        if (file.Length > 60)
            file = file[..60].TrimEnd('-');
        if (file.Length == 0)
            throw new ToolException("name needs some letters or digits.");
        // Not the index itself.
        if (file == "memory")
            file = "memory-note";
        return Path.Combine(Folder, file + ".md");
    }

    // Replaces the index line that links to `file` (or adds it at the end); null removes it.
    private void SetIndexLine(string file, string? line)
    {
        List<string> lines = File.Exists(IndexPath) ? File.ReadAllLines(IndexPath).ToList() : [];
        int at = lines.FindIndex(l => l.Contains($"]({file})", StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && line != null)
            lines[at] = line;
        else if (at >= 0)
            lines.RemoveAll(l => l.Contains($"]({file})", StringComparison.OrdinalIgnoreCase));
        else if (line != null)
            lines.Add(line);
        else
            return;
        Directory.CreateDirectory(Folder);
        File.WriteAllText(IndexPath, lines.Count == 0 ? "" : string.Join('\n', lines) + "\n");
    }

    // A file without a header is still listed, by its file name.
    internal static Memory Load(string path)
    {
        string text = File.ReadAllText(path).Replace("\r\n", "\n");
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string content = text;
        if (text.StartsWith("---\n") && text.IndexOf("\n---", 3, StringComparison.Ordinal) is int end and >= 0) {
            foreach (string line in text[4..end].Split('\n'))
                if (line.IndexOf(':') is int colon and > 0)
                    fields[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            content = text[(end + 4)..].TrimStart('\n');
        }
        return new Memory(fields.GetValueOrDefault("name") ?? Path.GetFileNameWithoutExtension(path),
            fields.GetValueOrDefault("description") ?? "", fields.GetValueOrDefault("type") ?? "", content.TrimEnd(), path);
    }

    private static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}
