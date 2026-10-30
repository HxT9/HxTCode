using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HxTCode.Tools;

// What going back does to one file: puts its old content back, deletes it (the model made it), or
// makes it again (the model deleted it). ChangedSince: it's not as the model's last change left it,
// so someone else changed it after (those edits are lost too).
public enum RestoreKind { Restore, Delete, Recreate }

public sealed record FileRestore(string Full, RestoreKind Kind, bool ChangedSince);

// Files as they were before the model changed them, so going back to an earlier message can put
// them back. Each change saves the file's bytes (or that it wasn't there) with its turn: the index of
// the user's message that started it. Only the model's changes are here, never the user's !commands.
// Kept in a folder: index.jsonl lists them, <name>.bak holds the bytes. Lines are only appended:
// {"turn", "file", "backup", "after"} for a change (backup null: there was no file; after: the hash it
// left, null when it deleted it), {"restored": n} when the code went back to before message n (those
// changes are undone), {"detached": n} when only the conversation did (those changes now come before
// the next message n, so going back to it keeps them).
public sealed class Checkpoints(string folder)
{
    private sealed record Saved(int Turn, string File, string? Backup, string? After);

    private readonly object locker = new();
    private List<Saved>? saved;

    public string Folder => folder;

    private string Index => Path.Combine(folder, "index.jsonl");

    // The file at `full` before a change to it (null: there was none), read before the change is made.
    public static byte[]? Snapshot(string full) => File.Exists(full) ? File.ReadAllBytes(full) : null;

    // After the model changed `full` in the turn started by message `turn`; `before` is its Snapshot.
    public void Record(int turn, string full, byte[]? before)
    {
        lock (locker) {
            Directory.CreateDirectory(folder);
            string? backup = null;
            if (before != null) {
                backup = Guid.NewGuid().ToString("N") + ".bak";
                File.WriteAllBytes(Path.Combine(folder, backup), before);
            }
            var change = new Saved(turn, Path.GetFullPath(full), backup, Hash(full));
            Append(new JsonObject { ["turn"] = turn, ["file"] = change.File, ["backup"] = backup, ["after"] = change.After });
            Load().Add(change);
        }
    }

    // What going back to before message `from` would do: every file the model changed since, as it
    // was before the first of those changes. Files already that way are left out.
    public IReadOnlyList<FileRestore> Plan(int from)
    {
        lock (locker) {
            var plan = new List<FileRestore>();
            foreach (var changes in Load().Where(s => s.Turn >= from).GroupBy(s => s.File, StringComparer.OrdinalIgnoreCase)) {
                Saved first = changes.First();
                string? now = Hash(first.File);
                if (now == BackupHash(first))
                    continue;
                RestoreKind kind = first.Backup == null ? RestoreKind.Delete : now == null ? RestoreKind.Recreate : RestoreKind.Restore;
                plan.Add(new FileRestore(first.File, kind, now != changes.Last().After));
            }
            return plan;
        }
    }

    // Puts the files back as Plan says. Their changes are forgotten, done or not; a file that
    // couldn't be put back comes with the error.
    public IReadOnlyList<(FileRestore File, string? Error)> Restore(int from)
    {
        lock (locker) {
            var done = new List<(FileRestore, string?)>();
            foreach (FileRestore file in Plan(from)) {
                try {
                    Saved first = Load().First(s => s.Turn >= from && string.Equals(s.File, file.Full, StringComparison.OrdinalIgnoreCase));
                    if (first.Backup == null)
                        File.Delete(file.Full);
                    else {
                        byte[] bytes = File.ReadAllBytes(Path.Combine(folder, first.Backup));
                        Directory.CreateDirectory(Path.GetDirectoryName(file.Full)!);
                        File.WriteAllBytes(file.Full, bytes);
                    }
                    done.Add((file, null));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    done.Add((file, e.Message));
                }
            }
            Append(new JsonObject { ["restored"] = from });
            Load().RemoveAll(s => s.Turn >= from);
            return done;
        }
    }

    // The conversation went back to before message `from` but the files stayed as they are.
    public void Detach(int from)
    {
        lock (locker) {
            if (!Load().Any(s => s.Turn >= from))
                return;
            Append(new JsonObject { ["detached"] = from });
            Detached(Load(), from);
        }
    }

    private static void Detached(List<Saved> changes, int from)
    {
        for (int i = 0; i < changes.Count; ++i)
            if (changes[i].Turn >= from)
                changes[i] = changes[i] with { Turn = from - 1 };
    }

    private void Append(JsonObject line)
    {
        Directory.CreateDirectory(folder);
        File.AppendAllText(Index, line.ToJsonString() + "\n");
    }

    // The changes so far, read from the folder the first time.
    private List<Saved> Load()
    {
        if (saved != null)
            return saved;
        saved = [];
        string[] lines;
        try {
            lines = File.ReadAllLines(Index);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return saved;
        }
        foreach (string text in lines) {
            try {
                if (JsonNode.Parse(text) is not JsonObject line)
                    continue;
                if (line["restored"] is JsonValue restored)
                    saved.RemoveAll(s => s.Turn >= restored.GetValue<int>());
                else if (line["detached"] is JsonValue detached)
                    Detached(saved, detached.GetValue<int>());
                else if (line["file"]?.GetValue<string>() is { } file && line["turn"] is JsonValue turn)
                    saved.Add(new Saved(turn.GetValue<int>(), file, line["backup"]?.GetValue<string>(), line["after"]?.GetValue<string>()));
            }
            // A broken line (a crash mid-write) or a value of the wrong kind.
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
        }
        return saved;
    }

    private string? BackupHash(Saved change)
    {
        if (change.Backup == null)
            return null;
        string path = Path.Combine(folder, change.Backup);
        return File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "";
    }

    // The file's content as a hash; null when there's no file.
    private static string? Hash(string full) =>
        File.Exists(full) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full))) : null;
}
