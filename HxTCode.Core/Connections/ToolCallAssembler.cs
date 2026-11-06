using System.Text;
using System.Text.Json.Nodes;

namespace HxTCode.Connections;

// Puts streamed tool calls back together. The first piece of a call brings its index, id and name;
// later pieces with the same index bring more of the arguments. Some servers send a whole call in
// one piece, some leave out the index or the id.
internal sealed class ToolCallAssembler
{
    private sealed class Pending
    {
        public string Id = "";
        public string Name = "";
        public readonly StringBuilder Arguments = new();
    }

    private readonly SortedDictionary<int, Pending> calls = [];

    public bool Any => calls.Count > 0;

    public void Feed(JsonArray pieces)
    {
        foreach (JsonNode? piece in pieces) {
            if (piece == null)
                continue;
            // No index: a whole call on its own.
            int index = piece["index"] is JsonValue value && value.TryGetValue(out int i) ? i
                : calls.Count == 0 ? 0 : calls.Keys.Max() + 1;
            if (!calls.TryGetValue(index, out Pending? call))
                calls[index] = call = new Pending();
            if (Text(piece["id"]) is { Length: > 0 } id)
                call.Id = id;
            JsonNode? function = piece["function"];
            if (Text(function?["name"]) is { Length: > 0 } name)
                call.Name = name;
            JsonNode? arguments = function?["arguments"];
            // Most servers stream a string; a few send the arguments as a JSON object.
            if (arguments is JsonValue raw && raw.TryGetValue(out string? text))
                call.Arguments.Append(text);
            else if (arguments is JsonObject obj)
                call.Arguments.Append(obj.ToJsonString());
        }
    }

    // The finished calls, in index order. Calls without a name are dropped; calls without an id get one.
    public List<ToolCall> Build()
    {
        var done = new List<ToolCall>();
        foreach ((int index, Pending call) in calls) {
            if (call.Name.Length == 0)
                continue;
            string arguments = call.Arguments.ToString().Trim();
            done.Add(new ToolCall(call.Id.Length > 0 ? call.Id : $"call_{index}", call.Name, arguments.Length > 0 ? arguments : "{}"));
        }
        return done;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
