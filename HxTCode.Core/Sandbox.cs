using System.Diagnostics;
using System.Text.Json.Serialization;
using HxTCode.Tools;

namespace HxTCode;

// When the model's commands run in a sandbox: never, in the modes that run them without asking
// (Auto, Allow all), or always.
[JsonConverter(typeof(JsonStringEnumConverter<SandboxMode>))]
public enum SandboxMode { Off, Auto, Always }

// Which box: the system's own (bubblewrap on Linux, a write-lock on Windows), or a container (podman or
// docker, a Linux one on both).
[JsonConverter(typeof(JsonStringEnumConverter<SandboxKind>))]
public enum SandboxKind { Native, Container }

public static class SandboxModes
{
    // In the order of the enum, as /settings shows them.
    public static readonly string[] Names = ["Off", "In Auto and Allow all", "Always"];
    public static readonly string[] KindNames = ["Native (Windows: commands can't change files outside the project; Linux: bubblewrap)",
        "Container (podman or docker: commands run in Linux, see only the project)"];

    // Whether a command runs boxed now, in `mode`.
    public static bool Applies(SandboxMode sandbox, PermissionMode mode) =>
        sandbox == SandboxMode.Always || sandbox == SandboxMode.Auto && mode is PermissionMode.Auto or PermissionMode.AllowAll;
}

// A container box: the engine's program (podman, docker or a full path) and the image commands run in.
public sealed record ContainerBox(string Engine, string Image);

// What a boxed command may reach: the project (to change), folders to read, folders to change, and the
// network or not. Everything else outside the system's own folders is hidden. Fixed: the folders from the
// settings, always let in (Windows lets them in for good, so it isn't redone for each command).
// Container: run in that container instead of the system's own box.
public sealed record SandboxRules(string Project, IReadOnlyList<string> Read, IReadOnlyList<string> Write, bool Network,
    IReadOnlyList<string>? FixedRead = null, IReadOnlyList<string>? FixedWrite = null, ContainerBox? Container = null);

// Runs a command in a box.
public interface ISandbox
{
    // Starts the shell `start` describes, in the box. `files`: files outside it the shell must still write
    // (where it ended up). `ready` gets the process before it does anything (to put it in jobs); `line` gets
    // its stdout and stderr lines. `output` ends when all of it was read.
    Process Start(ProcessStartInfo start, IReadOnlyList<string> files, Action<Process> ready, Action<string?> line, out Task output);

    // The shell commands run in, in this box; null: the usual one.
    ShellProgram? Shell => null;

    // A path the shell wrote (where it ended up), as the host sees it; null: it's only in the box.
    string? ToHost(string path) => path;
}

public static class Sandboxes
{
    // Where Windows notes the folders it let a box into for a while.
    public static string Ledger => Path.Combine(SessionStore.DefaultRoot, "sandbox-grants.txt");

    // The box `rules` ask for: a container, or the system's own (a write-lock on Windows, bubblewrap on
    // Linux); null where there is none (macOS): there commands run as before. It throws when the box is
    // missing (no bwrap, no podman): a box was asked for.
    public static ISandbox? Create(SandboxRules rules)
    {
        if (rules.Container is { } container)
            return new ContainerSandbox(rules, container, ContainerSandbox.Find(container.Engine)
                ?? throw new ToolException($"Commands run in a container now, but {container.Engine} isn't installed or isn't on PATH. " +
                    "Ask the user to install it, or to pick another sandbox in /settings."));
        if (OperatingSystem.IsWindows())
            return new WriteLockSandbox(rules, Ledger);
        if (!OperatingSystem.IsLinux())
            return null;
        string bwrap = Bubblewrap.Find(Environment.GetEnvironmentVariable, File.Exists)
            ?? throw new ToolException("Commands run in a sandbox now, but bubblewrap (bwrap) isn't installed. " +
                "Ask the user to install it (e.g. apt install bubblewrap) or to turn the sandbox off in /settings.");
        return new Bubblewrap(rules, bwrap);
    }

    // Whether the box hides what is outside the project (so reading there is asked about). Windows' own
    // box only stops changes.
    public static bool HidesReads(SandboxKind kind) => kind == SandboxKind.Container || !OperatingSystem.IsWindows();

    // What the model is told about the box, added to run_command's description while it is on.
    public static string Description(SandboxKind kind, ContainerBox container, string project) => kind == SandboxKind.Container
        ? $" Right now commands run in a Linux container ({container.Image}), in bash: the project is at " +
          $"{ContainerSandbox.InBox(project)}, and other folders are there only when listed in outside_read or outside_write" +
          (OperatingSystem.IsWindows() ? " (a Windows path like G:\\x\\y is /g/x/y in it). Windows programs don't exist there." : ".")
        : OperatingSystem.IsWindows()
            ? " Right now commands run in a sandbox, in cmd.exe, not bash: use dir, type, findstr, where, not ls, cat, grep; " +
              "chain with &&. They can't change files outside the project, except in folders listed in outside_write."
            : " Right now commands run in a sandbox: only the project, the system's folders and folders listed in " +
              "outside_read or outside_write are there.";

    // "~/x" as the user's home folder; other paths as they are, made full.
    public static string Expand(string path, string home) =>
        Path.GetFullPath(path == "~" ? home : path.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, path[2..]) : path);
}

// Linux: bwrap, with the system's folders read-only, home and /tmp empty, the project and the allowed
// folders put back in.
public sealed class Bubblewrap(SandboxRules rules, string bwrap = "bwrap") : ISandbox
{
    // Read-only, when they are there. /run/systemd/resolve: where /etc/resolv.conf often points.
    private static readonly string[] System = ["/usr", "/bin", "/sbin", "/lib", "/lib32", "/lib64", "/etc", "/opt", "/nix", "/snap",
        "/run/systemd/resolve"];

    // HXTCODE_BWRAP first, then bwrap on PATH.
    public static string? Find(Func<string, string?> environment, Func<string, bool> exists)
    {
        if (environment("HXTCODE_BWRAP") is { Length: > 0 } given)
            return exists(given) ? given : null;
        foreach (string folder in (environment("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
            if (Path.Combine(folder, "bwrap") is var candidate && exists(candidate))
                return candidate;
        return null;
    }

    public string Program => bwrap;

    // bwrap's arguments to run `program` with `arguments` in `folder`. Later mounts go on top of earlier
    // ones: the empty home and /tmp first, then what goes back in.
    public IReadOnlyList<string> Arguments(string program, IEnumerable<string> arguments, string folder, IReadOnlyList<string> files,
        string? home)
    {
        var args = new List<string> { "--die-with-parent", "--new-session", "--unshare-pid", "--unshare-ipc" };
        if (!rules.Network)
            args.Add("--unshare-net");
        foreach (string system in System)
            args.AddRange(["--ro-bind-try", system, system]);
        args.AddRange(["--dev", "/dev", "--proc", "/proc", "--tmpfs", "/tmp"]);
        if (home is { Length: > 0 })
            args.AddRange(["--tmpfs", home]);
        foreach (string read in rules.Read.Concat(rules.FixedRead ?? []))
            args.AddRange(["--ro-bind-try", read, read]);
        foreach (string write in rules.Write.Concat(rules.FixedWrite ?? []).Prepend(rules.Project))
            args.AddRange(["--bind-try", write, write]);
        foreach (string file in files)
            args.AddRange(["--bind", file, file]);
        args.AddRange(["--chdir", folder, "--", program]);
        args.AddRange(arguments);
        return args;
    }

    public void Wrap(ProcessStartInfo start, IReadOnlyList<string> files)
    {
        var args = Arguments(start.FileName, start.ArgumentList.ToList(), start.WorkingDirectory, files,
            Environment.GetEnvironmentVariable("HOME"));
        start.FileName = bwrap;
        start.ArgumentList.Clear();
        foreach (string arg in args)
            start.ArgumentList.Add(arg);
    }

    public Process Start(ProcessStartInfo start, IReadOnlyList<string> files, Action<Process> ready, Action<string?> line, out Task output)
    {
        Wrap(start, files);
        output = Task.CompletedTask;
        return Shell.Start(start, ready, line);
    }
}
