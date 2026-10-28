using HxTCode.Connections;
using HxTCode.Native;

namespace HxTCode.Ui;

// The default view: messages on top, a borderless "> " prompt at the bottom.
internal sealed class ChatView
{
    private const int UserColor = 0x87D787;
    private const int AgentColor = 0x5FAFFF;
    private const int ErrorColor = 0xFF5F5F;

    private readonly Tui tui;
    private readonly ChatSession session = new();
    private readonly List<long> items = [];
    private CancellationTokenSource? streaming;

    public long Log { get; }
    public long Spinner { get; }
    public long PromptRow { get; }
    public long Prompt { get; }

    public bool Streaming => streaming != null;

    public ChatView(Tui tui, long parent)
    {
        this.tui = tui;

        Log = tui.ScrollView(parent);
        tui.SetSize(Log, 0, 1);
        tui.SetGap(Log, 1);
        tui.SetFocusable(Log, false);

        Spinner = tui.Spinner(parent);
        tui.SetSize(Spinner, 1);
        tui.SetText(Spinner, "thinking... (Esc to stop)");
        tui.SetVisible(Spinner, false);

        // Pops up right above the prompt.
        long commands = tui.Completer(parent, '/', atStart: true);
        tui.CompleterSubmits(commands, true);
        foreach (var command in Commands.All)
            tui.CompleterAdd(commands, command.Name, command.Description);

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
        long answer = Add(tui.Message(Log, ModelName(connection), AgentColor), "");
        tui.SetVisible(Spinner, true);

        var cancel = new CancellationTokenSource();
        streaming = cancel;
        _ = Task.Run(async () => {
            string? error = null;
            try {
                await foreach (string piece in session.SendAsync(connection, prompt, cancel.Token))
                    tui.Post(() => tui.AppendText(answer, piece));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
                tui.Post(() => tui.AppendStyled(answer, "\n(stopped)", ErrorColor, attrs: 1 << 4));
            }
            catch (Exception e) {
                error = e is ConnectionException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            }
            tui.Post(() => {
                if (error != null)
                    tui.AppendStyled(answer, error, ErrorColor);
                tui.SetVisible(Spinner, false);
                streaming = null;
                cancel.Dispose();
            });
        });
    }

    public void Stop() => streaming?.Cancel();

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
