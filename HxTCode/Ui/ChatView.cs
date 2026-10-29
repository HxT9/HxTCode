using HxTCode.Connections;
using HxTCode.Native;
using HxTCode.Tools;

namespace HxTCode.Ui;

// The default view: messages on top, a borderless "> " prompt at the bottom.
internal sealed class ChatView
{
    private const int UserColor = 0x87D787;
    private const int AgentColor = 0x5FAFFF;
    private const int ErrorColor = 0xFF5F5F;

    private readonly Tui tui;
    private readonly ChatSession session;
    private readonly List<long> items = [];
    private readonly InputHistory history = new();
    private CancellationTokenSource? streaming;

    public long Log { get; }
    public long Spinner { get; }
    public long PromptRow { get; }
    public long Prompt { get; }
    // What was sent, newest at the bottom: Esc on an empty prompt opens it.
    public long HistoryList { get; }
    public bool HistoryOpen { get; private set; }

    public bool Streaming => streaming != null;

    public ChatView(Tui tui, long parent, Workspace workspace)
    {
        this.tui = tui;
        session = new ChatSession(ToolBox.ReadOnly(workspace), SystemPrompt(workspace));

        Log = tui.ScrollView(parent);
        tui.SetSize(Log, 0, 1);
        tui.SetGap(Log, 1);
        tui.SetFocusable(Log, false);

        Spinner = tui.Spinner(parent);
        tui.SetSize(Spinner, 1);
        tui.SetText(Spinner, "Processing... (Esc to stop)");
        tui.SetVisible(Spinner, false);

        // Pops up right above the prompt.
        long commands = tui.Completer(parent, '/', atStart: true);
        tui.CompleterSubmits(commands, true);
        foreach (var command in Commands.All)
            tui.CompleterAdd(commands, command.Name, command.Description);

        HistoryList = tui.List(parent);
        tui.SetBorder(HistoryList, true);
        tui.SetTitle(HistoryList, "History · Enter: pick · Esc: close");
        tui.SetVisible(HistoryList, false);

        PromptRow = tui.Panel(parent, row: true);
        tui.SetSize(PromptRow, NativeMethods.SizeFit);
        long mark = tui.TextView(PromptRow);
        tui.SetSize(mark, 2);
        tui.SetFocusable(mark, false);
        tui.AppendStyled(mark, ">", AgentColor, attrs: 1);
        Prompt = tui.TextArea(PromptRow);
        tui.SetSize(Prompt, 0, 1);
        tui.CompleterAttach(commands, Prompt);

        Welcome();
    }

    public void Show(bool visible)
    {
        CloseHistory();
        tui.SetVisible(Log, visible);
        tui.SetVisible(PromptRow, visible);
        tui.SetVisible(Spinner, visible && Streaming);
        if (visible)
            tui.Focus(Prompt);
    }

    public void Send(IConnection connection, string prompt)
    {
        if (Streaming) {
            tui.Toast("Still answering. Esc stops it.");
            return;
        }

        Add(tui.Message(Log, "you", UserColor), prompt);
        long message = Add(tui.Message(Log, ModelName(connection), AgentColor), "");
        var reply = new ReplyStream(new TuiReplyView(tui, message));
        tui.SetVisible(Spinner, true);

        var cancel = new CancellationTokenSource();
        streaming = cancel;
        _ = Task.Run(async () => {
            string? error = null;
            try {
                await foreach (ChatChunk chunk in session.SendAsync(connection, prompt, cancel.Token))
                    tui.Post(() => reply.Add(chunk));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
                tui.Post(() => reply.Note("\n(stopped)", ErrorColor, Dim));
            }
            catch (Exception e) {
                error = e is ConnectionException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            }
            tui.Post(() => {
                if (error != null)
                    reply.Note("\n" + error, ErrorColor, 0);
                reply.Finish();
                tui.SetVisible(Spinner, false);
                streaming = null;
                cancel.Dispose();
            });
        });
    }

    private const int Italic = 1 << 3;
    private const int Dim = 1 << 4;
    private const int ThinkingColor = 0x808080;

    // The pieces of one answer, inside its message: folded thinking boxes and markdown text.
    // Lives on the UI thread: every call comes through a post.
    private sealed class TuiReplyView(Tui tui, long message) : IReplyView
    {
        private long thinking;
        private long thoughts;
        private long text;

        public void BeginThought()
        {
            // All gray: thinking is background, the answer stands out.
            thinking = tui.Expander(message, "Thinking...");
            tui.SetColors(thinking, ThinkingColor, Colors.Default);
            tui.ExpanderMarkColor(thinking, ThinkingColor);
            // Blocks open with a click on the arrow; the focus stays in the prompt.
            tui.SetFocusable(thinking, false);
            thoughts = tui.TextView(thinking);
            tui.SetFocusable(thoughts, false);
        }

        public void AppendThought(string piece) => tui.AppendStyled(thoughts, piece, ThinkingColor, Italic);

        public void EndThought(TimeSpan took) =>
            tui.SetTitle(thinking, $"Thought for {Math.Max(1, (int)Math.Round(took.TotalSeconds))}s");

        public void BeginText()
        {
            text = tui.TextView(message);
            tui.SetMarkdown(text, true);
            tui.SetFocusable(text, false);
        }

        public void AppendText(string piece) => tui.AppendText(text, piece);

        public void AppendNote(string note, int color, int attrs) => tui.AppendStyled(text, note, color, attrs);

        // Folded cards: the title says what ran and how it went, the inside shows the start of the output.
        private readonly Dictionary<string, (long Card, string Title)> tools = [];

        public void BeginTool(ToolCall call, string title)
        {
            long card = tui.Expander(message, "… " + title);
            tui.ExpanderMarkColor(card, UserColor);
            tui.SetFocusable(card, false);
            tools[call.Id] = (card, title);
        }

        public void EndTool(ToolCall call, ToolResult result)
        {
            if (!tools.Remove(call.Id, out var tool))
                return;
            tui.SetTitle(tool.Card, $"{(result.Ok ? "✓" : "✗")} {tool.Title} · {result.Summary}");
            long output = tui.TextView(tool.Card);
            tui.SetFocusable(output, false);
            tui.AppendStyled(output, Preview(result.Text), result.Ok ? ThinkingColor : ErrorColor);
        }

        private static string Preview(string text)
        {
            string[] lines = text.TrimEnd('\n').Split('\n');
            if (lines.Length <= PreviewLines)
                return string.Join('\n', lines);
            return string.Join('\n', lines.Take(PreviewLines)) + $"\n… {lines.Length - PreviewLines} more lines";
        }
    }

    private const int PreviewLines = 20;

    private static string SystemPrompt(Workspace workspace) =>
        "You are HxTCode, a coding assistant in a terminal. The user's project is in " + workspace.Root + ". " +
        "You can look at it with the tools read_file, glob and grep; paths are relative to that folder. " +
        "Look before you answer questions about the code, and say which files you looked at. " +
        "You can only read: you cannot change files or run commands.";

    public void Stop() => streaming?.Cancel();

    public string PromptText => tui.GetText(Prompt);

    public void SetPrompt(string text) => tui.SetText(Prompt, text);

    // Everything sent from the prompt, commands too.
    public void Remember(string text) => history.Add(text);

    // Up/Down at the prompt's first/last line.
    public void HistoryOlder()
    {
        if (history.Older(PromptText) is { } text)
            SetPrompt(text);
    }

    public void HistoryNewer()
    {
        if (history.Newer() is { } text)
            SetPrompt(text);
    }

    private const int HistoryRows = 10;

    public void OpenHistory()
    {
        if (history.Entries.Count == 0) {
            tui.Toast("No history yet");
            return;
        }
        tui.ListClear(HistoryList);
        foreach (string entry in history.Entries)
            tui.ListAdd(HistoryList, entry.ReplaceLineEndings(" ⏎ "));
        tui.ListSelect(HistoryList, history.Entries.Count - 1);
        tui.SetSize(HistoryList, Math.Min(history.Entries.Count, HistoryRows) + 2);
        tui.SetVisible(HistoryList, true);
        tui.Focus(HistoryList);
        HistoryOpen = true;
    }

    // Puts the entry in the prompt; -1 just closes.
    public void PickHistory(int index)
    {
        if (index >= 0 && index < history.Entries.Count)
            SetPrompt(history.Entries[index]);
        history.Reset();
        CloseHistory();
    }

    private void CloseHistory()
    {
        if (!HistoryOpen)
            return;
        HistoryOpen = false;
        tui.SetVisible(HistoryList, false);
        tui.Focus(Prompt);
    }

    public void Clear()
    {
        Stop();
        foreach (long item in items)
            tui.Destroy(item);
        items.Clear();
        session.Clear();
        Welcome();
    }

    // "HxT" in block letters: H and T in blue, a lowercase x in green. One row per line, split by letter.
    private static readonly string[][] Logo = [
        // The T's bar reaches over the x a little, so its stem sits close to it.
        ["██╗  ██╗", "        ", "████████╗"],
        ["██║  ██║", "        ", "╚══██╔══╝"],
        ["███████║", " ██╗  ██╗", "  ██║"],
        ["██╔══██║", "  ╚███╔╝ ", "  ██║"],
        ["██║  ██║", " ██╔╝ ██╗", "  ██║"],
        ["╚═╝  ╚═╝", " ╚═╝  ╚═╝", "  ╚═╝"],
    ];

    private void Welcome()
    {
        long logo = tui.TextView(Log);
        tui.SetFocusable(logo, false);
        foreach (string[] row in Logo) {
            tui.AppendStyled(logo, " " + row[0], AgentColor);
            tui.AppendStyled(logo, row[1], UserColor);
            tui.AppendStyled(logo, row[2] + "\n", AgentColor);
        }
        tui.AppendStyled(logo, " Code", 0x808080, attrs: 1);
        items.Add(logo);

        Add(tui.Message(Log, "HxTCode", AgentColor), "Type a message and press **Enter**. Type `/` for commands.");
    }

    private long Add(long message, string text)
    {
        items.Add(message);
        if (text.Length > 0)
            tui.SetText(message, text);
        return message;
    }

    private static string ModelName(IConnection connection) =>
        connection is IOpenAiConnection { Model.Length: > 0 } openAi ? openAi.Model : "model";
}
