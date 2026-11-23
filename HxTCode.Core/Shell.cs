using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using HxTCode.Tools;

namespace HxTCode;

// A command the user ran with "!", and what came of it: the folder it ran in, and the one it ended in
// (after a cd; null when that's not known, e.g. it ran exit).
public sealed record ShellRun(string Command, string Output, int ExitCode, string Folder = "", string? EndedIn = null);

// The shell commands run in. On Windows, Git Bash when it's there (models know bash best, and its ls,
// grep, cat... work), else cmd; sh elsewhere. Posix: a Unix shell even on Windows (in a container).
public sealed record ShellProgram(string Name, string Path, bool IsCmd, bool Posix = false)
{
    public static ShellProgram Cmd { get; } =
        new("cmd.exe", Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", true);

    public static ShellProgram Sh { get; } = new("sh", "/bin/sh", false);

    public static ShellProgram Default { get; } = OperatingSystem.IsWindows()
        ? FindGitBash(Environment.GetEnvironmentVariable, File.Exists) is { } bash ? new("bash (Git Bash)", bash, false) : Cmd
        : Sh;

    // Git for Windows' bin\bash.exe (it sets up PATH for its tools; usr\bin\bash.exe doesn't), or null.
    // HXTCODE_GIT_BASH first, then next to the git on PATH, then where Git installs. Never
    // System32\bash.exe: that one is WSL.
    public static string? FindGitBash(Func<string, string?> environment, Func<string, bool> exists)
    {
        var candidates = new List<string>();
        if (environment("HXTCODE_GIT_BASH") is { Length: > 0 } given)
            candidates.Add(given);
        foreach (string folder in (environment("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) {
            string dir = folder.Trim().Trim('"');
            if (dir.Length == 0 || !exists(System.IO.Path.Combine(dir, "git.exe")))
                continue;
            // git.exe is in Git\cmd, Git\bin or Git\mingw64\bin.
            candidates.Add(System.IO.Path.Combine(dir, "..", "bin", "bash.exe"));
            candidates.Add(System.IO.Path.Combine(dir, "bash.exe"));
            candidates.Add(System.IO.Path.Combine(dir, "..", "..", "bin", "bash.exe"));
        }
        foreach (string root in new[] { "ProgramFiles", "ProgramW6432", "ProgramFiles(x86)" })
            if (environment(root) is { Length: > 0 } programs)
                candidates.Add(System.IO.Path.Combine(programs, "Git", "bin", "bash.exe"));
        if (environment("LOCALAPPDATA") is { Length: > 0 } local)
            candidates.Add(System.IO.Path.Combine(local, "Programs", "Git", "bin", "bash.exe"));

        foreach (string candidate in candidates) {
            string full = System.IO.Path.GetFullPath(candidate);
            if (exists(full) && !full.Contains(@"\System32\", StringComparison.OrdinalIgnoreCase))
                return full;
        }
        return null;
    }
}

// "!command" at the prompt: run in ShellProgram.Default. A cd sticks for the next command, as long as
// it stays in the project folder.
public static class Shell
{
    // What's kept of the output (for the screen and the model); the rest is cut.
    public const int MaxOutput = 30_000;

    // The command after a leading "!", or null when the text isn't one.
    public static string? Command(string text)
    {
        string trimmed = text.Trim();
        return trimmed.StartsWith('!') ? trimmed[1..].Trim() : null;
    }

    // "command &" (one & at the end): the command, to run in the background; else null.
    public static string? Background(string command)
    {
        string trimmed = command.Trim();
        if (!trimmed.EndsWith('&') || trimmed.EndsWith("&&") || trimmed.EndsWith("^&"))
            return null;
        string rest = trimmed[..^1].TrimEnd();
        return rest.Length > 0 ? rest : null;
    }

    // Where the next command runs: where this one ended, unless that's outside the project or gone
    // (then the project folder, and Reset says so).
    public static (string Folder, bool Reset) NextFolder(string current, string? endedIn, Workspace workspace)
    {
        string wanted = endedIn ?? current;
        try {
            string inside = workspace.Resolve(wanted);
            if (Directory.Exists(inside))
                return (endedIn == null ? current : inside, false);
        }
        catch (ToolException) { }
        return (workspace.Root, true);
    }

    // How a run joins the conversation, so the model can talk about it.
    public static string ForModel(ShellRun run) =>
        $"I ran a shell command in {(run.Folder.Length > 0 ? run.Folder : "the project folder")}:\n$ {run.Command}\nIt ended with exit code {run.ExitCode}. Output:\n```\n{run.Output.TrimEnd('\n')}\n```";

    // Passes pieces on to `output` until `max` characters went by, then says the rest is cut.
    public static Action<string> Limited(int max, Action<string> output)
    {
        int shown = 0;
        return piece => {
            if (shown > max)
                return;
            shown += piece.Length;
            output(shown > max ? piece[..Math.Max(0, piece.Length - (shown - max))] + "… (output cut)\n" : piece);
        };
    }

    // Runs `command` with stdin closed, stdout and stderr together. `output` gets each line as it
    // comes (on a thread pool thread, one at a time), all of it; what's returned keeps the start and
    // the end when it's long. Stopping kills the command and everything it started.
    // `started` gets the shell's process once it runs. However HxTCode ends, the command ends with it.
    // With `sandbox`, it runs in that box.
    public static async Task<ShellRun> RunAsync(string command, string folder, Action<string>? output = null,
        CancellationToken cancel = default, Action<Process>? started = null, ShellProgram? shell = null, ISandbox? sandbox = null)
    {
        shell ??= sandbox?.Shell ?? ShellProgram.Default;
        var start = new ProcessStartInfo {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        // After the command the shell writes down where it is, then exits with the command's code.
        string whereFile = Path.GetTempFileName();
        start.Environment["HXT_WHERE"] = whereFile;
        start.FileName = shell.Path;
        if (shell.IsCmd) {
            // /s keeps the command as typed between the outer quotes. Brackets keep a for or if body from
            // taking in what follows; only then, as a ")" in the command (echo (hi)) would end them early.
            // %^X% isn't expanded on this line, only when call reads it again, after the command ran.
            start.Environment.Remove("HXT_EXIT");
            string body = Regex.IsMatch(command, @"\b(for|if)\b", RegexOptions.IgnoreCase) ? $"({command})" : command;
            start.Arguments = $"/d /s /c \"{body}& call set HXT_EXIT=%^errorlevel% & cd > \"%HXT_WHERE%\" & call exit %^HXT_EXIT%\"";
        }
        else {
            // Git Bash: pwd -W says C:/..., not /c/...; it opens the file fine with / in it.
            bool windows = OperatingSystem.IsWindows() && !shell.Posix;
            if (windows) {
                start.Environment["HXT_WHERE"] = whereFile.Replace('\\', '/');
                // Windows programs get their arguments as typed: else "cmd /c x" or "taskkill /F" would
                // get a path (C:/...) for the /c or /F.
                start.Environment["MSYS_NO_PATHCONV"] = "1";
            }
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(command + $"\nhxt_exit=$?\npwd{(windows ? " -W" : "")} > \"$HXT_WHERE\"\nexit $hxt_exit");
        }

        var text = new HeadTail(MaxOutput);
        void Got(string? piece)
        {
            if (piece == null)
                return;
            piece += "\n";
            lock (text) {
                text.Append(piece);
                output?.Invoke(piece);
            }
        }

        string? endedIn = null;
        Process? process = null;
        using var group = new ProcessGroup();
        bool grouped = false;
        void Ready(Process ready)
        {
            // The outer jobs first: Windows nests a job only in one the process is in already.
            KillOnClose.Add(ready);
            started?.Invoke(ready);
            grouped = group.Add(ready);
        }
        try {
            Task read = Task.CompletedTask;
            if (sandbox != null)
                process = sandbox.Start(start, [whereFile], Ready, Got, out read);
            else
                process = Start(start, Ready, Got);
            await process.WaitForExitAsync(cancel);
            await read.WaitAsync(cancel);
        }
        catch (OperationCanceledException) {
            try {
                if (process != null && (!grouped || !group.Kill()))
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            process?.Dispose();
            throw;
        }
        finally {
            ReadWhere(whereFile, out endedIn, sandbox);
        }

        using (process)
            lock (text)
                return new ShellRun(command, text.ToString(), process.ExitCode, folder, endedIn);
    }

    // Starts `start` as it is: `ready` gets the process once it runs, `line` its stdout and stderr lines.
    internal static Process Start(ProcessStartInfo start, Action<Process> ready, Action<string?> line)
    {
        var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => line(e.Data);
        process.ErrorDataReceived += (_, e) => line(e.Data);
        try {
            process.Start();
            ready(process);
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return process;
        }
        catch {
            process.Dispose();
            throw;
        }
    }

    // Output that may be long: its first and last `max / 2` characters, with a note where the rest was.
    public sealed class HeadTail(int max)
    {
        private readonly StringBuilder head = new();
        private readonly StringBuilder tail = new();
        private long cut;

        public long Length => head.Length + cut + tail.Length;

        public void Append(string piece)
        {
            int room = max / 2 - head.Length;
            if (room > 0) {
                head.Append(piece.AsSpan(0, Math.Min(room, piece.Length)));
                piece = piece[Math.Min(room, piece.Length)..];
            }
            tail.Append(piece);
            // Dropped in bulk, so a long run doesn't move the text on every line.
            if (tail.Length > max) {
                int drop = tail.Length - max / 2;
                tail.Remove(0, drop);
                cut += drop;
            }
        }

        public override string ToString()
        {
            if (cut == 0 && tail.Length <= max / 2)
                return head.ToString() + tail;
            // The kept end starts on a whole line.
            int over = tail.Length - max / 2;
            int start = over > 0 ? over : 0;
            int line = tail.ToString(start, tail.Length - start).IndexOf('\n');
            if (line >= 0 && line < 200)
                start += line + 1;
            long dropped = cut + start;
            return head + $"\n… (output cut: {dropped} characters) …\n" + tail.ToString(start, tail.Length - start);
        }
    }

    // The folder the shell wrote down (empty when it never got there), and the file gone.
    // A box says where its paths are on the host (null: only in the box, so unknown).
    private static void ReadWhere(string file, out string? folder, ISandbox? sandbox = null)
    {
        folder = null;
        try {
            string written = File.ReadAllText(file).Trim();
            if (written.Length > 0 && sandbox != null)
                written = sandbox.ToHost(written) ?? "";
            if (written.Length > 0)
                folder = Path.TrimEndingDirectorySeparator(OperatingSystem.IsWindows() ? Path.GetFullPath(written) : written);
        }
        catch (IOException) { }
        try {
            File.Delete(file);
        }
        catch (IOException) { }
    }
}
