using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace HxTCode;

// A command running in the background (run_command with background, or the user's "!command &").
// Its output is kept in memory (the last MaxKept characters) and written whole to a log file.
public sealed class Job
{
    public const int MaxKept = 200_000;

    private readonly StringBuilder kept = new();
    // Characters dropped from the front of `kept`, and how far the model has read.
    private long dropped;
    private long read;
    private readonly CancellationTokenSource stop = new();
    private readonly StreamWriter? log;

    public int Id { get; }
    public string Command { get; }
    public string Folder { get; }
    public DateTime Started { get; } = DateTime.Now;
    public string? LogPath { get; }
    // Null while it runs.
    public int? ExitCode { get; private set; }
    public bool Stopped { get; private set; }
    // Started by the model (it hears when it ends), and stopped by it (then it knows already).
    public bool ForModel { get; internal set; }
    public bool StoppedByModel { get; internal set; }
    public DateTime? EndedAt { get; private set; }
    public bool Running => !finished;
    private volatile bool finished;
    public Task Done { get; private set; } = Task.CompletedTask;

    // Each piece of output as it comes (one at a time, on a thread pool thread).
    public event Action<Job, string>? Output;
    public event Action<Job>? Ended;

    private readonly int keep;

    internal Job(int id, string command, string folder, string? logPath, int keep = MaxKept)
    {
        this.keep = keep;
        Id = id;
        Command = command;
        Folder = folder;
        if (logPath != null) {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                log = new StreamWriter(logPath, false, new UTF8Encoding(false)) { AutoFlush = true };
                LogPath = logPath;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal void Start() => Done = Task.Run(RunAsync);

    private async Task RunAsync()
    {
        try {
            ShellRun run = await Shell.RunAsync(Command, Folder, Append, stop.Token);
            ExitCode = run.ExitCode;
        }
        catch (OperationCanceledException) {
            Stopped = true;
        }
        catch (Exception e) {
            Append($"Couldn't run it: {e.Message}\n");
            ExitCode = -1;
        }
        lock (kept)
            log?.Dispose();
        EndedAt = DateTime.Now;
        finished = true;
        Ended?.Invoke(this);
    }

    private void Append(string piece)
    {
        lock (kept) {
            kept.Append(piece);
            if (kept.Length > keep + keep / 4) {
                int drop = kept.Length - keep;
                kept.Remove(0, drop);
                dropped += drop;
            }
            try {
                log?.Write(piece);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
        Output?.Invoke(this, piece);
    }

    // The output kept (or only what came since the last time `newOnly` read it), and how much of
    // it is gone from memory. Reading always moves the mark.
    public (string Text, long Lost) Read(bool newOnly = false)
    {
        lock (kept) {
            long from = newOnly ? read : 0;
            long lost = Math.Max(0, dropped - from);
            int start = (int)Math.Max(0, from - dropped);
            read = dropped + kept.Length;
            return (kept.ToString(start, kept.Length - start), lost);
        }
    }

    // The last `count` lines, for the screen.
    public string[] Tail(int count)
    {
        string text;
        lock (kept)
            text = kept.ToString(Math.Max(0, kept.Length - 8000), Math.Min(kept.Length, 8000));
        string[] lines = text.TrimEnd('\n').Replace("\r", "").Split('\n');
        return text.Length == 0 ? [] : lines[Math.Max(0, lines.Length - count)..];
    }

    // "running for 1m 20s", "ended with exit code 0", "stopped".
    public string State => Running ? $"running for {Took(DateTime.Now - Started)}"
        : Stopped ? "stopped" : $"ended with exit code {ExitCode}";

    public static string Took(TimeSpan time) =>
        time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes}m {time.Seconds}s" : $"{Math.Max(0, (int)time.TotalSeconds)}s";

    public void Stop()
    {
        try {
            stop.Cancel();
        }
        catch (ObjectDisposedException) { }
    }
}

// On Windows, commands go in a job object that Windows closes with HxTCode, however it ends (a
// crash, the window closed): everything in it is killed then.
internal static partial class KillOnClose
{
    private static readonly Lazy<IntPtr> Handle = new(Create);

    public static void Add(Process process)
    {
        if (!OperatingSystem.IsWindows() || Handle.Value == IntPtr.Zero)
            return;
        try {
            AssignProcessToJobObject(Handle.Value, process.Handle);
        }
        catch (InvalidOperationException) { }
    }

    // True when `process` is in it (always false elsewhere than Windows).
    public static bool Holds(Process process)
    {
        if (!OperatingSystem.IsWindows() || Handle.Value == IntPtr.Zero)
            return false;
        try {
            return IsProcessInJob(process.Handle, Handle.Value, out bool inside) && inside;
        }
        catch (InvalidOperationException) {
            return false;
        }
    }

    private static IntPtr Create()
    {
        if (!OperatingSystem.IsWindows())
            return IntPtr.Zero;
        IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
            return job;
        var info = new ExtendedLimits { LimitFlags = KillOnJobClose };
        int size = Marshal.SizeOf<ExtendedLimits>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try {
            Marshal.StructureToPtr(info, buffer, false);
            SetInformationJobObject(job, ExtendedLimitInformation, buffer, (uint)size);
        }
        finally {
            Marshal.FreeHGlobal(buffer);
        }
        return job;
    }

    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION.
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);
}

// The background commands of this run of HxTCode. They all stop when it closes.
public sealed class Jobs(string? logFolder = null, int keep = Job.MaxKept)
{
    private readonly List<Job> all = [];
    private int lastId;

    // A job started or ended (on any thread).
    public event Action? Changed;
    // A job ended (on its thread), before anything listening to the job itself (a monitor) hears it.
    public event Action<Job>? Ended;

    public IReadOnlyList<Job> All
    {
        get {
            lock (all)
                return all.ToList();
        }
    }

    public int Running => All.Count(j => j.Running);

    // `before` gets the job before it starts, to listen to all of its output.
    public Job Start(string command, string folder, Action<Job>? before = null)
    {
        Job job;
        lock (all) {
            int id = ++lastId;
            string? log = logFolder == null ? null : Path.Combine(logFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}-job{id}.log");
            job = new Job(id, command, folder, log, keep);
            all.Add(job);
        }
        job.Ended += ended => {
            Ended?.Invoke(ended);
            Changed?.Invoke();
        };
        before?.Invoke(job);
        job.Start();
        Changed?.Invoke();
        return job;
    }

    public Job? Get(int id)
    {
        lock (all)
            return all.FirstOrDefault(j => j.Id == id);
    }

    // Stops every job and waits a little for them to go.
    public void StopAll(TimeSpan wait)
    {
        List<Job> running = All.Where(j => j.Running).ToList();
        foreach (Job job in running)
            job.Stop();
        Task.WaitAll(running.Select(j => j.Done).ToArray(), wait);
    }

    // Logs older than a week go.
    public static void CleanLogs(string folder, DateTime now)
    {
        try {
            foreach (string file in Directory.EnumerateFiles(folder, "*.log"))
                if (now - File.GetLastWriteTime(file) > TimeSpan.FromDays(7))
                    File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

// What the model hears when a command it started in the background ends, unless it knows already:
// it stopped it itself, or a monitor watching it says so (watched). Null when there's nothing to say.
public static class JobNews
{
    public const int TailLines = 10;

    public static string? For(Job job, bool watched)
    {
        if (!job.ForModel || job.StoppedByModel || watched || job.Running)
            return null;
        string how = job.Stopped ? "was stopped by the user" : $"ended with exit code {job.ExitCode}";
        string took = Job.Took((job.EndedAt ?? DateTime.Now) - job.Started);
        string[] tail = job.Tail(TailLines);
        string output = tail.Length > 0 ? $"\nLast lines:\n```\n{string.Join("\n", tail)}\n```" : "\n(no output)";
        return $"[job {job.Id} ended] Job {job.Id} ($ {job.Command}) {how} after {took}.{output}\n" +
            $"All of its output: command_output (id {job.Id}).";
    }
}
