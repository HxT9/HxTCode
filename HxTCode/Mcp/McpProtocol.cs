using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Mcp;

public class McpException(string message) : Exception(message);

// A tool as the server lists it.
public sealed record McpToolInfo(string Name, string Description, JsonObject InputSchema);

// The JSON-RPC messages of MCP, and reading what comes back.
public static class McpProtocol
{
    public const string Version = "2025-06-18";

    public static JsonObject Request(long id, string method, JsonObject? parameters = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters != null)
            message["params"] = parameters;
        return message;
    }

    public static JsonObject Notification(string method, JsonObject? parameters = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters != null)
            message["params"] = parameters;
        return message;
    }

    public static JsonObject Initialize() => new() {
        ["protocolVersion"] = Version,
        ["capabilities"] = new JsonObject(),
        ["clientInfo"] = new JsonObject { ["name"] = "HxTCode", ["version"] = "1.0" },
    };

    // The id of a response (numbers, or numbers in a string), or null for anything else.
    public static long? ResponseId(JsonObject message)
    {
        if (message["method"] != null || message["id"] is not JsonValue id)
            return null;
        if (id.TryGetValue(out long number))
            return number;
        return id.TryGetValue(out string? text) && long.TryParse(text, out number) ? number : null;
    }

    // "mcp__server__tool", with anything but letters, digits, _ and - made _ (OpenAI's rule for names).
    public static string ToolName(string server, string tool) => $"mcp__{Clean(server)}__{Clean(tool)}";

    private static string Clean(string name)
    {
        var clean = new StringBuilder(name.Length);
        foreach (char c in name)
            clean.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_');
        return clean.ToString();
    }

    // tools/list's answer: its tools, and the cursor of the next page (null on the last).
    public static (List<McpToolInfo> Tools, string? Next) Tools(JsonNode? result)
    {
        var tools = new List<McpToolInfo>();
        if (result?["tools"] is JsonArray list)
            foreach (JsonNode? item in list) {
                if (item?["name"]?.GetValueKind() != JsonValueKind.String)
                    continue;
                JsonObject schema = item["inputSchema"] is JsonObject s ? (JsonObject)s.DeepClone()
                    : new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                string description = item["description"]?.GetValueKind() == JsonValueKind.String ? item["description"]!.GetValue<string>() : "";
                tools.Add(new McpToolInfo(item["name"]!.GetValue<string>(), description, schema));
            }
        string? next = result?["nextCursor"] is JsonValue cursor && cursor.TryGetValue(out string? c) && c.Length > 0 ? c : null;
        return (tools, next);
    }

    // tools/call's answer for the model: the text pieces joined, other content said in a few words.
    // isError makes it a failed tool.
    public static ToolResult Result(JsonNode? result)
    {
        var parts = new List<string>();
        if (result?["content"] is JsonArray content)
            foreach (JsonNode? item in content)
                if (item is JsonObject piece)
                    parts.Add(Describe(piece));
        if (parts.Count == 0 && result?["structuredContent"] is { } structured)
            parts.Add(structured.ToJsonString());
        string text = parts.Count == 0 ? "(no output)" : string.Join("\n", parts);
        bool failed = result?["isError"] is JsonValue error && error.TryGetValue(out bool isError) && isError;
        if (failed)
            return new ToolResult("Error: " + text, Shorten(FirstLine(text), 60), false);
        int lines = text.TrimEnd('\n').Split('\n').Length;
        return new ToolResult(text, ReadFileTool.Plural(lines, "line"), true);
    }

    private static string Describe(JsonObject piece)
    {
        string type = Field(piece, "type") ?? "?";
        switch (type) {
        case "text":
            return Field(piece, "text") ?? "";
        case "image" or "audio":
            int bytes = (Field(piece, "data")?.Length ?? 0) * 3 / 4;
            return $"[{type} {Field(piece, "mimeType") ?? ""}, {Size(bytes)}: not shown]";
        case "resource":
            JsonObject? resource = piece["resource"] as JsonObject;
            return (resource == null ? null : Field(resource, "text"))
                ?? $"[resource {(resource == null ? "" : Field(resource, "uri"))}: not shown]";
        case "resource_link":
            return $"[link {Field(piece, "name") ?? ""} {Field(piece, "uri") ?? ""}]";
        default:
            return $"[{type} content: not shown]";
        }
    }

    private static string? Field(JsonObject json, string name) =>
        json[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string Size(int bytes) => bytes < 1024 ? $"{bytes} bytes" : $"{bytes / 1024} KB";

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

    internal static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    // A JSON-RPC error's message (with its code), for the screen and the model.
    public static string ErrorText(JsonNode? error) =>
        error?["message"] is JsonValue m && m.TryGetValue(out string? message)
            ? $"{message} ({error["code"]?.ToJsonString() ?? "?"})"
            : error?.ToJsonString() ?? "unknown error";
}
