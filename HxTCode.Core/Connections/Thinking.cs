using System.Text.Json.Serialization;

namespace HxTCode.Connections;

// How hard the model thinks (/thinking). Default sends nothing: the server decides.
[JsonConverter(typeof(JsonStringEnumConverter<ThinkingLevel>))]
public enum ThinkingLevel { Default, Off, Low, Medium, High }

// How an OpenAI-compatible server is told the level (/settings): not at all, as "reasoning_effort"
// (OpenAI, vLLM...), or as a token budget, "thinking_budget_tokens" (llama.cpp).
[JsonConverter(typeof(JsonStringEnumConverter<ThinkingFormat>))]
public enum ThinkingFormat { None, Effort, Budget }

// /thinking's choices for the chosen model and the one in use. No names: it can't think; Why says so.
// Efforts: the engine's levels, one per name after "Default"; null for the usual ThinkingLevel names.
public sealed record ThinkingMenu(IReadOnlyList<string> Names, int Current, string Why = "", IReadOnlyList<string>? Efforts = null);

public static class Thinking
{
    // In this order in /thinking.
    public static readonly string[] Names = ["Default (the server decides)", "Off", "Low", "Medium", "High"];

    // In /settings' "Thinking format" choice, in ThinkingFormat's order.
    public static readonly string[] FormatNames = [
        "None: /thinking does nothing",
        "reasoning_effort (OpenAI, vLLM, LM Studio...)",
        "thinking_budget_tokens (llama.cpp)",
    ];

    public static string Effort(ThinkingLevel level) => level switch {
        ThinkingLevel.Off => "none",
        ThinkingLevel.Low => "low",
        ThinkingLevel.Medium => "medium",
        _ => "high",
    };

    // The most tokens the model may think for.
    public static int Budget(ThinkingLevel level) => level switch {
        ThinkingLevel.Off => 0,
        ThinkingLevel.Low => 1024,
        ThinkingLevel.Medium => 4096,
        _ => 16384,
    };

    // For the status bar: "" when the server decides.
    public static string Label(ThinkingLevel level) =>
        level == ThinkingLevel.Default ? "" : "think " + level.ToString().ToLowerInvariant();
}
