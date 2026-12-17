using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode;

// A message as the session keeps it: what the model sees, plus what only the screen shows
// (the thinking before an answer, how a tool run went, what the user typed when files went with it).
// A compaction is an entry too: its Summary, in a message that stands for everything before it.
public sealed record SessionEntry(ChatMessage Message, string? Thinking = null, int ThoughtSeconds = 0, ToolResult? Result = null,
    ShellRun? Shell = null, string? Typed = null, bool Event = false, string? Summary = null, string? Recent = null)
{
    // The user's message as they typed it: without the files their @mentions attached.
    public string Shown => Typed ?? Message.Content;
    public bool Compacted => Summary != null;

    // `recent`: the last messages as they were (Compaction.Recent), after the summary.
    public static SessionEntry Compact(string summary, string? recent = null) =>
        new(new ChatMessage(ChatRole.User, Compaction.Message(summary, recent)), Summary: summary, Recent: recent);
}

public sealed record SessionInfo(string Id, string Title, DateTime Updated, int Messages);

// A message of the user's to go back to (Esc): its index among the session's entries, and the text
// to put back in the prompt ("!command" for a shell run).
public sealed record RewindPoint(int Index, string Text)
{
    public static IReadOnlyList<RewindPoint> From(IReadOnlyList<SessionEntry> entries)
    {
        var points = new List<RewindPoint>();
        for (int i = 0; i < entries.Count; ++i)
            if (entries[i].Message.Role == ChatRole.User && !entries[i].Event && !entries[i].Compacted)
                points.Add(new RewindPoint(i, entries[i].Shell is { } run ? "!" + run.Command : entries[i].Shown));
        return points;
    }
}

// Saved conversations, one folder per project folder: <root>/projects/<key>/<id>.jsonl.
// Each line is one record: {"input": ...} for what was typed in the prompt (commands too), or a message.
// A running turn adds {"draft": message} and {"draftText": piece of the answer} lines, which count
// only when the app closed before the turn ended (with its messages, or {"dropped": true}).
// {"rewind": n} keeps only the first n messages (the user went back to before one of theirs).
// {"compact": summary, "recent": last messages} is a compaction: the model goes on from the summary, the screen still shows
// what came before it (it counts as one of the n messages of a rewind).
// Lines are only ever appended, so a crash loses at most the line being written.
public sealed class SessionStore
{
    // Ends an answer brought back from drafts.
    public const string CutOff = "(cut off: HxTCode closed before the answer was done)";
    private const string NotRun = "Not run: HxTCode closed.";
    // How often a running answer's text is written: a crash loses at most this much of it.
    private static readonly TimeSpan DraftEvery = TimeSpan.FromSeconds(1);

    private readonly object writing = new();
    private readonly TimeProvider time;
    // Answer text not written yet, by session, and when some was last written.
    private readonly Dictionary<string, (StringBuilder Text, DateTimeOffset Written)> pending = [];
    // Quotes and non-ASCII stay as they are, so the files read like text.
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Folder { get; }

    public SessionStore(string root, string workDir, TimeProvider? time = null)
    {
        Folder = Path.Combine(root, "projects", Key(workDir));
        this.time = time ?? TimeProvider.System;
    }

    // ~/.HxTCode
    public static string DefaultRoot =>
        Home.SessionsRoot(Home.Variable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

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

    // Where the session's file checkpoints are kept (the model's changes, to go back on).
    public string CheckpointsFolder(string id) => Path.Combine(Folder, id + ".checkpoints");

    public void AppendInput(string id, string text) => Append(id, new JsonObject { ["input"] = text });

    public void Append(string id, SessionEntry entry) =>
        Append(id, entry.Summary is { } summary ? Compacted(summary, entry.Recent) : ToJson(entry), endsDraft: true);

    private static JsonObject Compacted(string summary, string? recent)
    {
        var line = new JsonObject { ["compact"] = summary };
        if (recent != null)
            line["recent"] = recent;
        return line;
    }

    public void AppendDraft(string id, SessionEntry entry) => Append(id, new JsonObject { ["draft"] = ToJson(entry) }, endsDraft: true);

    public void AppendDropped(string id) => Append(id, new JsonObject { ["dropped"] = true }, endsDraft: true);

    public void AppendRewind(string id, int keep) => Append(id, new JsonObject { ["rewind"] = keep }, endsDraft: true);

    public void AppendDraftText(string id, string text)
    {
        lock (writing) {
            var draft = pending.TryGetValue(id, out var waiting) ? waiting : (Text: new StringBuilder(), Written: DateTimeOffset.MinValue);
            draft.Text.Append(text);
            DateTimeOffset now = time.GetUtcNow();
            if (now - draft.Written >= DraftEvery) {
                Append(id, new JsonObject { ["draftText"] = draft.Text.ToString() });
                draft = (draft.Text.Clear(), now);
            }
            pending[id] = draft;
        }
    }

    // A message line holds the text so far, so what's waiting can go.
    private void Append(string id, JsonObject line, bool endsDraft)
    {
        lock (writing) {
            if (endsDraft)
                pending.Remove(id);
            Append(id, line);
        }
    }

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
            string title = messages.FirstOrDefault(e => e.Message.Role == ChatRole.User && !e.Event)?.Shown ?? "";
            sessions.Add(new SessionInfo(id, title.ReplaceLineEndings(" ").Trim(), File.GetLastWriteTime(PathOf(id)), messages.Count));
        }
        return sessions.OrderByDescending(s => s.Updated).ThenByDescending(s => s.Id, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<SessionEntry> Load(string id)
    {
        var entries = new List<SessionEntry>();
        var draft = new List<SessionEntry>();
        var draftText = new StringBuilder();
        foreach (JsonObject line in Lines(id)) {
            if (line["draft"] is JsonObject drafted) {
                if (FromJson(drafted) is { } entry) {
                    draft.Add(entry);
                    draftText.Clear();
                }
            }
            else if (line["draftText"]?.GetValueKind() == JsonValueKind.String)
                draftText.Append(line["draftText"]!.GetValue<string>());
            else if (line["dropped"] != null) {
                draft.Clear();
                draftText.Clear();
            }
            else if (line["rewind"] is JsonValue rewind && rewind.TryGetValue(out int keep)) {
                draft.Clear();
                draftText.Clear();
                if (keep >= 0 && keep < entries.Count)
                    entries.RemoveRange(keep, entries.Count - keep);
            }
            else if (line["compact"]?.GetValueKind() == JsonValueKind.String) {
                draft.Clear();
                draftText.Clear();
                entries.Add(SessionEntry.Compact(line["compact"]!.GetValue<string>(),
                    line["recent"]?.GetValueKind() == JsonValueKind.String ? line["recent"]!.GetValue<string>() : null));
            }
            else if (FromJson(line) is { } message) {
                draft.Clear();
                draftText.Clear();
                entries.Add(message);
            }
        }
        if (draft.Count > 0)
            entries.AddRange(CutTurn(draft, draftText.ToString()));
        return entries;
    }

    // A turn the app closed in the middle of, made whole: what it had said, its tool calls answered,
    // and a note that it was cut off.
    private static List<SessionEntry> CutTurn(List<SessionEntry> turn, string text)
    {
        if (text.Length > 0)
            turn.Add(new SessionEntry(new ChatMessage(ChatRole.Assistant, text)));
        int ask = turn.FindLastIndex(e => e.Message.ToolCalls != null);
        if (ask >= 0) {
            var answered = turn.Skip(ask + 1).Select(e => e.Message.ToolCallId).ToHashSet();
            foreach (ToolCall call in turn[ask].Message.ToolCalls!)
                if (!answered.Contains(call.Id))
                    turn.Add(new SessionEntry(new ChatMessage(ChatRole.Tool, NotRun, ToolCallId: call.Id), Result: new ToolResult(NotRun, "not run", false)));
        }
        if (turn[^1].Message is { Role: ChatRole.Assistant, ToolCalls: null } last)
            turn[^1] = turn[^1] with { Message = last with { Content = (last.Content.TrimEnd() + "\n\n" + CutOff).TrimStart() } };
        else
            turn.Add(new SessionEntry(new ChatMessage(ChatRole.Assistant, CutOff)));
        return turn;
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
        if (entry.Typed != null)
            json["typed"] = entry.Typed;
        if (entry.Result is { } result) {
            json["summary"] = result.Summary;
            json["ok"] = result.Ok;
        }
        if (entry.Event)
            json["event"] = true;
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
            return new SessionEntry(message, json["thinking"]?.GetValue<string>(), json["thoughtSeconds"]?.GetValue<int>() ?? 0, result, run,
                json["typed"]?.GetValue<string>(), json["event"]?.GetValue<bool>() ?? false);
        }
        // A value of the wrong kind.
        catch (Exception e) when (e is InvalidOperationException or FormatException) {
            return null;
        }
    }
}
