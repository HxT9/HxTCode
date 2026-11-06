using HxTCode.Tools;

namespace HxTCode;

// What going back to before one of the user's messages takes back: the conversation, the files the
// model changed since, or both.
public enum RewindMode { Both, Conversation, Code }

public static class RewindChoices
{
    // The answers to "go back?" and what each does (null: nothing). With no files to put back, only
    // the conversation can go.
    public static (string Row, RewindMode? Mode)[] For(int files) => files == 0
        ? [("Yes, go back", RewindMode.Conversation), ("No", null)]
        : [
            ("Go back in the conversation and the code", RewindMode.Both),
            ("Only the conversation (files stay as they are)", RewindMode.Conversation),
            ("Only the code (the conversation stays)", RewindMode.Code),
            ("Cancel", null),
        ];

    // One row of the details box: what happens to the file. `path` is how it shows.
    public static string Describe(FileRestore file, string path)
    {
        string what = file.Kind switch {
            RestoreKind.Delete => "delete   " + path + "  (the model made it)",
            RestoreKind.Recreate => "recreate " + path + "  (the model deleted it)",
            _ => "restore  " + path,
        };
        return file.ChangedSince ? what + "  · changed since by someone else, those edits go too" : what;
    }

    // The toast once the files are back.
    public static string Summary(IReadOnlyList<(FileRestore File, string? Error)> done)
    {
        int failed = done.Count(d => d.Error != null);
        int changed = done.Count(d => d.Error == null && d.File.ChangedSince);
        string text = Files(done.Count - failed) + " put back";
        if (changed > 0)
            text += $" ({changed} had been changed by someone else since)";
        if (failed > 0)
            text += $"; {Files(failed)} couldn't be: {done.First(d => d.Error != null).Error}";
        return text;
    }

    private static string Files(int count) => count == 1 ? "1 file" : $"{count} files";
}
