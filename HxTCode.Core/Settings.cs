using System.Text.Json;
using System.Text.Json.Serialization;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode;

// How the app looks: its colors, and for Starry stars moving behind the prompt (see UiStyles).
[JsonConverter(typeof(UiStyleConverter))]
public enum UiStyle { Dark, Starry }

// Saved by name. The styles that were dropped load as the closest one left: StarryNight as Starry,
// the rest (Classic, Ocean, ...) as Dark.
public sealed class UiStyleConverter : JsonConverter<UiStyle>
{
    public override UiStyle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && reader.GetString() is "Starry" or "StarryNight" ? UiStyle.Starry : UiStyle.Dark;

    public override void Write(Utf8JsonWriter writer, UiStyle value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

// Off: nothing. Bell: the terminal bell. BellAndSystem: the bell, a desktop notification where the
// terminal shows them, and on Windows a flashing taskbar button.
[JsonConverter(typeof(JsonStringEnumConverter<NotifyMode>))]
public enum NotifyMode { Off, Bell, BellAndSystem }

public static class NotifyModes
{
    // In the order of the enum, as /settings lists them.
    public static readonly string[] Names = ["Off", "Bell", "Bell + system notification"];

    // The seconds typed in /settings; `keep` when it isn't a number of seconds (0 is: every turn).
    public static int Seconds(string text, int keep) =>
        int.TryParse(text.Trim().TrimEnd('s'), out int seconds) && seconds >= 0 ? Math.Min(seconds, 24 * 3600) : keep;
}

// What the screen shows besides the chat.
public sealed class UiOptions
{
    // In the order of Get and Set, as /settings lists them.
    public static readonly string[] Names = [
        "Show model prefill/generation tk/s", "Show context usage", "Show total tokens",
    ];

    public bool ShowSpeed { get; set; } = true;
    public bool ShowContext { get; set; } = true;
    public bool ShowTokens { get; set; } = true;

    // How HxTCode tells the user that a long answer is done (or waits on a question), and how long is long.
    public NotifyMode Notify { get; set; } = NotifyMode.BellAndSystem;
    public int NotifyAfterSeconds { get; set; } = LongTurns.DefaultSeconds;

    public bool Get(int index) => index switch {
        0 => ShowSpeed,
        1 => ShowContext,
        _ => ShowTokens,
    };

    public void Set(int index, bool value)
    {
        switch (index) {
        case 0: ShowSpeed = value; break;
        case 1: ShowContext = value; break;
        default: ShowTokens = value; break;
        }
    }
}

// One project's own box: its kind and container image (null: the usual ones).
public sealed class ProjectSandbox
{
    public SandboxKind? Kind { get; set; }
    public string? Image { get; set; }
}

// The mode HxTCode starts in, and Auto mode's judge (empty: the chat's own endpoint and model).
public sealed class PermissionOptions
{
    public PermissionMode Mode { get; set; } = PermissionMode.Normal;
    public string JudgeUrl { get; set; } = "";
    public string JudgeModel { get; set; } = "";
    // When the model's commands run in a sandbox, whether they may use the network there, and folders
    // outside the project always let in ("~/" is the home folder), to read or to change.
    public SandboxMode Sandbox { get; set; } = SandboxMode.Auto;
    public bool SandboxNetwork { get; set; } = true;
    public List<string> SandboxRead { get; set; } = [];
    public List<string> SandboxWrite { get; set; } = [];
    // Which box, and for a container the engine and image; SandboxProjects overrides them for a project
    // (by its folder).
    public SandboxKind SandboxKind { get; set; } = OperatingSystem.IsWindows() ? SandboxKind.Wsl : SandboxKind.Native;
    public string SandboxEngine { get; set; } = "podman";
    public string SandboxImage { get; set; } = "mcr.microsoft.com/dotnet/sdk:10.0";
    // The WSL box's distro (empty: the first that isn't podman's or docker's own).
    public string SandboxDistro { get; set; } = "";
    public Dictionary<string, ProjectSandbox> SandboxProjects { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // The box for the project in `folder`, and its container (used when the box is one).
    public (SandboxKind Kind, ContainerBox Container) SandboxFor(string folder)
    {
        string key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        ProjectSandbox? own = SandboxProjects.FirstOrDefault(p => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Key)), key,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).Value;
        return (own?.Kind ?? SandboxKind, new ContainerBox(SandboxEngine, own?.Image is { Length: > 0 } image ? image : SandboxImage));
    }

    // Where the judge lives: the chat's connection, or the same kind with the judge's URL and model.
    // The chat's API key goes along only to the chat's own server.
    public IConnection JudgeConnection(IConnection chat)
    {
        if (JudgeUrl.Trim().Length == 0 && JudgeModel.Trim().Length == 0)
            return chat;
        var current = chat as IOpenAiConnection;
        string url = JudgeUrl.Trim() is { Length: > 0 } given ? given : current?.Url ?? LocalOpenAiConnection.DefaultUrl;
        bool sameServer = current != null && string.Equals(LocalOpenAiConnection.ApiRoot(url),
            LocalOpenAiConnection.ApiRoot(current.Url), StringComparison.OrdinalIgnoreCase);
        return new LocalOpenAiConnection {
            Url = url,
            Model = JudgeModel.Trim() is { Length: > 0 } model ? model : current?.Model ?? "",
            ApiKey = sameServer ? current!.ApiKey : "",
        };
    }
}

// Where web_search asks: DuckDuckGo needs no key; SearXNG is an instance of the user's own.
[JsonConverter(typeof(JsonStringEnumConverter<SearchProvider>))]
public enum SearchProvider { DuckDuckGo, SearXNG }

public sealed class WebOptions
{
    // In the order of the enum, as /settings lists them.
    public static readonly string[] Names = ["DuckDuckGo (no key needed)", "SearXNG (your instance, URL below)"];

    public SearchProvider Search { get; set; } = SearchProvider.DuckDuckGo;
    // The SearXNG instance, e.g. http://localhost:8888 (it must allow format=json).
    public string SearxngUrl { get; set; } = "";
}

// The HxTCode server this CLI shows its session on (when it's running), so other UIs can attach.
public sealed class ServerOptions
{
    public const string DefaultUrl = "http://127.0.0.1:9440";

    public bool Link { get; set; } = true;
    public string Url { get; set; } = DefaultUrl;
    // Where the server's screen starts a new session (n) unless changed there; "" for the folder
    // the server was started in.
    public string Folder { get; set; } = "";
}

// The server's Telegram bot: on when there's a token (from @BotFather); only the Telegram user ids
// in Users may use it (it runs commands on this computer).
public sealed class TelegramOptions
{
    public string Token { get; set; } = "";
    public List<long> Users { get; set; } = [];
}

public sealed class Settings
{
    public IConnection Connection { get; set; } = new LocalOpenAiConnection();
    // The endpoint types not in use, as last set (their keys too), for when /settings switches back.
    public List<IConnection> OtherConnections { get; set; } = [];
    public UiStyle Style { get; set; } = UiStyle.Dark;
    public UiOptions Ui { get; set; } = new();
    public CompactOptions Compact { get; set; } = new();
    // Tool steps one prompt may take (0: no limit).
    public int ToolSteps { get; set; } = ChatSession.DefaultMaxSteps;
    public PermissionOptions Permissions { get; set; } = new();
    public WebOptions Web { get; set; } = new();
    public ServerOptions Server { get; set; } = new();
    public TelegramOptions Telegram { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // ~/.HxTCode/settings.json (or in HXTCODE_HOME, see Home).
    public static string DefaultPath => Home.SettingsPath(Home.Variable, Home.UserProfile);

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
