namespace HxTCode.Tests;

// "hxtcode --update" puts the new build where the running one is.
public sealed class UpdaterTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private string From => Path.Combine(temp.Root, "staging");
    private string To => Path.Combine(temp.Root, "bin");

    public UpdaterTests()
    {
        Directory.CreateDirectory(From);
        Directory.CreateDirectory(To);
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void NewAndChangedFilesGoInTheSameStay()
    {
        File.WriteAllText(Path.Combine(From, "a.dll"), "new a");
        File.WriteAllText(Path.Combine(From, "b.dll"), "same");
        Directory.CreateDirectory(Path.Combine(From, "runtimes"));
        File.WriteAllText(Path.Combine(From, "runtimes", "c.dll"), "c");
        File.WriteAllText(Path.Combine(To, "a.dll"), "old a");
        File.WriteAllText(Path.Combine(To, "b.dll"), "same");
        File.WriteAllText(Path.Combine(To, "mine.txt"), "kept");

        Assert.Equal(2, Updater.Swap(From, To));

        Assert.Equal("new a", File.ReadAllText(Path.Combine(To, "a.dll")));
        Assert.Equal("c", File.ReadAllText(Path.Combine(To, "runtimes", "c.dll")));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(To, "mine.txt")));
        Assert.Equal(0, Updater.Swap(From, To));
    }

    // A running program's files can be renamed, not written: the old one moves out of the way.
    [Fact]
    public void AFileInUseIsRenamedAndTheNextUpdateDeletesIt()
    {
        File.WriteAllText(Path.Combine(From, "HxTCode.exe"), "new");
        string running = Path.Combine(To, "HxTCode.exe");
        File.WriteAllText(running, "old");

        using (new FileStream(running, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) {
            Assert.Equal(1, Updater.Swap(From, To));
            Assert.Equal("new", File.ReadAllText(running));
            Assert.Single(Directory.GetFiles(To, "*" + Updater.OldSuffix));
        }

        Updater.DeleteOld(To);
        Assert.Empty(Directory.GetFiles(To, "*" + Updater.OldSuffix));
    }

    [Fact]
    public void TheSourcesAreFoundAboveTheProgram()
    {
        string bin = Path.Combine(temp.Root, "HxTCode.Cli", "bin", "x64", "Debug", "net10.0");
        Directory.CreateDirectory(bin);
        Assert.Null(Updater.FindRepo(bin));

        File.WriteAllText(Path.Combine(temp.Root, "HxTCode.slnx"), "<Solution />");

        Assert.Equal(Path.GetFullPath(temp.Root).TrimEnd(Path.DirectorySeparatorChar), Updater.FindRepo(bin)!.TrimEnd(Path.DirectorySeparatorChar));
    }

    // --update builds HxTTui where HxTCode.Tui takes it from: the same sibling repo.
    [Fact]
    public void TheUpdaterBuildsTheHxTTuiTheAppReferences()
    {
        string repo = Updater.FindRepo(Path.GetDirectoryName(SourceFile())!)!;
        string tui = Updater.TuiRepo(repo);
        string project = File.ReadAllText(Path.Combine(repo, "HxTCode.Tui", "HxTCode.Tui.csproj"));
        string reference = System.Text.RegularExpressions.Regex.Match(project, @"Include=""([^""]*HxTTui\.Net\.csproj)""").Groups[1].Value;

        Assert.Equal(Path.Combine(tui, "HxTTui.Net", "HxTTui.Net.csproj"), Path.GetFullPath(Path.Combine(repo, "HxTCode.Tui", reference)));
        Assert.True(File.Exists(Path.Combine(tui, "HxTTui", "HxTTui.vcxproj")));
    }

    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;
}
