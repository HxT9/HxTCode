using System.Collections.Concurrent;
using System.Threading.Channels;
using HxTCode.Agent;
using HxTCode.Connections;

namespace HxTCode.Telegram;

// The bot: each Telegram chat can attach to one session of the host. What's written there goes in;
// what happens comes out as messages: the answer in one message edited as it grows (Telegram lets a
// bot edit only so often), questions with a button per choice. Only `users` may use it.
public sealed partial class TelegramBot : IDisposable
{
    // Telegram's limit is 4096 characters a message.
    public const int MaxText = 4000;

    private readonly ITelegram telegram;
    private readonly IAgentHost host;
    private readonly HashSet<long> users;
    private readonly Func<string> folder;
    private readonly TimeSpan editEvery;
    private readonly TimeSpan longTurn;
    private readonly Action<string> log;
    private readonly ConcurrentDictionary<long, ChatLink> chats = new();
    private readonly ChatMemory memory;
    // The server's settings (/settings, /thinking change them for every session), where they're saved,
    // and the user's own commands.
    private readonly Settings? settings;
    private readonly string settingsPath;
    private readonly string commandsFolder;
    // A CLI that ran a chat's session comes back this long after the server starts (it tries every
    // 5 s): until then a missing session may be a CLI's on its way, not one to resume from its file.
    private readonly TimeSpan cliReturn;
    private readonly DateTimeOffset startedAt = DateTimeOffset.UtcNow;

    // `folder` is where /new starts a session unless it says; a turn longer than `longTurn` ends with
    // a message of its own (a phone notification: edits make none). `memory` keeps each chat's
    // conversation, to go on with it after a restart.
    public TelegramBot(ITelegram telegram, IAgentHost host, IEnumerable<long> users, Func<string> folder, Action<string>? log = null,
        TimeSpan? editEvery = null, TimeSpan? longTurn = null, ChatMemory? memory = null, Settings? settings = null,
        string settingsPath = "", string commandsFolder = "", TimeSpan? cliReturn = null)
    {
        this.cliReturn = cliReturn ?? TimeSpan.FromSeconds(10);
        this.settings = settings;
        this.settingsPath = settingsPath;
        this.commandsFolder = commandsFolder;
        this.telegram = telegram;
        this.memory = memory ?? new ChatMemory(null);
        this.host = host;
        this.users = [.. users];
        this.folder = folder;
        this.log = log ?? (_ => { });
        this.editEvery = editEvery ?? TimeSpan.FromSeconds(1.5);
        this.longTurn = longTurn ?? TimeSpan.FromSeconds(30);
    }

    // Done once it's been handled (what it starts goes on).
    public Task HandleAsync(Incoming incoming)
    {
        if (!users.Contains(incoming.User))
            return Refuse(incoming);
        ChatLink chat = chats.GetOrAdd(incoming.Chat, id => new ChatLink(this, id));
        return chat.Run(() => chat.HandleAsync(incoming));
    }

    private async Task Refuse(Incoming incoming)
    {
        log($"Telegram: user {incoming.User} isn't in Telegram.Users");
        try {
            if (incoming.PressId != null)
                await telegram.PressedAsync(incoming.PressId, "Not allowed");
            else
                await telegram.SendAsync(incoming.Chat,
                    $"Not allowed. Your Telegram id is {incoming.User}: add it to Telegram.Users in HxTCode's settings.json.");
        }
        catch (Exception e) {
            log($"Telegram: {e.Message}");
        }
    }

    public void Dispose()
    {
        foreach (ChatLink chat in chats.Values)
            chat.Dispose();
    }

    // The bot's commands: their name, what they take, and what they do ({folder}: where /new starts).
    // They're also the "/" menu Telegram shows.
    public static readonly IReadOnlyList<(string Name, string Takes, string Does)> Menu = [
        ("sessions", "", "the sessions on the server, tap one to use it"),
        ("new", "[folder]", "a new session (in {folder} when no folder is said)"),
        ("resume", "", "go back to a saved conversation"),
        ("detach", "", "leave the session (it goes on)"),
        ("stop", "", "stop the answer"),
        ("clear", "", "a new conversation"),
        ("compact", "[focus]", "summarize the conversation to free context"),
        ("plan", "", "plan mode on/off: look around and plan first, change nothing"),
        ("mode", "", "the session's permission mode"),
        ("jobs", "", "commands running in the background"),
        ("mcp", "[reload]", "MCP servers; reload reads the config again"),
        ("memory", "", "memories and instructions files"),
        ("init", "", "have the model write HXTCODE.md for the project"),
        ("thinking", "", "how hard the model thinks"),
        ("settings", "", "model, endpoint, sandbox... for every session"),
        ("hxt_cache_context", "", "HxT Model Engine: save this chat's context cache to the engine's disk"),
        ("help", "", "this list"),
    ];

    // Without a connection: every command, also those for one endpoint only.
    public static string Help(string folder, IConnection? connection = null) =>
        "HxTCode\n"
        + string.Concat(Offered(connection).Select(c => $"/{c.Name}{(c.Takes == "" ? "" : " " + c.Takes)}: {c.Does.Replace("{folder}", folder)}\n"))
        + "!command: run it in the session's folder\n"
        + "Anything else goes to the session.";

    // The commands for this endpoint (/hxt_cache_context only for the HxT Model Engine), like the CLI's "/" list.
    private static IEnumerable<(string Name, string Takes, string Does)> Offered(IConnection? connection) =>
        connection == null ? Menu : Menu.Where(c => Commands.Offered(c.Name, connection));

    // Puts the commands in Telegram's "/" menu: the bot's, then the user's own ones (those Telegram
    // takes: a-z, 0-9 and _, 32 at most). Shown again when /settings changes the endpoint. A project's own commands still work when typed, but they
    // change with the session, and the menu is one for every chat.
    public async Task ShowCommandsAsync(CancellationToken cancel = default)
    {
        var menu = Offered(settings?.Connection).Select(c => (c.Name, Shorten(c.Does.Replace("{folder}", "the start folder"), 256))).ToList();
        var names = menu.Select(c => c.Name).ToHashSet();
        if (commandsFolder != "")
            foreach (CustomCommand own in CustomCommands.Load(folder(), commandsFolder).Where(c => !c.Project))
                if (MenuName().IsMatch(own.Name) && names.Add(own.Name))
                    menu.Add((own.Name, Shorten(own.Description is { Length: > 0 } d ? d : "your command", 256)));
        try {
            await telegram.SetCommandsAsync(menu, cancel);
        }
        catch (Exception e) when (e is not OperationCanceledException) {
            log($"Telegram: the command menu: {e.Message}");
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9_]{1,32}$")]
    private static partial System.Text.RegularExpressions.Regex MenuName();

    // "1m 05s".
    public static string Took(TimeSpan took) =>
        took.TotalHours >= 1 ? $"{(int)took.TotalHours}h {took.Minutes:00}m" : took.TotalMinutes >= 1 ? $"{(int)took.TotalMinutes}m {took.Seconds:00}s" : $"{took.Seconds}s";

    public static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    // One chat: what it's attached to and what's on its way out. Everything runs on its own queue,
    // one thing at a time, in order (the user's messages, the session's events, the edits).
    private sealed partial class ChatLink : IDisposable
    {
        private readonly TelegramBot bot;
        private readonly long chat;
        private readonly Channel<Func<Task>> work = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });

        private IAgentSession? session;
        private IDisposable? listening;
        // The attached session's folder; the folder /resume listed.
        private string folder = "";
        private string resumeFolder = "";
        // Which attachment events and buttons belong to (older ones are dropped).
        private int attachment;

        // What came before attaching: for the note that says where the chat is now.
        private string title = "";
        private string lastAnswer = "";
        private readonly Dictionary<int, QuestionAsked> waiting = [];

        // The message being written (the answer, a "!command"'s output): its id once sent, its text,
        // and the text Telegram shows.
        private int? message;
        private string text = "";
        private Rich? shown;
        private bool flushing;
        private readonly HashSet<string> toolsShown = [];
        // What this chat sent and hasn't seen come back yet (it's not shown again).
        private readonly List<string> mine = [];
        private int shellChars;
        private const int MaxShell = 6000;

        // Questions on screen, by id: their message and text.
        private readonly Dictionary<int, (int Message, string Text)> questions = [];
        private DateTimeOffset? turnStarted;

        public ChatLink(TelegramBot bot, long chat)
        {
            this.bot = bot;
            this.chat = chat;
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            await foreach (Func<Task> next in work.Reader.ReadAllAsync())
                try {
                    await next();
                }
                catch (Exception e) {
                    bot.log($"Telegram: {e.Message}");
                }
        }

        private void Post(Func<Task> next) => work.Writer.TryWrite(next);

        public Task Run(Func<Task> next)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async () => {
                try {
                    await next();
                    done.SetResult();
                }
                catch (Exception e) {
                    done.SetException(e);
                }
            });
            return done.Task;
        }

        public void Dispose()
        {
            listening?.Dispose();
            work.Writer.TryComplete();
        }

        public async Task HandleAsync(Incoming incoming)
        {
            if (incoming.PressId != null) {
                await Press(incoming.PressId, incoming.Data ?? "", incoming.Message);
                return;
            }
            string typed = (incoming.Text ?? "").Trim();
            if (typed.StartsWith('/')) {
                await Command(typed);
                return;
            }
            if (session == null && !await GoOn()) {
                await Say("No session yet: /sessions picks one, /new starts one.");
                return;
            }
            if (Shell.Command(typed) is { } command)
                session!.RunShell(command);
            else if (typed.Length > 0) {
                mine.Add(typed);
                session!.Send(typed);
            }
        }

        private async Task Command(string typed)
        {
            int space = typed.IndexOfAny([' ', '\n']);
            string name = (space < 0 ? typed[1..] : typed[1..space]).Split('@')[0].ToLowerInvariant();
            string argument = space < 0 ? "" : typed[space..].Trim();
            switch (name) {
            case "start" or "help":
                await Say(Help(bot.folder(), bot.settings?.Connection) + OwnHelp());
                return;
            case "settings" or "config":
                await OpenSettings();
                return;
            case "thinking":
                await OpenThinking();
                return;
            case "sessions":
                await List();
                return;
            case "new":
                await StartIn(argument.Length > 0 ? argument : bot.folder());
                return;
            case "resume":
                await ListSaved();
                return;
            case "detach":
                Detach();
                bot.memory.Set(chat, null);
                await Say("Detached: the session goes on without this chat.");
                return;
            }
            bool known = name is "stop" or "clear" or "compact" or "plan" or "mode" or "jobs" or "mcp" or "memory" or "init"
                or "hxt_cache_context";
            if (session == null && !await GoOn()) {
                await Say(known || Own(bot.folder(), typed) != null ? "No session yet: /sessions picks one, /new starts one."
                    : $"No command /{name}: /help says which there are.");
                return;
            }
            switch (name) {
            case "stop":
                session!.Stop();
                return;
            case "clear":
                session!.Clear();
                return;
            case "compact":
                session!.Compact(argument);
                return;
            case "init":
                session!.Init();
                return;
            case "plan":
                await TogglePlan();
                return;
            case "mode":
                await OpenModes();
                return;
            case "jobs":
                await OpenJobs();
                return;
            case "mcp":
                await OpenMcp(argument);
                return;
            case "memory":
                await OpenMemory();
                return;
            case "hxt_cache_context":
                await SaveEngineCache();
                return;
            }
            if (Own(folder, typed) is not { } own) {
                await Say($"No command /{name}: /help says which there are.");
                return;
            }
            string message = own.Expand(CustomCommands.Parse(typed)!.Value.Arguments).Trim();
            if (message.Length == 0) {
                await Say($"/{own.Name} has no text.");
                return;
            }
            mine.Add(message);
            session!.Send(message);
        }

        private async Task Press(string pressId, string data, int? pressed)
        {
            await bot.telegram.PressedAsync(pressId);
            if (await Control(data, pressed))
                return;
            if (data == "new")
                await StartIn(bot.folder());
            else if (data.StartsWith("open:"))
                await Open(data[5..]);
            else if (data.StartsWith("r:"))
                await Resume(data[2..]);
            else if (data.Split(':') is ["q", var of, var id, var row] && int.TryParse(of, out int at) && at == attachment
                     && int.TryParse(id, out int question) && int.TryParse(row, out int picked))
                session?.Answer(question, picked);
        }

        private async Task List()
        {
            IReadOnlyList<HostedSession> sessions = await bot.host.ListAsync();
            List<Button> buttons = [.. sessions.Select(s => new Button(
                Shorten($"{(s.Busy ? "●" : "○")} {(s.Title.Length > 0 ? s.Title.ReplaceLineEndings(" ") : "(no message yet)")} · {Path.GetFileName(s.Folder)}", 60),
                "open:" + s.Key))];
            buttons.Add(new Button("➕ New session", "new"));
            await Say(sessions.Count > 0 ? "Sessions on the server (● working):" : "No sessions yet.", buttons);
        }

        // The conversations saved in the session's folder (or the last one's, or the default one).
        private async Task ListSaved()
        {
            string where = session != null ? folder : bot.memory.Get(chat)?.Folder ?? bot.folder();
            IReadOnlyList<SessionInfo> saved = await bot.host.SavedAsync(where);
            if (saved.Count == 0) {
                await Say($"No saved conversations in {where}.");
                return;
            }
            resumeFolder = where;
            List<Button> buttons = [.. saved.Take(10).Select(s => new Button(
                Shorten($"{s.Updated:dd MMM HH:mm} {s.Title.ReplaceLineEndings(" ")} · {s.Messages}", 60), "r:" + s.Id))];
            await Say($"Saved conversations in {where}:", buttons);
        }

        // Saved conversation `id` of the folder /resume listed: in the session attached when it works
        // there, else in one of its own.
        private async Task Resume(string id)
        {
            if (resumeFolder.Length == 0)
                return;
            if (session != null && folder == resumeFolder)
                session.Resume(id);
            else
                await GoOn(new ChatMemory.Place(resumeFolder, id));
        }

        // The conversation this chat was in (before a restart, say), when there's one: in the session
        // that runs it, or a new one that resumes it. False when there's none, or it can't go on.
        // Right after a restart it first waits for a CLI running it to come back: a copy resumed from
        // the file would go on apart from the CLI, and the chat wouldn't see the CLI anymore.
        private async Task<bool> GoOn(ChatMemory.Place? place = null)
        {
            if ((place ??= bot.memory.Get(chat)) == null)
                return false;
            while (true) {
                if ((await bot.host.ListAsync()).FirstOrDefault(s => s.SessionId == place.SessionId) is { } running) {
                    Attach(await bot.host.AttachAsync(running.Key), running.Folder);
                    return true;
                }
                if (DateTimeOffset.UtcNow - bot.startedAt >= bot.cliReturn)
                    break;
                await Task.Delay(250);
            }
            IAgentSession started;
            try {
                started = await bot.host.StartAsync(place.Folder);
            }
            catch (Exception e) {
                await Say($"Couldn't go on with the conversation in {place.Folder}: {e.Message}");
                return false;
            }
            started.Resume(place.SessionId);
            Attach(started, place.Folder);
            return true;
        }

        private async Task Open(string key)
        {
            HostedSession? info = (await bot.host.ListAsync()).FirstOrDefault(s => s.Key == key);
            if (info == null) {
                await Say("That session is gone: /sessions lists those there are.");
                return;
            }
            Attach(await bot.host.AttachAsync(key), info.Folder);
        }

        private async Task StartIn(string folder)
        {
            IAgentSession started;
            try {
                started = await bot.host.StartAsync(folder);
            }
            catch (Exception e) {
                await Say($"Couldn't start a session: {e.Message}");
                return;
            }
            Attach(started, folder);
        }

        // Listens to `to` from now on: what it kept tells where it's at, then what happens shows.
        private void Attach(IAgentSession to, string folder)
        {
            Detach();
            session = to;
            this.folder = folder;
            bot.memory.Set(chat, new ChatMemory.Place(folder, to.SessionId));
            int at = ++attachment;
            title = "";
            lastAnswer = "";
            waiting.Clear();
            // What it kept comes inside Listen, on this thread; anything else is new.
            int thread = Environment.CurrentManagedThreadId;
            bool catchingUp = true;
            listening = to.Listen(e => {
                bool old = catchingUp && Environment.CurrentManagedThreadId == thread;
                Post(() => at == attachment ? old ? Remember(e) : Show(e) : Task.CompletedTask);
            });
            catchingUp = false;
            Post(() => at == attachment ? Attached(folder) : Task.CompletedTask);
        }

        private void Detach()
        {
            listening?.Dispose();
            listening = null;
            session = null;
            ++attachment;
            message = null;
            text = "";
            shown = null;
            questions.Clear();
            mine.Clear();
        }

        private Task Remember(SessionEvent e)
        {
            switch (e) {
            case SessionReset reset:
                bot.memory.Set(chat, new ChatMemory.Place(folder, reset.SessionId));
                waiting.Clear();
                title = reset.Entries.FirstOrDefault(entry => entry.Message.Role == ChatRole.User && !entry.Event)?.Shown ?? "";
                lastAnswer = reset.Entries.LastOrDefault(entry => entry.Message.Role == ChatRole.Assistant && entry.Message.Content.Length > 0)
                    ?.Message.Content ?? "";
                break;
            case PromptSent sent when title.Length == 0:
                title = sent.Text;
                break;
            case EntryAdded { Entry.Message: { Role: ChatRole.Assistant, Content.Length: > 0 } said }:
                lastAnswer = said.Content;
                break;
            case QuestionAsked asked:
                waiting[asked.Id] = asked;
                break;
            case QuestionClosed closed:
                waiting.Remove(closed.Id);
                break;
            }
            return Task.CompletedTask;
        }

        private async Task Attached(string folder)
        {
            string note = $"📎 {(title.Length > 0 ? Shorten(title.ReplaceLineEndings(" "), 200) : "(no message yet)")}\n📁 {folder}";
            if (lastAnswer.Length > 0)
                note += "\n\nLast answer:\n";
            await Say(Rich.Markdown(Rich.Raw(note) + Shorten(lastAnswer, 1500) + Rich.Raw("\n\nWrite to talk to it; /detach leaves it.")));
            foreach (QuestionAsked asked in waiting.Values.ToList())
                await Ask(asked);
            waiting.Clear();
        }

        private async Task Show(SessionEvent e)
        {
            switch (e) {
            case AnswerStarted:
                await Finish();
                toolsShown.Clear();
                break;
            // What the model is writing (a tool call's ToolWriting pieces, SummaryWriting) isn't shown here:
            // Telegram lets a bot edit a message only so often, and the call or the summary comes whole after.
            case AnswerChunk { Chunk: var chunk }:
                if (chunk.Kind == ChunkKind.Text)
                    Write(chunk.Text);
                else if (chunk is { Kind: ChunkKind.ToolCall, Call: { } call, Text.Length: > 0 } && toolsShown.Add(call.Id))
                    Write(Rich.Raw($"\n🔧 {chunk.Text}\n"));
                else if (chunk.Kind == ChunkKind.Event)
                    Write(Rich.Raw($"\n📣 {chunk.Text}\n"));
                else if (chunk.Kind == ChunkKind.Steer && !mine.Remove(chunk.Text))
                    Write(Rich.Raw($"\n💬 {chunk.Text}\n"));
                break;
            case AnswerEnded ended:
                if (ended.Error != null)
                    Write(Rich.Raw($"\n❌ {ended.Error}"));
                else if (ended.Stopped)
                    Write(Rich.Raw("\n⏹ Stopped"));
                await Finish();
                break;
            case PromptSent sent when !mine.Remove(sent.Text):
                // From another UI.
                await Finish();
                await Say($"💬 {sent.Text}");
                break;
            case ShellStarted started:
                await Finish();
                shellChars = 0;
                Write(Rich.Raw($"$ {started.Command}\n"));
                break;
            case ShellPrinted printed:
                if (shellChars < MaxShell) {
                    Write(Rich.Raw(printed.Piece.Length > MaxShell - shellChars ? printed.Piece[..(MaxShell - shellChars)] + "\n…" : printed.Piece));
                    shellChars += printed.Piece.Length;
                }
                break;
            case ShellNote note:
                Write(Rich.Raw($"\n{note.Text}"));
                break;
            case ShellEnded:
                await Finish();
                break;
            case QuestionAsked asked:
                await Ask(asked);
                break;
            case QuestionClosed closed when questions.Remove(closed.Id, out var question):
                await Edit(question.Message, Rich.Markdown(question.Text + Rich.Raw("\n\n✔ Answered")));
                break;
            case WorkStarted:
                turnStarted = DateTimeOffset.Now;
                break;
            case WorkEnded ended:
                await Finish();
                if (turnStarted is { } since && ended.End is TurnEnd.Answered or TurnEnd.CommandDone
                    && DateTimeOffset.Now - since >= bot.longTurn)
                    await Say($"✅ Done in {Took(DateTimeOffset.Now - since)}");
                turnStarted = null;
                break;
            case PlanModeChanged plan:
                await Finish();
                await Say(plan.On ? "📝 Plan mode: the model looks around and plans, nothing changes (/plan again to leave)." : "📝 Plan mode off.");
                break;
            case MessageQueued:
                await Say("⏳ Queued: it goes in at the model's next step.");
                break;
            case Compacted:
                await Finish();
                await Say("🗜 Compacted: the conversation goes on from a summary.");
                break;
            case SessionReset reset:
                bot.memory.Set(chat, new ChatMemory.Place(folder, reset.SessionId));
                await Finish();
                await Say(reset.Entries.Count == 0 ? "🆕 New conversation." : $"↩ Back to a conversation of {reset.Entries.Count} messages.");
                break;
            case Notice notice:
                await Say((notice.Tone == Tone.Error ? "❌ " : "ℹ️ ") + notice.Text);
                break;
            }
        }

        // A question, with a button for each choice and one to say no.
        private async Task Ask(QuestionAsked asked)
        {
            await Finish();
            var lines = new List<string> { "❓ " + asked.Title };
            if (asked.Details is { } details) {
                lines.Add(details.Title);
                if (details.Path.Length > 0)
                    lines.Add(details.Path);
                lines.AddRange(details.Lines.Take(40).Select(line => Shorten(line.Text, 200)));
                if (details.Lines.Count > 40)
                    lines.Add($"… {details.Lines.Count - 40} more lines");
            }
            string question = Rich.Raw(string.Join('\n', lines));
            if (asked.Plan is { Length: > 0 } plan)
                question += "\n" + Shorten(plan, 3000);
            question = Shorten(question, MaxText);
            List<Button> buttons = [.. asked.Rows.Select((row, i) => new Button(Shorten(row, 60), $"q:{attachment}:{asked.Id}:{i}"))];
            buttons.Add(new Button("✖ No", $"q:{attachment}:{asked.Id}:-1"));
            if (await Say(Rich.Markdown(question), buttons) is { } sent)
                questions[asked.Id] = (sent, question);
        }

        // More for the message being written; Telegram sees it a little later, with what follows.
        private void Write(string more)
        {
            text += more;
            if (flushing)
                return;
            flushing = true;
            int mine = attachment;
            _ = Task.Delay(bot.editEvery).ContinueWith(_ => Post(() => mine == attachment ? Flush() : Task.CompletedTask));
        }

        private async Task Flush()
        {
            flushing = false;
            // What doesn't fit goes on in a new message.
            while (text.Length > MaxText) {
                int cut = text.LastIndexOf('\n', MaxText);
                if (cut < MaxText / 2)
                    cut = MaxText;
                if (!await Put(text[..cut]))
                    return;
                message = null;
                shown = null;
                text = Rich.Carry(text[..cut]) + text[cut..].TrimStart('\n');
            }
            await Put(text);
        }

        // The message written so far is done: what comes next starts a new one.
        private async Task Finish()
        {
            await Flush();
            message = null;
            text = "";
            shown = null;
        }

        // Shows `source`, the message so far. False when it couldn't go.
        private async Task<bool> Put(string source)
        {
            Rich now = Rich.Markdown(source);
            // Telegram refuses an empty message, and an edit that changes nothing.
            if (string.IsNullOrWhiteSpace(now.Text) || now.Same(shown))
                return true;
            try {
                if (message is { } id)
                    await bot.telegram.EditAsync(chat, id, now);
                else
                    message = await bot.telegram.SendAsync(chat, now);
                shown = now;
                return true;
            }
            catch (Exception e) {
                bot.log($"Telegram: {e.Message}");
                return false;
            }
        }

        // A message of its own (long ones split); the last part's id, null when it couldn't go.
        private async Task<int?> Say(Rich said, IReadOnlyList<Button>? buttons = null)
        {
            try {
                while (said.Text.Length > MaxText) {
                    await bot.telegram.SendAsync(chat, said.Slice(0, MaxText));
                    said = said.Slice(MaxText, said.Text.Length);
                }
                return await bot.telegram.SendAsync(chat, said, buttons);
            }
            catch (Exception e) {
                bot.log($"Telegram: {e.Message}");
                return null;
            }
        }

        private async Task Edit(int id, Rich now)
        {
            try {
                await bot.telegram.EditAsync(chat, id, now);
            }
            catch (Exception e) {
                bot.log($"Telegram: {e.Message}");
            }
        }
    }
}
