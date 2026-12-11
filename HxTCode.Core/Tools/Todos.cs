using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

public enum TodoStatus { Pending, InProgress, Completed }

public sealed record TodoItem(string Content, TodoStatus Status);

// The model's plan for a task with several steps: the whole list, written again each time.
public static class TodoList
{
    public const string ToolName = "todo_write";

    // What the model writes for each status.
    private static readonly (string Name, TodoStatus Status)[] Statuses =
        [("pending", TodoStatus.Pending), ("in_progress", TodoStatus.InProgress), ("completed", TodoStatus.Completed)];

    // Text-only boxes, one column wide: ☑ shows as a big blue emoji in some terminals.
    public static string Mark(TodoStatus status) => status switch {
        TodoStatus.InProgress => "▣",
        TodoStatus.Completed => "☒",
        _ => "☐",
    };

    // "3/5 done"
    public static string Summary(IReadOnlyList<TodoItem> items) =>
        items.Count == 0 ? "cleared" : $"{items.Count(i => i.Status == TodoStatus.Completed)}/{items.Count} done";

    public static bool AllDone(IReadOnlyList<TodoItem> items) => items.All(i => i.Status == TodoStatus.Completed);

    // One line per item: "☐ write the tests".
    public static string Text(IReadOnlyList<TodoItem> items) =>
        string.Join('\n', items.Select(i => $"{Mark(i.Status)} {i.Content}"));

    // The items to show in `rows` rows: done ones go first when there are too many, then the end is
    // cut; `more` counts the items left out.
    public static (IReadOnlyList<TodoItem> Shown, int More) Window(IReadOnlyList<TodoItem> items, int rows)
    {
        if (items.Count <= rows)
            return (items, 0);
        var shown = items.ToList();
        // One row goes to "… n more".
        int room = Math.Max(1, rows - 1);
        for (int i = 0; i < shown.Count && shown.Count > room;)
            if (shown[i].Status == TodoStatus.Completed)
                shown.RemoveAt(i);
            else
                ++i;
        if (shown.Count > room)
            shown.RemoveRange(room, shown.Count - room);
        return (shown, items.Count - shown.Count);
    }

    // The list in the tool's arguments, or a ToolException that tells the model what's wrong.
    public static IReadOnlyList<TodoItem> Parse(JsonObject arguments)
    {
        JsonNode? node = arguments["todos"];
        // Small models sometimes send the array as a string.
        if (node is JsonValue value && value.TryGetValue(out string? text)) {
            try {
                node = JsonNode.Parse(text);
            }
            catch (JsonException) {
                throw new ToolException("\"todos\" must be an array of {content, status} objects; the string given is not JSON.");
            }
        }
        if (node is not JsonArray array)
            throw new ToolException("\"todos\" is required: an array of {content, status} objects (an empty array clears the list).");

        var items = new List<TodoItem>();
        for (int i = 0; i < array.Count; ++i) {
            if (array[i] is not JsonObject item)
                throw new ToolException($"todos[{i}] must be an object with content and status.");
            string content = (ToolBox.Text(item, "content") ?? "").Trim();
            if (content.Length == 0)
                throw new ToolException($"todos[{i}].content is required: a short description of the step.");
            string? status = ToolBox.Text(item, "status");
            items.Add(new TodoItem(content.ReplaceLineEndings(" "), Status(status, i)));
        }
        var working = items.Where(i => i.Status == TodoStatus.InProgress).ToList();
        if (working.Count > 1)
            throw new ToolException($"Only one item may be in_progress at a time, but {working.Count} are: " +
                string.Join(", ", working.Select(w => $"\"{w.Content}\"")) + ". Mark the others pending or completed and write the list again.");
        return items;
    }

    private static TodoStatus Status(string? status, int index)
    {
        // "In-Progress", "in progress" count too.
        string name = (status ?? "").Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        foreach (var (known, value) in Statuses)
            if (name == known)
                return value;
        throw new ToolException($"todos[{index}].status must be pending, in_progress or completed" +
            (status == null ? "." : $", not \"{status}\"."));
    }

    // The list as the session left it: the last todo_write that worked. Empty when there's none.
    public static IReadOnlyList<TodoItem> Last(IReadOnlyList<SessionEntry> entries)
    {
        for (int i = entries.Count - 1; i >= 0; --i) {
            ChatMessage m = entries[i].Message;
            if (m.Role != ChatRole.Tool || m.ToolCallId == null || !(entries[i].Result?.Ok ?? !m.Content.StartsWith("Error:")))
                continue;
            ToolCall? call = entries.Take(i).Reverse().SelectMany(e => e.Message.ToolCalls ?? [])
                .FirstOrDefault(c => c.Id == m.ToolCallId);
            if (call?.Name != ToolName)
                continue;
            try {
                if (JsonNode.Parse(call.Arguments) is JsonObject arguments)
                    return Parse(arguments);
            }
            catch (Exception e) when (e is JsonException or ToolException) { }
        }
        return [];
    }
}

// Replaces the todo list. Items holds the latest one; Changed fires (on the tool's thread) when it does.
public sealed class TodoWriteTool : IReadOnlyTool
{
    public ToolSpec Spec { get; } = new(TodoList.ToolName,
        "Keep a todo list for a task with several steps; the user sees it. Send the whole list every time " +
        "(it replaces the old one). Each item has content (a short step) and status: pending, in_progress or " +
        "completed. Only one item may be in_progress: the one you are working on now. Mark an item completed " +
        "as soon as it's done, and the next one in_progress. Skip it for simple questions.",
        new JsonObject {
            ["type"] = "object",
            ["properties"] = new JsonObject {
                ["todos"] = new JsonObject {
                    ["type"] = "array",
                    ["description"] = "The whole list, in order.",
                    ["items"] = new JsonObject {
                        ["type"] = "object",
                        ["properties"] = new JsonObject {
                            ["content"] = new JsonObject { ["type"] = "string", ["description"] = "The step, in a few words." },
                            ["status"] = new JsonObject {
                                ["type"] = "string",
                                ["enum"] = new JsonArray("pending", "in_progress", "completed"),
                            },
                        },
                        ["required"] = new JsonArray("content", "status"),
                    },
                },
            },
            ["required"] = new JsonArray("todos"),
        });

    private volatile IReadOnlyList<TodoItem> items = [];

    public IReadOnlyList<TodoItem> Items {
        get => items;
        set {
            items = value;
            Changed?.Invoke(value);
        }
    }

    public event Action<IReadOnlyList<TodoItem>>? Changed;

    public string Title(JsonObject arguments) => "Update todos";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        IReadOnlyList<TodoItem> list = TodoList.Parse(arguments);
        Items = list;
        string summary = TodoList.Summary(list);
        var text = new StringBuilder(list.Count == 0 ? "The todo list is empty now." : $"Todo list saved ({summary}):\n");
        text.Append(TodoList.Text(list));
        if (list.Count > 0 && !TodoList.AllDone(list) && list.All(i => i.Status != TodoStatus.InProgress))
            text.Append("\nNo item is in_progress: mark the one you work on next.");
        return new ToolResult(text.ToString(), summary, true);
    }
}
