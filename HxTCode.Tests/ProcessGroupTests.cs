using System.Diagnostics;

namespace HxTCode.Tests;

public class ProcessGroupTests
{
    [Fact]
    public async Task KillEndsTheProcessAndWhatItStarted()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var group = new ProcessGroup();
        using var parent = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 30 127.0.0.1") {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(group.Add(parent));
        Task<string> output = parent.StandardOutput.ReadToEndAsync();
        await Task.Delay(1000);

        Assert.True(group.Kill());

        // ping holds the output open too: it only ends once ping is gone as well.
        await output.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(parent.WaitForExit(2000));
    }

    [Fact]
    public void KillSaysWhetherItCould()
    {
        using var group = new ProcessGroup();

        Assert.Equal(OperatingSystem.IsWindows(), group.Kill());
    }
}
