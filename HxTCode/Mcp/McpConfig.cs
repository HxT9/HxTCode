using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HxTCode.Mcp;

public enum McpKind { Stdio, Http }

// One MCP server from mcp.json / .mcp.json: a command to start (stdio) or a URL to post to (http).
// Problem says why it can't be used (it shows as failed). Disabled ("disabled": true) keeps it off;
// Source is the file it came from, where disabling it is written.
public sealed record McpServerConfig(string Name, McpKind Kind, string Command = "", IReadOnlyList<string>? Args = null,
    IReadOnlyDictionary<string, string>? Env = null, string Url = "", IReadOnlyDictionary<string, string>? Headers = null,
    string? Problem = null)
{
    public IReadOnlyList<string> Args { get; init; } = Args ?? [];
    public IReadOnlyDictionary<string, string> Env { get; init; } = Env ?? new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> Headers { get; init; } = Headers ?? new Dictionary<string, string>();
    public bool Disabled { get; init; }
    public string? Source { get; init; }
}

// Claude Code's format: {"mcpServers": {"name": {"command", "args", "env"} or {"type": "http", "url", "headers"}}}.
// ${VAR} and ${VAR:-default} are filled from the environment.
public static partial class McpConfig
{
    // The user's file, then the project's: the project's server wins when both have the same name.
    public static IReadOnlyList<McpServerConfig> Load(string userPath, string projectPath) =>
        Merge(Read(userPath), Read(projectPath));

    public static IReadOnlyList<McpServerConfig> Merge(IReadOnlyList<McpServerConfig> user, IReadOnlyList<McpServerConfig> project)
    {
        var merged = user.Where(u => project.All(p => p.Name != u.Name)).ToList();
        merged.AddRange(project);
        return merged;
    }

    // Nothing when the file is missing; a broken file shows as one failed server named after it.
    public static IReadOnlyList<McpServerConfig> Read(string path)
    {
        string text;
        try {
            if (!File.Exists(path))
                return [];
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return [new McpServerConfig(Path.GetFileName(path), McpKind.Stdio, Problem: e.Message)];
        }
        return Parse(text, Path.GetFileName(path), Environment.GetEnvironmentVariable).Select(s => s with { Source = path }).ToList();
    }

    // Writes "disabled": true into the server's entry (or takes it out); the rest of the file stays.
    // Comments in it are lost. Throws IOException and the like when the file can't be written.
    public static void SetDisabled(string path, string name, bool disabled)
    {
        JsonNode? root = JsonNode.Parse(File.ReadAllText(path), documentOptions: Options);
        if (root?["mcpServers"]?[name] is not JsonObject server)
            throw new IOException($"{Path.GetFileName(path)} has no server named {name}.");
        if (disabled)
            server["disabled"] = true;
        else
            server.Remove("disabled");
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + Environment.NewLine);
    }

    private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static IReadOnlyList<McpServerConfig> Parse(string text, string fileName, Func<string, string?> variable)
    {
        JsonNode? root;
        try {
            root = JsonNode.Parse(text, documentOptions: Options);
        }
        catch (JsonException e) {
            return [new McpServerConfig(fileName, McpKind.Stdio, Problem: $"{fileName} is not valid JSON: {e.Message}")];
        }
        if (root?["mcpServers"] is not JsonObject servers)
            return [];
        var list = new List<McpServerConfig>();
        foreach (var (name, node) in servers)
            list.Add(node is JsonObject server
                ? Server(name, server, s => Expand(s, variable)) with { Disabled = server["disabled"] is JsonValue off && off.TryGetValue(out bool yes) && yes }
                : new McpServerConfig(name, McpKind.Stdio, Problem: "Its entry is not an object."));
        return list;
    }

    private static McpServerConfig Server(string name, JsonObject json, Func<string, string> expand)
    {
        string type = Text(json, "type")?.ToLowerInvariant() ?? (json["url"] != null ? "http" : "stdio");
        switch (type) {
        case "stdio":
            string command = expand(Text(json, "command") ?? "");
            if (command.Length == 0)
                return new McpServerConfig(name, McpKind.Stdio, Problem: "No \"command\" to start.");
            return new McpServerConfig(name, McpKind.Stdio, command,
                json["args"] is JsonArray args ? args.Select(a => expand(a?.ToString() ?? "")).ToList() : [],
                Map(json["env"], expand));
        case "http" or "streamable-http":
            string url = expand(Text(json, "url") ?? "");
            if (!Uri.TryCreate(url, UriKind.Absolute, out _))
                return new McpServerConfig(name, McpKind.Http, Problem: "No valid \"url\".");
            return new McpServerConfig(name, McpKind.Http, Url: url, Headers: Map(json["headers"], expand));
        case "sse":
            return new McpServerConfig(name, McpKind.Http, Problem: "The old SSE transport is not supported; use \"type\": \"http\".");
        default:
            return new McpServerConfig(name, McpKind.Stdio, Problem: $"Unknown type \"{type}\".");
        }
    }

    private static string? Text(JsonObject json, string name) =>
        json[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static Dictionary<string, string> Map(JsonNode? node, Func<string, string> expand)
    {
        var map = new Dictionary<string, string>();
        if (node is JsonObject json)
            foreach (var (key, value) in json)
                map[key] = expand(value?.ToString() ?? "");
        return map;
    }

    // "${HOME}/x" and "${TOKEN:-none}": unset variables without a default become empty.
    internal static string Expand(string text, Func<string, string?> variable) =>
        VariablePattern().Replace(text, m => variable(m.Groups[1].Value) is { Length: > 0 } value ? value
            : m.Groups[2].Success ? m.Groups[2].Value : "");

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)(?::-([^}]*))?\}")]
    private static partial Regex VariablePattern();
}
