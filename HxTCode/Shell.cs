using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using HxTCode.Tools;

namespace HxTCode;

// A command the user ran with "!", and what came of it: the folder it ran in, and the one it ended in
// (after a cd; null when that's not known, e.g. it ran exit).
public sealed record ShellRun(string Command, string Output, int ExitCode, string Folder = "", string? EndedIn = null);

// "!command" at the prompt: run in the system shell (cmd on Windows, sh elsewhere). A cd sticks for
// the next command, as long as it stays in the project folder.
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
    // `started` gets the shell's process once it runs.
    public static async Task<ShellRun> RunAsync(string command, string folder, Action<string>? output = null,
        CancellationToken cancel = default, Action<Process>? started = null)
    {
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
        if (OperatingSystem.IsWindows()) {
            start.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            // /s keeps the command as typed between the outer quotes. Brackets keep a for or if body from
            // taking in what follows; only then, as a ")" in the command (echo (hi)) would end them early.
            // %^X% isn't expanded on this line, only when call reads it again, after the command ran.
            start.Environment.Remove("HXT_EXIT");
            string body = Regex.IsMatch(command, @"\b(for|if)\b", RegexOptions.IgnoreCase) ? $"({command})" : command;
            start.Arguments = $"/d /s /c \"{body}& call set HXT_EXIT=%^errorlevel% & cd > \"%HXT_WHERE%\" & call exit %^HXT_EXIT%\"";
        }
        else {
            start.FileName = "/bin/sh";
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(command + "\nhxt_exit=$?\npwd > \"$HXT_WHERE\"\nexit $hxt_exit");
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
        using var process = new Process { StartInfo = start };
        using var group = new ProcessGroup();
        bool grouped = false;
        process.OutputDataReceived += (_, e) => Got(e.Data);
        process.ErrorDataReceived += (_, e) => Got(e.Data);
        try {
            process.Start();
            // started first: its job (if any) takes the group's job in, as Windows nests them only that way.
            started?.Invoke(process);
            grouped = group.Add(process);
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancel);
        }
        catch (OperationCanceledException) {
            try {
                if (!grouped || !group.Kill())
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            throw;
        }

        finally {
            ReadWhere(whereFile, out endedIn);
        }

        lock (text)
            return new ShellRun(command, text.ToString(), process.ExitCode, folder, endedIn);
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
    private static void ReadWhere(string file, out string? folder)
    {
        folder = null;
        try {
            string written = File.ReadAllText(file).Trim();
            if (written.Length > 0)
                folder = Path.TrimEndingDirectorySeparator(written);
        }
        catch (IOException) { }
        try {
            File.Delete(file);
        }
        catch (IOException) { }
    }
}
