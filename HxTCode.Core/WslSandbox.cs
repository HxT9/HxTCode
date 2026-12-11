using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using HxTCode.Tools;

namespace HxTCode;

// Windows: each command runs in bash in a WSL distro, in bubblewrap. Everything can be read (the distro and,
// under /mnt, the Windows drives); only the project, the folders let in and the distro's ~/.cache (uv, pip...)
// can be changed. Letting a folder in is a mount, so a big one costs nothing. Windows programs (.exe) would
// run outside the box, so the way to them is shut.
public sealed partial class WslSandbox(SandboxRules rules, WslBox box, string wsl = "") : ISandbox
{
    public static readonly ShellProgram InBoxShell = new("bash (WSL)", "bash", false, Posix: true);

    public ShellProgram? Shell => InBoxShell;

    public string Where => $"bash, in Linux in WSL{(box.Distro.Length > 0 ? $" ({box.Distro})" : "")}, with bubblewrap: the project is at " +
        $"{InWsl(rules.Project)}. The Windows drives are under /mnt (G:\\x\\y is /mnt/g/x/y) and can be read; only the project " +
        "and folders listed in outside_write can be changed. Windows programs (.exe) don't run there.";

    private static string Wsl(string given) => given.Length > 0 ? given : Path.Combine(Environment.SystemDirectory, "wsl.exe");

    // Where a Windows path is in WSL.
    public static string InWsl(string path)
    {
        if (!OperatingSystem.IsWindows())
            return path;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.Length < 2 || full[1] != ':')
            return full.Replace('\\', '/');
        return "/mnt/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
    }

    // Where a WSL path is on Windows; null when it's only in the distro.
    public static string? FromWsl(string path)
    {
        if (!OperatingSystem.IsWindows())
            return path;
        Match drive = DrivePath().Match(path.Trim());
        if (!drive.Success)
            return null;
        string rest = drive.Groups[2].Value.Replace('/', '\\');
        return char.ToUpperInvariant(drive.Groups[1].Value[0]) + ":" + (rest.Length > 0 ? rest : "\\");
    }

    [GeneratedRegex("^/mnt/([a-zA-Z])(/.*)?$")]
    private static partial Regex DrivePath();

    public string? ToHost(string path) => FromWsl(path);

    // The distro to use: `wanted` when it's installed, else (none wanted) the first that isn't podman's or
    // docker's own; null when there's none.
    public static string? Pick(IEnumerable<string> installed, string wanted)
    {
        if (wanted.Trim().Length > 0)
            return installed.FirstOrDefault(d => string.Equals(d, wanted.Trim(), StringComparison.OrdinalIgnoreCase));
        return installed.FirstOrDefault(d => !d.StartsWith("podman-machine", StringComparison.OrdinalIgnoreCase)
            && !d.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase));
    }

    // wsl.exe's arguments to run the shell (with `shell`'s arguments) in `folder`, in `distro` whose home is
    // `home`. `files`: Windows files the shell writes; the first is HXT_WHERE. `run` names the pid file the
    // box is stopped by. Later mounts go on top of earlier ones.
    public IReadOnlyList<string> Arguments(string distro, string home, string folder, IEnumerable<string> shell,
        IReadOnlyList<string> files, string run = "run")
    {
        var args = new List<string> { "-d", distro, "-e", "sh", "-c",
            "echo $$ > \"/tmp/hxtcode-$1.pid\"; shift; exec bwrap \"$@\"", "sh", run,
            "--die-with-parent", "--new-session", "--unshare-pid", "--unshare-ipc" };
        if (!rules.Network)
            args.Add("--unshare-net");
        args.AddRange(["--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc", "--tmpfs", "/tmp",
            // No way out to Windows: its programs would run outside the box.
            "--tmpfs", "/run/WSL", "--unsetenv", "WSL_INTEROP"]);
        args.AddRange(["--bind", home + "/.cache", home + "/.cache"]);
        var bound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string write in rules.Write.Concat(rules.FixedWrite ?? []).Prepend(rules.Project))
            if (bound.Add(InWsl(write)))
                args.AddRange(["--bind-try", InWsl(write), InWsl(write)]);
        foreach (string file in files)
            args.AddRange(["--bind", InWsl(file), InWsl(file)]);
        if (files.Count > 0)
            args.AddRange(["--setenv", "HXT_WHERE", InWsl(files[0])]);
        args.AddRange(["--chdir", InWsl(folder), "--", InBoxShell.Path]);
        args.AddRange(shell);
        return args;
    }

    // The distro and its home, per distro asked for: found once a run (a failure is looked at again next time).
    private static readonly ConcurrentDictionary<string, (string Distro, string Home)> Found = new(StringComparer.OrdinalIgnoreCase);
    private (string Distro, string Home)? found;

    // Throws when WSL, the distro or bubblewrap isn't there, saying what the user can do.
    public void Check() => found ??= Ready();

    // The distro it runs in, once checked.
    public string? Distro => found?.Distro;

    private (string Distro, string Home) Ready()
    {
        if (Found.TryGetValue(box.Distro.Trim(), out var known))
            return known;
        string program = Wsl(wsl);
        if (!File.Exists(program))
            throw new ToolException("Commands run in WSL now, but WSL isn't installed. Ask the user to install it (wsl --install) " +
                "or to pick another sandbox in /settings.");
        string listed = Run(program, ["-l", "-q"], Encoding.Unicode).Output;
        string[] installed = listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Trim('\0', '\r', ' ')).Where(d => d.Length > 0).ToArray();
        string distro = Pick(installed, box.Distro) ?? throw new ToolException(box.Distro.Trim().Length > 0
            ? $"Commands run in WSL now, but there's no WSL distro named {box.Distro}. Ask the user to install it or to pick another one in /settings."
            : "Commands run in WSL now, but there's no WSL distro of the user's own (podman's and docker's don't count). Ask the user to " +
              "install one (wsl --install -d Ubuntu, then in it: sudo apt install bubblewrap) or to pick another sandbox in /settings.");
        var (output, code) = Run(program, ["-d", distro, "-e", "sh", "-c",
            "command -v bwrap >/dev/null 2>&1 || { echo nobwrap; exit 0; }; mkdir -p \"$HOME/.cache\"; echo \"$HOME\""], Encoding.UTF8);
        string said = output.Trim();
        if (code != 0 || said.Length == 0)
            throw new ToolException($"Commands run in WSL ({distro}) now, but it didn't start: {said}");
        if (said == "nobwrap")
            throw new ToolException($"Commands run in WSL ({distro}) now, but bubblewrap isn't installed there. Ask the user to install it " +
                "(in WSL: sudo apt install bubblewrap) or to pick another sandbox in /settings.");
        var ready = (distro, said.Split('\n')[^1].Trim());
        Found[box.Distro.Trim()] = ready;
        return ready;
    }

    private static (string Output, int Code) Run(string program, IEnumerable<string> arguments, Encoding encoding)
    {
        var start = new ProcessStartInfo(program) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = encoding, StandardErrorEncoding = encoding,
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        try {
            using Process process = Process.Start(start) ?? throw new ToolException($"Couldn't start {program}.");
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60_000)) {
                process.Kill(entireProcessTree: true);
                throw new ToolException($"{Path.GetFileName(program)} didn't answer within a minute.");
            }
            return (output.Result + errors.Result, process.ExitCode);
        }
        catch (System.ComponentModel.Win32Exception e) {
            throw new ToolException($"Couldn't start {program}: {e.Message}");
        }
    }

    public Process Start(ProcessStartInfo start, IReadOnlyList<string> files, Action<Process> ready, Action<string?> line, out Task output)
    {
        var (distro, home) = found ??= Ready();
        string run = Guid.NewGuid().ToString("N")[..12];
        var args = Arguments(distro, home, start.WorkingDirectory, start.ArgumentList.ToList(), files, run);
        string program = Wsl(wsl);
        start.FileName = program;
        start.Arguments = "";
        start.ArgumentList.Clear();
        foreach (string arg in args)
            start.ArgumentList.Add(arg);
        // The box's folder is set in it; wsl.exe itself starts anywhere.
        start.WorkingDirectory = Path.GetTempPath();
        start.Environment.Remove("MSYS_NO_PATHCONV");
        Process process = HxTCode.Shell.Start(start, ready, line);
        output = Task.CompletedTask;
        // Killing wsl.exe may leave the box running in the distro: it's stopped there too.
        _ = Task.Run(async () => {
            try {
                await process.WaitForExitAsync();
            }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { }
            try {
                Run(program, ["-d", distro, "-e", "sh", "-c",
                    $"p=/tmp/hxtcode-{run}.pid; [ -f $p ] && grep -q bwrap /proc/$(cat $p)/cmdline 2>/dev/null && kill -KILL $(cat $p); rm -f $p"],
                    Encoding.UTF8);
            }
            catch (ToolException) { }
        });
        return process;
    }
}
