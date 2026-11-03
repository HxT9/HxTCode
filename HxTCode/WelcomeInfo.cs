using System.Reflection;

namespace HxTCode;

// The box beside the logo: label and text per row.
public static class WelcomeInfo
{
    // "1.0.0 (dd9970f)" from "1.0.0+dd9970f…", or just the version.
    public static string Version(string? informational)
    {
        if (string.IsNullOrEmpty(informational))
            return "?";
        int plus = informational.IndexOf('+');
        if (plus < 0)
            return informational;
        string commit = informational[(plus + 1)..];
        return $"{informational[..plus]} ({commit[..Math.Min(7, commit.Length)]})";
    }

    public static string Version() =>
        Version(typeof(WelcomeInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    // What /resume would find: how many, and the last one.
    public static string Resume(IReadOnlyList<SessionInfo> sessions) => sessions switch {
        [] => "no saved conversations here yet",
        [var last, ..] => $"{sessions.Count} saved, last \"{Shorten(last.Title, 30)}\" ({last.Updated:dd MMM HH:mm}): /resume",
    };

    public static IReadOnlyList<(string Label, string Text)> Rows(string version, string folder, IReadOnlyList<SessionInfo> sessions) => [
        ("Version", version),
        ("Folder", folder),
        ("Resume", Resume(sessions)),
        ("Help", "/help for keys and commands"),
    ];

    private static string Shorten(string text, int max)
    {
        string line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }
}
