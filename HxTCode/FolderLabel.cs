namespace HxTCode;

// The working folder as the bottom line shows it: under the home folder it starts with "~".
public static class FolderLabel
{
    public static string For(string folder, string home)
    {
        if (home.Length == 0)
            return folder;
        home = Path.TrimEndingDirectorySeparator(home);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(folder, home, comparison))
            return "~";
        if (folder.StartsWith(home + Path.DirectorySeparatorChar, comparison))
            return "~" + folder[home.Length..];
        return folder;
    }

    // At most `max` characters: a longer one keeps its end, the part that tells folders apart.
    public static string Short(string folder, string home, int max)
    {
        string label = For(folder, home);
        return label.Length <= max ? label : "…" + label[^(max - 1)..];
    }
}
