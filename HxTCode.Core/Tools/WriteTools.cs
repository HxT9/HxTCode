using System.Text;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

// A change to one file, worked out but not made yet: the user sees the diff, then Apply makes it.
// Apply refuses when the file changed in the meantime. Outside is the file's real folder when it's
// outside the project (then it's always asked about, by folder). Deletes: the change removes the file.
// Full: the file's full path (for its checkpoint).
public sealed record Change(string Path, string Diff, Action Apply, string? Outside = null, bool Deletes = false, string? Full = null)
{
    public string Summary => LineDiff.Summary(Diff);
}

// A tool that changes files: Plan works the change out (or explains why it can't), the toolbox asks
// the user, then applies it.
public interface IChangeTool : ITool
{
    Change Plan(JsonObject arguments, CancellationToken cancel);
}

// Text files as they are on disk: their bytes, whether they start with a BOM, and their line breaks.
internal static class TextFile
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    public static (string Text, bool Bom) Read(string full)
    {
        byte[] bytes = File.ReadAllBytes(full);
        bool bom = bytes.AsSpan().StartsWith(Bom);
        return (new UTF8Encoding(false).GetString(bom ? bytes[3..] : bytes), bom);
    }

    public static void Write(string full, string text, bool bom)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text, new UTF8Encoding(bom));
    }

    // `text` (from the model, with \n) in the line breaks `like` uses.
    public static string LineBreaksLike(string text, string like)
    {
        text = text.Replace("\r\n", "\n");
        return like.Contains("\r\n") ? text.Replace("\n", "\r\n") : text;
    }

    // Apply's check, for any file: it still has the bytes the plan was made from.
    public static void Unchanged(string full, string path, byte[] before)
    {
        if (!File.Exists(full) || !File.ReadAllBytes(full).AsSpan().SequenceEqual(before))
            throw new ToolException($"{path} changed while waiting for the user's OK. Look at it again and redo the change.");
    }

    // Apply's check: the file still holds what the plan was made from.
    public static void Unchanged(string full, string path, string? before)
    {
        string? now = File.Exists(full) ? Read(full).Text : null;
        if (now != before)
            throw new ToolException($"{path} changed while waiting for the user's OK. Read it again and redo the change.");
    }

    public static string ExistingText(string full, string path)
    {
        if (Directory.Exists(full))
            throw new ToolException($"{path} is a folder.");
        if (!File.Exists(full))
            throw new ToolException($"{path} does not exist. Use write_file to make it.");
        if (!Workspace.IsText(full))
            throw new ToolException($"{path} is not a text file.");
        return Read(full).Text;
    }
}

// Replaces an exact piece of a file with new text.
public sealed class EditFileTool(Workspace workspace) : IChangeTool
{
    public ToolSpec Spec { get; } = new("edit_file",
        "Change a file by replacing an exact piece of its text. old_text must match the file exactly " +
        "(spaces and indentation too) and be there only once, unless replace_all is set: copy it from " +
        "read_file, without the line numbers. The user sees the change and approves it.",
        ToolBox.Schema(["path", "old_text", "new_text"],
            ("path", "string", "File path, relative to the workspace, or absolute."),
            ("old_text", "string", "The text to replace, exactly as it is in the file."),
            ("new_text", "string", "The text to put in its place."),
            ("replace_all", "boolean", "Replace every place old_text is, not just one. Default false.")));

    public string Title(JsonObject arguments) => "Edit " + workspace.Shown(ToolBox.Text(arguments, "path"));

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("edit_file needs the user's OK.");

    public Change Plan(JsonObject arguments, CancellationToken cancel)
    {
        string path = ToolBox.Required(arguments, "path");
        var (full, outside) = workspace.ResolveForChange(path);
        string before = TextFile.ExistingText(full, path);
        bool bom = TextFile.Read(full).Bom;
        string oldText = TextFile.LineBreaksLike(ToolBox.Required(arguments, "old_text"), before);
        string newText = TextFile.LineBreaksLike(ToolBox.Text(arguments, "new_text") ?? "", before);
        if (oldText == newText)
            throw new ToolException("old_text and new_text are the same: nothing to change.");

        int count = Count(before, oldText);
        if (count == 0)
            throw new ToolException($"old_text was not found in {path}. Read the file again and copy the text exactly.");
        if (count > 1 && !ToolBox.Flag(arguments, "replace_all"))
            throw new ToolException($"old_text is in {path} {count} times. Add lines around it so it's there once, or set replace_all.");

        string after = ToolBox.Flag(arguments, "replace_all") ? before.Replace(oldText, newText, StringComparison.Ordinal)
            : ReplaceFirst(before, oldText, newText);
        return new Change(workspace.Relative(full), LineDiff.Of(before, after), () => {
            TextFile.Unchanged(full, path, before);
            TextFile.Write(full, after, bom);
        }, outside, Full: full);
    }

    private static int Count(string text, string piece)
    {
        int count = 0;
        for (int at = text.IndexOf(piece, StringComparison.Ordinal); at >= 0; at = text.IndexOf(piece, at + piece.Length, StringComparison.Ordinal))
            ++count;
        return count;
    }

    private static string ReplaceFirst(string text, string piece, string with)
    {
        int at = text.IndexOf(piece, StringComparison.Ordinal);
        return string.Concat(text.AsSpan(0, at), with, text.AsSpan(at + piece.Length));
    }
}

// Makes a file, or puts new content in a whole file.
public sealed class WriteFileTool(Workspace workspace) : IChangeTool
{
    public ToolSpec Spec { get; } = new("write_file",
        "Make a new file, or replace all of a file's content. Missing folders are made. For a small change " +
        "to a file that exists, edit_file is better. The user sees the change and approves it.",
        ToolBox.Schema(["path", "content"],
            ("path", "string", "File path, relative to the workspace, or absolute."),
            ("content", "string", "The whole content of the file.")));

    public string Title(JsonObject arguments) => "Write " + workspace.Shown(ToolBox.Text(arguments, "path"));

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("write_file needs the user's OK.");

    public Change Plan(JsonObject arguments, CancellationToken cancel)
    {
        string path = ToolBox.Required(arguments, "path");
        var (full, outside) = workspace.ResolveForChange(path);
        if (Directory.Exists(full))
            throw new ToolException($"{path} is a folder.");
        string? before = null;
        bool bom = false;
        if (File.Exists(full)) {
            before = TextFile.ExistingText(full, path);
            bom = TextFile.Read(full).Bom;
        }
        string content = ToolBox.Text(arguments, "content") ?? throw new ToolException("\"content\" is required.");
        string after = before == null ? content : TextFile.LineBreaksLike(content, before);
        return new Change(workspace.Relative(full), LineDiff.Of(before ?? "", after), () => {
            TextFile.Unchanged(full, path, before);
            TextFile.Write(full, after, bom);
        }, outside, Full: full);
    }
}

// Deletes one file (never a folder).
public sealed class DeleteFileTool(Workspace workspace) : IChangeTool
{
    public ToolSpec Spec { get; } = new("delete_file",
        "Delete one file. Folders are not deleted. The user sees what goes and approves it.",
        ToolBox.Schema(["path"],
            ("path", "string", "File path, relative to the workspace, or absolute.")));

    public string Title(JsonObject arguments) => "Delete " + workspace.Shown(ToolBox.Text(arguments, "path"));

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("delete_file needs the user's OK.");

    public Change Plan(JsonObject arguments, CancellationToken cancel)
    {
        string path = ToolBox.Required(arguments, "path");
        var (full, outside) = workspace.ResolveForChange(path);
        if (Directory.Exists(full))
            throw new ToolException($"{path} is a folder. Only files are deleted.");
        if (!File.Exists(full))
            throw new ToolException($"{path} does not exist.");
        byte[] before = File.ReadAllBytes(full);
        string diff = Workspace.IsText(full) ? LineDiff.Of(TextFile.Read(full).Text, "")
            : $"(binary file, {before.Length} bytes)\n";
        return new Change(workspace.Relative(full), diff, () => {
            TextFile.Unchanged(full, path, before);
            File.Delete(full);
        }, outside, Deletes: true, Full: full);
    }
}
