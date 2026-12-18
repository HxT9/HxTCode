using System.Diagnostics;

namespace HxTCode;

// "hxtcode --update": builds HxTCode (the native UI library, the CLI, the server) from the sources it
// was built from, into a folder of its own, then puts the new files where the running ones are.
// Windows lets a file in use be renamed, not replaced: such a file is renamed to *.hxtold first (the
// next update deletes it). So it works while HxTCode windows and the server run; they go on with the
// old version until they start again.
internal static class Updater
{
    public const string OldSuffix = ".hxtold";

    public static async Task<int> RunAsync(TextWriter output)
    {
        string here = AppContext.BaseDirectory;
        string? repo = FindRepo(here);
        string cli = repo == null ? "" : Path.Combine(repo, "HxTCode.Cli");
        string relative = repo == null ? "" : Path.GetRelativePath(cli, here);
        if (repo == null || relative.StartsWith("..") || Path.IsPathRooted(relative)) {
            output.WriteLine($"--update: HxTCode runs from {here}, not from the bin folder of its sources (with HxTCode.slnx above it).");
            return 1;
        }
        // bin\x64\Debug\net10.0
        string[] parts = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        string platform = parts.Length >= 4 ? parts[1] : "x64";
        string configuration = parts.Length >= 4 ? parts[2] : "Debug";

        if (MsBuild() is { } msbuild) {
            output.WriteLine("HxTTui (native UI library)...");
            string tui = TuiRepo(repo);
            if (await Run(msbuild, [Path.Combine(tui, "HxTTui", "HxTTui.vcxproj"), $"-p:Configuration={configuration}", $"-p:Platform={platform}",
                    "-nologo", "-v:m", "-clp:ErrorsOnly;NoSummary"], tui) != 0) {
                output.WriteLine("HxTTui: the build failed, nothing changed.");
                return 1;
            }
        }
        else
            output.WriteLine("HxTTui: no Visual Studio MSBuild found, the native library stays as it is.");

        foreach (var (project, target) in new[] { ("HxTCode.Cli", here), ("HxTCode.Server", Path.Combine(repo, "HxTCode.Server", relative)) }) {
            output.WriteLine($"{project}...");
            string staging = Path.Combine(Path.GetTempPath(), "hxtcode-update", project);
            if (await Run("dotnet", ["build", Path.Combine(repo, project, project + ".csproj"), $"-p:Platform={platform}", "-c", configuration,
                    "-o", staging, "-nologo", "-v:q", "-clp:ErrorsOnly;NoSummary"], repo) != 0) {
                output.WriteLine($"{project}: the build failed, nothing changed.");
                return 1;
            }
            int changed = Swap(staging, target);
            output.WriteLine(changed == 0 ? $"{project}: already up to date." : $"{project}: {changed} {(changed == 1 ? "file" : "files")} updated.");
        }
        output.WriteLine("Done. HxTCode windows and the server that are running keep the old version until they start again.");
        return 0;
    }

    // HxTTui's own repo: next to HxTCode's, as HxTCode.slnx and HxTCode.Tui.csproj expect it.
    public static string TuiRepo(string repo) => Path.GetFullPath(Path.Combine(repo, "..", "20261027 HxTTui"));

    // The folder with HxTCode.slnx, from `start` up.
    public static string? FindRepo(string start)
    {
        for (DirectoryInfo? at = new(start); at != null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, "HxTCode.slnx")))
                return at.FullName;
        return null;
    }

    // Puts the files of `from` in `to` (the same ones are left alone); one in use is renamed out of
    // the way first. The files changed.
    public static int Swap(string from, string to)
    {
        DeleteOld(to);
        int changed = 0;
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) {
            string dest = Path.Combine(to, Path.GetRelativePath(from, file));
            if (File.Exists(dest) && Same(file, dest))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            try {
                File.Copy(file, dest, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                File.Move(dest, $"{dest}.{Guid.NewGuid():N}{OldSuffix}");
                File.Copy(file, dest);
            }
            ++changed;
        }
        return changed;
    }

    // What earlier updates renamed; those still in use stay for the next time.
    public static void DeleteOld(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (string old in Directory.EnumerateFiles(folder, "*" + OldSuffix, SearchOption.AllDirectories))
            try {
                File.Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool Same(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length)
            return false;
        try {
            return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return false;
        }
    }

    // Its output goes to this console.
    private static async Task<int> Run(string program, string[] arguments, string folder)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = folder, UseShellExecute = false };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        try {
            using Process process = Process.Start(start)!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) {
            Console.WriteLine($"Couldn't start {program}.");
            return 1;
        }
    }

    // Visual Studio's MSBuild (dotnet can't build a .vcxproj), through vswhere.
    private static string? MsBuild()
    {
        string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere))
            return null;
        var start = new ProcessStartInfo(vswhere) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (string argument in new[] { "-latest", "-requires", "Microsoft.Component.MSBuild", "-find", @"MSBuild\**\Bin\MSBuild.exe" })
            start.ArgumentList.Add(argument);
        try {
            using Process process = Process.Start(start)!;
            string? found = process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            process.WaitForExit();
            return found != null && File.Exists(found) ? found : null;
        }
        catch (System.ComponentModel.Win32Exception) {
            return null;
        }
    }
}
