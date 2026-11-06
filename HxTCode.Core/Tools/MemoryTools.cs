using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

// Saves a memory for later sessions. Not asked about: the card shows what was saved.
public sealed class RememberTool(MemoryStore memories) : ITool
{
    public ToolSpec Spec { get; } = new("remember",
        "Save something to remember in later sessions of this project, or update a memory with the same name. " +
        "Its index line (name, type, description) is in every future system prompt; the content is read with read_file when needed.",
        ToolBox.Schema(["name", "description", "type", "content"],
            ("name", "string", "Short name, e.g. \"test command\". The same name updates that memory."),
            ("description", "string", "One line saying what it is about, so it can be found from the index."),
            ("type", "string", "user (who the user is, their preferences), feedback (a correction or a way they want you to work), " +
                "project (facts about the project not in the code), or reference (where to find things)."),
            ("content", "string", "What to remember, in markdown. For feedback, say why too.")));

    public string Title(JsonObject arguments) => "Remember " + (ToolBox.Text(arguments, "name") ?? "?");

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        string name = ToolBox.Required(arguments, "name");
        string description = ToolBox.Required(arguments, "description");
        string type = ToolBox.Required(arguments, "type");
        string content = ToolBox.Required(arguments, "content");
        bool updated = memories.Save(name, description, type, content);
        Memory saved = memories.Find(name)!;
        return new ToolResult($"{(updated ? "Updated" : "Saved")} memory \"{saved.Name}\" ({saved.Type}): {saved.Description}\n{saved.Content}\n",
            updated ? "updated" : "saved", true);
    }
}

// Removes a memory and its index line.
public sealed class ForgetTool(MemoryStore memories) : ITool
{
    public ToolSpec Spec { get; } = new("forget",
        "Delete a memory that is wrong or no longer useful.",
        ToolBox.Schema(["name"], ("name", "string", "The memory's name, as in the index.")));

    public string Title(JsonObject arguments) => "Forget " + (ToolBox.Text(arguments, "name") ?? "?");

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        string name = ToolBox.Required(arguments, "name");
        if (!memories.Forget(name))
            throw new ToolException($"There is no memory named \"{name}\".");
        return new ToolResult($"Forgot memory \"{name}\".", "forgotten", true);
    }
}
