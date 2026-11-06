using System.Text;
using System.Text.RegularExpressions;
using HxTCode.Tools;

namespace HxTCode;

// Watches a background job's output: lines that match the filter (all of them without one) are
// sent on as events. Lines that come close together go in one event, and events come at most every
// so often. It ends with its job (with a last event saying how the job ended), or when stopped.
public sealed class OutputMonitor
{
    // Lines in one event; the rest are only counted.
    public const int MaxLines = 40;
    // Lines waiting at most; beyond that they're only counted.
    private const int MaxWaiting = 1000;

    private readonly Monitors owner;
    private readonly Regex? filter;
    private readonly List<string> waiting = [];
    private int skipped;
    private string partial = "";
    private bool flushing;
    private DateTime lastSent = DateTime.MinValue;

    public int Id { get; }
    public Job Job { get; }
    public string? Filter { get; }
    public bool Active { get; private set; } = true;
    // Events sent so far.
    public int Events { get; private set; }

    internal OutputMonitor(Monitors owner, int id, Job job, string? filter)
    {
        this.owner = owner;
        Id = id;
        Job = job;
        Filter = string.IsNullOrEmpty(filter) ? null : filter;
        this.filter = Filter == null ? null : new Regex(Filter, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    // "monitor 2 on job 3, lines matching /error/"
    public string Describe() => $"monitor {Id} on job {Job.Id}" + (Filter != null ? $", lines matching /{Filter}/" : ", every line");

    // An event's first line: which monitor, and the job's command (its start).
    private string Header()
    {
        string command = Job.Command.ReplaceLineEndings(" ");
        return $"[{Describe()}: {(command.Length <= 50 ? command : command[..49] + "…")}]";
    }

    internal void Start()
    {
        Job.Output += Got;
        Job.Ended += JobEnded;
        // It may have ended before we listened.
        if (!Job.Running)
            JobEnded(Job);
    }

    private void Got(Job job, string piece)
    {
        lock (waiting) {
            if (!Active)
                return;
            string text = partial + piece.Replace("\r", "");
            int end = text.LastIndexOf('\n');
            partial = text[(end + 1)..];
            if (end < 0)
                return;
            foreach (string line in text[..end].Split('\n'))
                if (Matches(line)) {
                    if (waiting.Count < MaxWaiting)
                        waiting.Add(line);
                    else
                        ++skipped;
                }
            if (waiting.Count + skipped == 0 || flushing)
                return;
            flushing = true;
            // A short wait gathers the lines that come with it; and not too soon after the last event.
            TimeSpan wait = owner.Window;
            TimeSpan gap = lastSent + owner.MinGap - DateTime.UtcNow;
            if (gap > wait)
                wait = gap;
            _ = Task.Delay(wait).ContinueWith(_ => Flush(), TaskScheduler.Default);
        }
    }

    private bool Matches(string line)
    {
        if (filter == null)
            return true;
        try {
            return filter.IsMatch(line);
        }
        catch (RegexMatchTimeoutException) {
            return false;
        }
    }

    private void Flush()
    {
        string? text;
        lock (waiting) {
            flushing = false;
            text = Take();
        }
        if (text != null)
            owner.Send(this, text);
    }

    // The waiting lines as an event's text (null when there are none); called holding the lock.
    private string? Take()
    {
        if (!Active || waiting.Count + skipped == 0)
            return null;
        var text = new StringBuilder(Header() + "\n");
        foreach (string line in waiting.Take(MaxLines))
            text.Append(line).Append('\n');
        int more = Math.Max(0, waiting.Count - MaxLines) + skipped;
        if (more > 0)
            text.Append($"({more} more lines; command_output {Job.Id} has them)\n");
        waiting.Clear();
        skipped = 0;
        lastSent = DateTime.UtcNow;
        ++Events;
        return text.ToString().TrimEnd('\n');
    }

    private void JobEnded(Job job)
    {
        string? text;
        lock (waiting) {
            if (!Active)
                return;
            if (partial.Length > 0 && Matches(partial))
                waiting.Add(partial);
            partial = "";
            text = Take();
            if (text == null) {
                text = Header();
                ++Events;
            }
            text += $"\nJob {Job.Id} {Job.State}; the monitor ended.";
            Active = false;
        }
        Unhook();
        owner.Send(this, text);
        owner.Ended(this);
    }

    // Stops watching: nothing more is sent.
    public void Stop()
    {
        lock (waiting) {
            if (!Active)
                return;
            Active = false;
            waiting.Clear();
        }
        Unhook();
        owner.Ended(this);
    }

    private void Unhook()
    {
        Job.Output -= Got;
        Job.Ended -= JobEnded;
    }
}

// The monitors of this run of HxTCode. `send` gets each event's text (on a thread pool thread).
public sealed class Monitors(Action<OutputMonitor, string> send, TimeSpan? window = null, TimeSpan? minGap = null)
{
    // Lines that come within this of the first go in the same event.
    public TimeSpan Window { get; } = window ?? TimeSpan.FromMilliseconds(200);
    // Events from one monitor come at most this often.
    public TimeSpan MinGap { get; } = minGap ?? TimeSpan.FromSeconds(2);

    private readonly List<OutputMonitor> all = [];
    private int lastId;

    // A monitor started or ended (on any thread).
    public event Action? Changed;

    public IReadOnlyList<OutputMonitor> All
    {
        get {
            lock (all)
                return all.ToList();
        }
    }

    public int Active => All.Count(m => m.Active);

    // An active monitor watches `job`.
    public bool Watching(Job job) => All.Any(m => m.Active && m.Job == job);

    // Throws ArgumentException when the filter isn't a valid regex.
    public OutputMonitor Watch(Job job, string? filter)
    {
        OutputMonitor monitor;
        lock (all) {
            monitor = new OutputMonitor(this, lastId + 1, job, filter);
            ++lastId;
            all.Add(monitor);
        }
        Changed?.Invoke();
        monitor.Start();
        return monitor;
    }

    public OutputMonitor? Get(int id)
    {
        lock (all)
            return all.FirstOrDefault(m => m.Id == id);
    }

    internal void Send(OutputMonitor monitor, string text) => send(monitor, text);

    internal void Ended(OutputMonitor monitor) => Changed?.Invoke();
}

// What the bar above the model shows: the running jobs as one entry, the active monitors as another.
// Each one opens its list.
public enum BackgroundKind { Jobs, Monitors }

public sealed record BackgroundItem(string Label, BackgroundKind Kind);

public static class BackgroundItems
{
    public static IReadOnlyList<BackgroundItem> Of(Jobs jobs, Monitors monitors)
    {
        int running = jobs.Running, watching = monitors.Active;
        List<BackgroundItem> items = [];
        if (running > 0)
            items.Add(new($"● {ReadFileTool.Plural(running, "job")} running", BackgroundKind.Jobs));
        if (watching > 0)
            items.Add(new($"◉ {ReadFileTool.Plural(watching, "monitor")}", BackgroundKind.Monitors));
        return items;
    }
}
