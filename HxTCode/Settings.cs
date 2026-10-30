using System.Text.Json;
using System.Text.Json.Serialization;
using HxTCode.Connections;

namespace HxTCode;

// How the app looks. StarryNight puts twinkling stars behind the prompt.
[JsonConverter(typeof(JsonStringEnumConverter<UiStyle>))]
public enum UiStyle { Classic, StarryNight }

public static class UiStyles
{
    // In the order of the enum, as /settings lists them.
    public static readonly string[] Names = ["Classic", "Starry night"];

    public static string Name(UiStyle style) => Names[(int)style];
}

public sealed class Settings
{
    public IConnection Connection { get; set; } = new LocalOpenAiConnection();
    public UiStyle Style { get; set; } = UiStyle.Classic;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // %APPDATA%\HxTCode\settings.json on Windows, ~/.config/HxTCode/settings.json elsewhere.
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HxTCode", "settings.json");

    // Defaults when the file is missing or unreadable, so a broken file never stops the app.
    public static Settings Load(string path)
    {
        try {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new Settings();
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException or UnauthorizedAccessException) { }
        return new Settings();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Write aside and swap, so a crash mid-write can't leave half a file.
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }
}
