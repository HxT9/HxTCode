using System.Threading.Channels;
using HxTCode.Agent;
using Microsoft.AspNetCore.SignalR.Client;

namespace HxTCode.Client;

// A session this process runs, shown on an HxTCode server: it keeps looking for the server, and
// once there registers the session, sends it what happens and does what other UIs ask. Disposed,
// it hands the session over, so the server goes on with it.
public sealed class HubLink : IAsyncDisposable
{
    private readonly AgentSession session;
    private readonly string folder;
    private readonly HubConnection hub;
    private readonly CancellationTokenSource closing = new();
    private readonly SemaphoreSlim registering = new(1, 1);
    private IDisposable? publishing;
    private Channel<string>? waiting;
    // Sending what's waiting; done once it's all sent (or the connection dropped).
    private Task pumping = Task.CompletedTask;

    // The session's name on the server.
    public string Key { get; } = Guid.NewGuid().ToString("N");
    // On the server now (else looking for it).
    public bool Linked { get; private set; }
    // The server took the session over (this one was away too long): its events stay here.
    public bool TakenOver { get; private set; }
    public event Action? Changed;

    public HubLink(string url, AgentSession session, string folder, TimeSpan? retry = null)
    {
        this.session = session;
        this.folder = folder;
        TimeSpan every = retry ?? TimeSpan.FromSeconds(5);
        hub = new HubConnectionBuilder()
            .WithUrl(url.TrimEnd('/') + "/hub")
            .WithAutomaticReconnect(new Forever(every))
            .Build();
        hub.On<string, string, string[]>("Command", (key, name, arguments) => {
            if (key == Key)
                Run(name, arguments);
        });
        hub.Reconnecting += _ => {
            Unlink();
            return Task.CompletedTask;
        };
        hub.Reconnected += _ => Register();
        _ = Connect(every);
    }

    private sealed class Forever(TimeSpan every) : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context) => every;
    }

    // Until the first connection works; after that, the reconnects do it.
    private async Task Connect(TimeSpan every)
    {
        while (!closing.IsCancellationRequested) {
            try {
                await hub.StartAsync(closing.Token);
                await Register();
                return;
            }
            catch (Exception) when (!closing.IsCancellationRequested) {
                try {
                    await Task.Delay(every, closing.Token);
                }
                catch (OperationCanceledException) {
                    return;
                }
            }
            catch (Exception) {
                return;
            }
        }
    }

    private async Task Register()
    {
        await registering.WaitAsync();
        try {
            Unlink();
            long after = await hub.InvokeAsync<long>("Register", Key, folder, session.SessionId, closing.Token);
            if (after < 0) {
                TakenOver = true;
                Changed?.Invoke();
                return;
            }
            var events = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
            waiting = events;
            pumping = Pump(events);
            publishing = session.Listen(e => events.Writer.TryWrite(SessionJson.Write(e)), after);
            Linked = true;
            Changed?.Invoke();
        }
        catch (Exception) {
            // Dropped meanwhile: the reconnect registers again.
        }
        finally {
            registering.Release();
        }
    }

    // One at a time, in order (the server takes a connection's calls in order too, HandOver after
    // them); once the connection drops the rest wait for the next Register.
    private async Task Pump(Channel<string> events)
    {
        await foreach (string json in events.Reader.ReadAllAsync())
            try {
                await hub.SendAsync("Publish", Key, json);
            }
            catch (Exception) {
                return;
            }
    }

    private void Unlink()
    {
        publishing?.Dispose();
        publishing = null;
        waiting?.Writer.TryComplete();
        waiting = null;
        if (Linked) {
            Linked = false;
            Changed?.Invoke();
        }
    }

    // What another UI asked.
    private void Run(string name, string[] arguments)
    {
        string At(int i) => i < arguments.Length ? arguments[i] : "";
        int Number(int i) => int.TryParse(At(i), out int n) ? n : -1;
        switch (name) {
        case "Send": session.Send(At(0)); break;
        case "Stop": session.Stop(); break;
        case "Answer": session.Answer(Number(0), Number(1)); break;
        case "RunShell": session.RunShell(At(0)); break;
        case "MoveToBackground": session.MoveToBackground(); break;
        case "Compact": session.Compact(At(0)); break;
        case "TakeBack": session.TakeBack(); break;
        case "Clear": session.Clear(); break;
        case "Resume": session.Resume(At(0)); break;
        case "Rewind" when Enum.TryParse(At(2), out RewindMode mode): session.Rewind(new RewindPoint(Number(0), At(1)), mode); break;
        case "Init": session.Init(); break;
        }
    }

    // Gone without a word (a crash, for tests): the server waits Grace, then takes over.
    internal async Task VanishAsync()
    {
        closing.Cancel();
        Unlink();
        await hub.DisposeAsync();
    }

    // The session is saved as it is (what was running stops): the server takes it from there.
    public async ValueTask DisposeAsync()
    {
        bool handing = Linked && !TakenOver;
        // No more events; what's still on its way goes first, then the hand-over.
        Unlink();
        if (handing)
            try {
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await pumping.WaitAsync(wait.Token);
                await hub.InvokeAsync("HandOver", Key, wait.Token);
            }
            catch (Exception) { }
        closing.Cancel();
        await hub.DisposeAsync();
    }
}
