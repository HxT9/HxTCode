namespace HxTCode;

// One instructions file the model gets in its system prompt, and what it says (cut when too long).
public sealed record InstructionFile(string Path, string Text);

// The user's standing instructions: HXTCODE.md in the HxTCode home folder (for every project), then
// in each folder from the top of the project (its git root, else the drive) down to the project
// folder. A folder without HXTCODE.md may have CLAUDE.md or AGENTS.md instead.
public static class Instructions
{
    public const string FileName = "HXTCODE.md";
    // Looked for, in this order, when a folder has no HXTCODE.md.
    public static readonly string[] Fallbacks = ["CLAUDE.md", "AGENTS.md"];
    // Per file: a huge file shouldn't fill the model's context.
    public const int MaxChars = 12_000;

    // Next to settings.json.
    public static string UserFolder => Path.GetDirectoryName(Settings.DefaultPath)!;

    // Outer first, so the closer files (more specific) come last.
    public static IReadOnlyList<InstructionFile> Find(string projectRoot, string? userFolder)
    {
        var found = new List<InstructionFile>();
        if (userFolder != null && Read(userFolder, [FileName]) is { } user)
            found.Add(user);
        foreach (string folder in Folders(projectRoot))
            if (Read(folder, [FileName, .. Fallbacks]) is { } file && !found.Any(f => SamePath(f.Path, file.Path)))
                found.Add(file);
        return found;
    }

    // The project folder and those above it, up to the one holding .git (or the drive), outer first.
    public static IReadOnlyList<string> Folders(string projectRoot)
    {
        var folders = new List<string>();
        for (string? folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)); folder != null; folder = Path.GetDirectoryName(folder)) {
            folders.Add(folder);
            // A worktree's .git is a file.
            string git = Path.Combine(folder, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                break;
        }
        folders.Reverse();
        return folders;
    }

    // The first of `names` there, cut to MaxChars.
    private static InstructionFile? Read(string folder, string[] names)
    {
        foreach (string name in names) {
            string path = Path.Combine(folder, name);
            if (!File.Exists(path))
                continue;
            try {
                return new InstructionFile(path, Cut(File.ReadAllText(path)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                return null;
            }
        }
        return null;
    }

    internal static string Cut(string text)
    {
        text = text.Trim();
        return text.Length <= MaxChars ? text : text[..MaxChars] + $"\n(cut: the file is longer than {MaxChars} characters)";
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
