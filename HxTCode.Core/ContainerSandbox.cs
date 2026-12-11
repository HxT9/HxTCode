using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HxTCode;

// A container box (podman or docker): each command runs in a new container of the image, in bash, and is
// gone after. Only the project (to change) and the folders let in are mounted; on Windows a path G:\x\y
// is /g/x/y in it, elsewhere the same path.
public sealed partial class ContainerSandbox(SandboxRules rules, ContainerBox box, string engine) : ISandbox
{
    // The shell inside: plain bash, Linux paths.
    public static readonly ShellProgram InBoxShell = new("bash (container)", "bash", false, Posix: true);

    public ShellProgram? Shell => InBoxShell;

    public string Where => $"bash, in a Linux container ({box.Image}): the project is at {InBox(rules.Project)}, and other " +
        "folders are there only when listed in outside_read or outside_write" +
        (OperatingSystem.IsWindows() ? " (a Windows path like G:\\x\\y is /g/x/y in it). Windows programs don't exist there." : ".");

    // `engine` as given when it's a path to it, else found on PATH (with .exe on Windows); null when it isn't there.
    public static string? Find(string engine, Func<string, string?>? environment = null, Func<string, bool>? exists = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        exists ??= File.Exists;
        if (Path.IsPathRooted(engine))
            return exists(engine) ? engine : null;
        string[] names = OperatingSystem.IsWindows() && !engine.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? [engine + ".exe", engine] : [engine];
        foreach (string folder in (environment("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (string name in names)
                if (Path.Combine(folder.Trim('"'), name) is var candidate && exists(candidate))
                    return candidate;
        return null;
    }

    // Where a host path is in the container.
    public static string InBox(string path)
    {
        if (!OperatingSystem.IsWindows())
            return path;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.Length < 2 || full[1] != ':')
            return full.Replace('\\', '/');
        return "/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
    }

    // Where a container path is on the host; null when it's only in the container.
    public static string? FromBox(string path)
    {
        if (!OperatingSystem.IsWindows())
            return path;
        Match drive = DrivePath().Match(path.Trim());
        if (!drive.Success)
            return null;
        string rest = drive.Groups[2].Value.Replace('/', '\\');
        return char.ToUpperInvariant(drive.Groups[1].Value[0]) + ":" + (rest.Length > 0 ? rest : "\\");
    }

    [GeneratedRegex("^/([a-zA-Z])(/.*)?$")]
    private static partial Regex DrivePath();

    public string? ToHost(string path) => FromBox(path);

    // The engine's arguments to run the shell (with `shell`'s arguments) in `folder`, in a container named `name`.
    // `files`: host files the shell writes, mounted as /tmp/hxt-file0...; the first is HXT_WHERE.
    public IReadOnlyList<string> Arguments(string name, string folder, IEnumerable<string> shell, IReadOnlyList<string> files)
    {
        var args = new List<string> { "run", "--rm", "--name", name, "-w", InBox(folder) };
        if (!rules.Network)
            args.AddRange(["--network", "none"]);
        void Mount(string host, string inBox, bool write) => args.AddRange(["-v", $"{host}:{inBox}:{(write ? "rw" : "ro")}"]);
        var mounted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folderToWrite in rules.Write.Concat(rules.FixedWrite ?? []).Prepend(rules.Project))
            if (mounted.Add(InBox(folderToWrite)) && Directory.Exists(folderToWrite))
                Mount(folderToWrite, InBox(folderToWrite), true);
        foreach (string read in rules.Read.Concat(rules.FixedRead ?? []))
            if (mounted.Add(InBox(read)) && Path.Exists(read))
                Mount(read, InBox(read), false);
        for (int i = 0; i < files.Count; ++i) {
            Mount(files[i], $"/tmp/hxt-file{i}", true);
            if (i == 0)
                args.AddRange(["-e", "HXT_WHERE=/tmp/hxt-file0"]);
        }
        args.Add(box.Image);
        args.Add(InBoxShell.Path);
        args.AddRange(shell);
        return args;
    }

    public Process Start(ProcessStartInfo start, IReadOnlyList<string> files, Action<Process> ready, Action<string?> line, out Task output)
    {
        string name = "hxtcode-" + Guid.NewGuid().ToString("N")[..12];
        var args = Arguments(name, start.WorkingDirectory, start.ArgumentList.ToList(), files);
        start.FileName = engine;
        start.Arguments = "";
        start.ArgumentList.Clear();
        foreach (string arg in args)
            start.ArgumentList.Add(arg);
        // The engine's own messages stay plain.
        start.Environment.Remove("MSYS_NO_PATHCONV");
        Process process = HxTCode.Shell.Start(start, ready, line);
        output = Task.CompletedTask;
        // Stopping kills only the engine's client: the container goes too.
        _ = Task.Run(async () => {
            try {
                await process.WaitForExitAsync();
            }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { }
            Remove(name);
        });
        return process;
    }

    private void Remove(string name)
    {
        try {
            var remove = new ProcessStartInfo(engine) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (string arg in new[] { "rm", "-f", name })
                remove.ArgumentList.Add(arg);
            using Process? removing = Process.Start(remove);
            if (removing == null)
                return;
            removing.StandardOutput.ReadToEndAsync();
            removing.StandardError.ReadToEndAsync();
            removing.WaitForExit(30_000);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
