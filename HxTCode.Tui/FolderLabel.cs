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
}
