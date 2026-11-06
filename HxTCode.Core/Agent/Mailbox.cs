using System.Threading.Channels;

namespace HxTCode.Agent;

// Runs what's posted one at a time, in order, off the caller's thread: an AgentSession's state is
// only touched in here, the way a UI only touches its widgets on its own thread.
internal sealed class Mailbox
{
    private readonly Channel<Action> work = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });

    // Something posted threw; the rest goes on.
    public event Action<Exception>? Failed;

    public Mailbox() => _ = Task.Run(Loop);

    public void Post(Action action) => work.Writer.TryWrite(action);

    // Done once it ran (and everything posted before it).
    public Task Run(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => {
            try {
                action();
                done.SetResult();
            }
            catch (Exception e) {
                done.SetException(e);
            }
        });
        return done.Task;
    }

    private async Task Loop()
    {
        await foreach (Action action in work.Reader.ReadAllAsync())
            try {
                action();
            }
            catch (Exception e) {
                Failed?.Invoke(e);
            }
    }
}
