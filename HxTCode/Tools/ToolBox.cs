using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

public interface ITool
{
    ToolSpec Spec { get; }

    // A few words for the screen: "Read src/App.cs".
    string Title(JsonObject arguments);

    ToolResult Run(JsonObject arguments, CancellationToken cancel);
}

// What the user says to a tool looking outside the workspace.
public enum Approval { Deny, Once, Folder }

// The tools the model may use, and the one place that runs them. A tool that fails answers with
// the error as text, so the model can read it and try again.
public sealed class ToolBox(IEnumerable<ITool> tools, Workspace? workspace = null)
{
    // Asks before looking twice at the same call, then gives up.
    private const int MaxAsks = 3;

    private readonly Dictionary<string, ITool> byName = tools.ToDictionary(t => t.Spec.Name);

    public IReadOnlyList<ToolSpec> Specs => byName.Values.Select(t => t.Spec).ToList();

    // Asks the user whether a tool may look into a folder outside the workspace. Without it, it may not.
    // Folder allows it until the app closes.
    public Func<string, CancellationToken, Task<Approval>>? Ask { get; set; }

    // Looking only: read files, find them by name, search inside them.
    public static ToolBox ReadOnly(Workspace workspace) =>
        new([new ReadFileTool(workspace), new GlobTool(workspace), new GrepTool(workspace)], workspace);

    public string Title(ToolCall call)
    {
        if (!byName.TryGetValue(call.Name, out ITool? tool))
            return call.Name;
        return Arguments(call) is { } arguments ? tool.Title(arguments) : tool.Spec.Name;
    }

    public async Task<ToolResult> RunAsync(ToolCall call, CancellationToken cancel = default)
    {
        if (!byName.TryGetValue(call.Name, out ITool? tool))
            return Failed($"There is no tool named {call.Name}. Tools: {string.Join(", ", byName.Keys)}.");
        if (Arguments(call) is not { } arguments)
            return Failed($"The arguments are not a JSON object: {call.Arguments}");
        // Folders allowed for this call only.
        var once = new List<string>();
        try {
            for (int asks = 0; ; ++asks) {
                try {
                    return await Task.Run(() => tool.Run(arguments, cancel), cancel);
                }
                catch (OutsideException e) when (Ask != null && workspace != null && asks < MaxAsks) {
                    Approval answer = await Ask(e.Folder, cancel);
                    if (answer == Approval.Deny)
                        return Failed($"The user did not allow reading {e.Folder}.");
                    workspace.Allow(e.Folder);
                    if (answer == Approval.Once)
                        once.Add(e.Folder);
                }
                catch (Exception e) when (e is ToolException or IOException or UnauthorizedAccessException or ArgumentException) {
                    return Failed(e.Message);
                }
            }
        }
        finally {
            foreach (string folder in once)
                workspace!.Forget(folder);
        }
    }

    private static ToolResult Failed(string message) => new("Error: " + message, message, false);

    private static JsonObject? Arguments(ToolCall call)
    {
        try {
            return JsonNode.Parse(call.Arguments) as JsonObject;
        }
        catch (JsonException) {
            return null;
        }
    }

    // Small helpers for reading arguments.
    internal static string? Text(JsonObject arguments, string name) =>
        arguments[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    internal static string Required(JsonObject arguments, string name) =>
        Text(arguments, name) is { Length: > 0 } text ? text : throw new ToolException($"\"{name}\" is required.");

    internal static int? Number(JsonObject arguments, string name)
    {
        if (arguments[name] is not JsonValue value)
            return null;
        if (value.TryGetValue(out int number))
            return number;
        if (value.TryGetValue(out double real))
            return (int)real;
        // Small models often quote numbers.
        return value.TryGetValue(out string? text) && int.TryParse(text, out number) ? number : null;
    }

    internal static bool Flag(JsonObject arguments, string name) =>
        arguments[name] is JsonValue value && (value.TryGetValue(out bool flag) ? flag
            : value.TryGetValue(out string? text) && bool.TryParse(text, out flag) && flag);

    internal static JsonObject Schema(string[] required, params (string Name, string Type, string Description)[] properties)
    {
        var props = new JsonObject();
        foreach (var (name, type, description) in properties)
            props[name] = new JsonObject { ["type"] = type, ["description"] = description };
        return new JsonObject {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
        };
    }
}
