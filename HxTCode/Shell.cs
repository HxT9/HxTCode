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

    // Runs `command` with stdin closed, stdout and stderr together. `output` gets each piece as it
    // comes (on a thread pool thread). Stopping kills the command and everything it started.
    public static async Task<ShellRun> RunAsync(string command, string folder, Action<string>? output = null,
        CancellationToken cancel = default)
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

        var text = new StringBuilder();
        bool cut = false;
        void Got(string? piece)
        {
            if (piece == null)
                return;
            piece += "\n";
            lock (text) {
                if (cut)
                    return;
                if (text.Length + piece.Length > MaxOutput) {
                    piece = piece[..Math.Max(0, MaxOutput - text.Length)] + "\n… (output cut)\n";
                    cut = true;
                }
                text.Append(piece);
            }
            output?.Invoke(piece);
        }

        string? endedIn = null;
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => Got(e.Data);
        process.ErrorDataReceived += (_, e) => Got(e.Data);
        try {
            process.Start();
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancel);
        }
        catch (OperationCanceledException) {
            try {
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
