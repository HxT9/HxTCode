using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

// Plan mode: the model only looks around, then shows the user a plan before it changes anything.
public static class PlanMode
{
    public const string Prompt =
        "Plan mode is on: the user wants a plan before any change. Only look around now: read the code with " +
        "read_file, glob and grep (and the web, if you need it); you cannot change files or run commands. When you know enough, call exit_plan_mode with your " +
        "plan in markdown: the steps, the files to change and how, and how to check it works. The user then " +
        "approves it (and you go on with all tools) or asks for changes. Don't say the work is done before that.";

    // The system prompt for the mode the toolbox is in.
    public static string? SystemPrompt(string? basePrompt, bool planning) =>
        !planning ? basePrompt : string.IsNullOrEmpty(basePrompt) ? Prompt : basePrompt + "\n\n" + Prompt;
}

// The model shows its plan; the toolbox asks the user (see ToolBox.ApprovePlan).
public sealed class ExitPlanModeTool : ITool
{
    public ToolSpec Spec { get; } = new("exit_plan_mode",
        "Show the user your plan and ask to start. Use it in plan mode once you have looked around enough. " +
        "If they say yes, plan mode ends and you can change files; if not, wait for what they say.",
        ToolBox.Schema(["plan"], ("plan", "string", "The plan, in markdown: the steps, the files to change, how to check it.")));

    public string Title(JsonObject arguments) => "Plan";

    // The toolbox runs it (it needs to ask the user).
    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("exit_plan_mode runs through the toolbox.");
}
