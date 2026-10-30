using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode;

// A message as the session keeps it: what the model sees, plus what only the screen shows
// (the thinking before an answer, how a tool run went).
public sealed record SessionEntry(ChatMessage Message, string? Thinking = null, int ThoughtSeconds = 0, ToolResult? Result = null,
    ShellRun? Shell = null);

public sealed record SessionInfo(string Id, string Title, DateTime Updated, int Messages);

// Saved conversations, one folder per project folder: <root>/projects/<key>/<id>.jsonl.
// Each line is one record: {"input": ...} for what was typed in the prompt (commands too), or a message.
// Lines are only ever appended, so a crash loses at most the line being written.
public sealed class SessionStore
{
    private readonly object writing = new();
    // Quotes and non-ASCII stay as they are, so the files read like text.
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Folder { get; }

    public SessionStore(string root, string workDir)
    {
        Folder = Path.Combine(root, "projects", Key(workDir));
    }

    // ~/.HxTCode
    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".HxTCode");

    // The folder's full path with everything but letters and digits made a '-'.
    public static string Key(string workDir)
    {
        string full = Path.GetFullPath(workDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var key = new StringBuilder(full.Length);
        foreach (char c in full)
            key.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        return key.ToString();
    }

    // Ids sort by when they were made. The file shows up with its first line.
    public static string NewId() =>
        DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];

    private string PathOf(string id) => Path.Combine(Folder, id + ".jsonl");

    public void AppendInput(string id, string text) => Append(id, new JsonObject { ["input"] = text });

    public void Append(string id, SessionEntry entry) => Append(id, ToJson(entry));

    private void Append(string id, JsonObject line)
    {
        lock (writing) {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(PathOf(id), line.ToJsonString(Plain) + "\n");
        }
    }

    // Sessions with at least one message, newest first.
    public IReadOnlyList<SessionInfo> List()
    {
        var sessions = new List<SessionInfo>();
        foreach (string id in Ids()) {
            var messages = Load(id);
            if (messages.Count == 0)
                continue;
            string title = messages.FirstOrDefault(e => e.Message.Role == ChatRole.User)?.Message.Content ?? "";
            sessions.Add(new SessionInfo(id, title.ReplaceLineEndings(" ").Trim(), File.GetLastWriteTime(PathOf(id)), messages.Count));
        }
        return sessions.OrderByDescending(s => s.Updated).ThenByDescending(s => s.Id, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<SessionEntry> Load(string id)
    {
        var entries = new List<SessionEntry>();
        foreach (JsonObject line in Lines(id))
            if (FromJson(line) is { } entry)
                entries.Add(entry);
        return entries;
    }

    // Everything typed in this folder's sessions, oldest first: the prompt's Up/Down history.
    public IReadOnlyList<string> Inputs()
    {
        var inputs = new List<string>();
        foreach (string id in Ids().Order(StringComparer.Ordinal))
            foreach (JsonObject line in Lines(id))
                if (line["input"]?.GetValueKind() == JsonValueKind.String)
                    inputs.Add(line["input"]!.GetValue<string>());
        return inputs;
    }

    private IEnumerable<string> Ids()
    {
        if (!Directory.Exists(Folder))
            return [];
        return Directory.EnumerateFiles(Folder, "*.jsonl").Select(f => Path.GetFileNameWithoutExtension(f)!);
    }

    // The lines that parse; a broken one (a crash mid-write) is skipped.
    private IEnumerable<JsonObject> Lines(string id)
    {
        string[] lines;
        try {
            lines = File.ReadAllLines(PathOf(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            yield break;
        }
        foreach (string text in lines) {
            JsonObject? line = null;
            try {
                line = JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException) { }
            if (line != null)
                yield return line;
        }
    }

    private static JsonObject ToJson(SessionEntry entry)
    {
        ChatMessage m = entry.Message;
        var json = new JsonObject {
            ["role"] = m.Role.ToString().ToLowerInvariant(),
            ["content"] = m.Content,
        };
        if (m.ToolCalls is { Count: > 0 } calls)
            json["calls"] = new JsonArray(calls.Select(c => (JsonNode)new JsonObject {
                ["id"] = c.Id, ["name"] = c.Name, ["arguments"] = c.Arguments,
            }).ToArray());
        if (m.ToolCallId != null)
            json["callId"] = m.ToolCallId;
        if (!string.IsNullOrEmpty(entry.Thinking)) {
            json["thinking"] = entry.Thinking;
            json["thoughtSeconds"] = entry.ThoughtSeconds;
        }
        if (entry.Shell is { } run)
            json["shell"] = new JsonObject { ["command"] = run.Command, ["output"] = run.Output, ["exitCode"] = run.ExitCode, ["folder"] = run.Folder };
        if (entry.Result is { } result) {
            json["summary"] = result.Summary;
            json["ok"] = result.Ok;
        }
        return json;
    }

    private static SessionEntry? FromJson(JsonObject json)
    {
        try {
            if (json["role"]?.GetValue<string>() is not { } roleName || !Enum.TryParse(roleName, true, out ChatRole role))
                return null;
            string content = json["content"]?.GetValue<string>() ?? "";
            List<ToolCall>? calls = (json["calls"] as JsonArray)?
                .OfType<JsonObject>()
                .Select(c => new ToolCall(c["id"]?.GetValue<string>() ?? "", c["name"]?.GetValue<string>() ?? "", c["arguments"]?.GetValue<string>() ?? ""))
                .ToList();
            string? callId = json["callId"]?.GetValue<string>();
            var message = new ChatMessage(role, content, calls is { Count: > 0 } ? calls : null, callId);
            ToolResult? result = json["ok"] is { } ok
                ? new ToolResult(content, json["summary"]?.GetValue<string>() ?? "", ok.GetValue<bool>())
                : null;
            ShellRun? run = json["shell"] is JsonObject shell
                ? new ShellRun(shell["command"]?.GetValue<string>() ?? "", shell["output"]?.GetValue<string>() ?? "", shell["exitCode"]?.GetValue<int>() ?? 0,
                    shell["folder"]?.GetValue<string>() ?? "")
                : null;
            return new SessionEntry(message, json["thinking"]?.GetValue<string>(), json["thoughtSeconds"]?.GetValue<int>() ?? 0, result, run);
        }
        // A value of the wrong kind.
        catch (Exception e) when (e is InvalidOperationException or FormatException) {
            return null;
        }
    }
}
