using System.Text.Json;

namespace HxTCode.Telegram;

// Which conversation each chat was in (its folder and id), kept in a file: after a restart the
// chat goes on with it. No file (null path) keeps it only while the bot runs.
public sealed class ChatMemory(string? path)
{
    public sealed record Place(string Folder, string SessionId);

    private readonly Lock gate = new();
    private Dictionary<long, Place>? places;

    public Place? Get(long chat)
    {
        lock (gate)
            return Places().GetValueOrDefault(chat);
    }

    // Null forgets it.
    public void Set(long chat, Place? place)
    {
        lock (gate) {
            Dictionary<long, Place> all = Places();
            if (place == null ? !all.Remove(chat) : all.GetValueOrDefault(chat) == place)
                return;
            if (place != null)
                all[chat] = place;
            if (path == null)
                return;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(all));
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // Only the next restart misses it.
            }
        }
    }

    private Dictionary<long, Place> Places()
    {
        if (places != null)
            return places;
        try {
            places = path != null && File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<long, Place>>(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
        }
        return places ??= [];
    }
}
