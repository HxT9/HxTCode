using System.Text.Json.Serialization;

namespace HxTCode.Tools;

// How much the tools may do without asking. Normal asks as always; the Allow modes let some kinds
// through on their own; Auto lets a model judge each request (experimental).
[JsonConverter(typeof(JsonStringEnumConverter<PermissionMode>))]
public enum PermissionMode { Normal, AllowReads, AllowReadWrite, AllowAll, Auto }

public static class PermissionModes
{
    // In the order of the enum, as /settings and the status line show them.
    public static readonly string[] Names = ["Normal", "Allow reads", "Allow read/write", "Allow all", "Auto (experimental)"];

    // For --mode, in the same order.
    private static readonly string[] Short = ["normal", "reads", "readwrite", "all", "auto"];

    public static string Name(PermissionMode mode) => Names[(int)mode];

    // Shift+Tab: the next mode, back to Normal after the last.
    public static PermissionMode Next(PermissionMode mode) => (PermissionMode)(((int)mode + 1) % Names.Length);

    // "readwrite", "read-write", "Allow read/write"... Null when it's none of them.
    public static PermissionMode? Parse(string text)
    {
        string key = new string(text.Where(char.IsLetter).ToArray()).ToLowerInvariant();
        if (key.StartsWith("allow", StringComparison.Ordinal) && key.Length > 5)
            key = key[5..];
        int index = Array.IndexOf(Short, key);
        return index >= 0 ? (PermissionMode)index : key == "autoexperimental" ? PermissionMode.Auto : null;
    }

    public static string Help => string.Join(", ", Short);
}

// What a tool wants to do: look at something outside the project, change a file, run a command,
// use an MCP server's tool.
public enum PermissionKind { Read, Write, Command, Mcp }

// One thing that needs the user's OK. Details say what exactly (the folder, the path and diff, the
// command line...), for the user and for the judge.
public sealed record PermissionRequest(PermissionKind Kind, string Tool, string Details);

// Auto mode's judge: a model that reads the request and the recent conversation. Null means it
// couldn't tell (no answer, unreadable answer): then the user is asked.
public interface IPermissionJudge
{
    Task<JudgeVerdict?> JudgeAsync(PermissionRequest request, CancellationToken cancel);
}

public sealed record JudgeVerdict(bool Allow, string Reason);

// The mode in force, and what it says about a request: allowed on its own, or ask the user.
// Grants the user gave this session ("allow this folder") are kept by the ToolBox and checked first.
public sealed class PermissionPolicy
{
    // Changed by Shift+Tab while tools may be running.
    private volatile PermissionMode mode;
    public PermissionMode Mode { get => mode; set => mode = value; }

    public IPermissionJudge? Judge { get; set; }

    // The settings, read each time (a change in /settings counts): when commands run in a sandbox, and
    // what it lets in. Null: never.
    public Func<PermissionOptions>? Settings { get; set; }

    // Whether the Allow modes let this kind through without asking.
    public static bool Allows(PermissionMode mode, PermissionKind kind) => mode switch {
        PermissionMode.AllowReads => kind == PermissionKind.Read,
        PermissionMode.AllowReadWrite => kind is PermissionKind.Read or PermissionKind.Write,
        PermissionMode.AllowAll => true,
        _ => false,
    };

    // A few words for the tool card when the request is allowed without asking; null when the user
    // must be asked. In Auto, a judge that says no, isn't sure or fails leaves it to the user.
    public async Task<string?> AutoAllowAsync(PermissionRequest request, CancellationToken cancel)
    {
        PermissionMode now = Mode;
        if (Allows(now, request.Kind))
            return "auto-allowed";
        if (now != PermissionMode.Auto || Judge == null)
            return null;
        JudgeVerdict? verdict;
        try {
            verdict = await Judge.JudgeAsync(request, cancel);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancel.IsCancellationRequested) {
            // TODO(auto): log why the judge failed somewhere the user can look.
            verdict = null;
        }
        return verdict is { Allow: true } ? "auto-allowed by the judge: " + Short(verdict.Reason) : null;
    }

    private static string Short(string reason)
    {
        reason = reason.ReplaceLineEndings(" ").Trim();
        return reason.Length <= 60 ? reason : reason[..57] + "...";
    }
}
