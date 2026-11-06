using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HxTCode;

// On Windows, a command and everything it starts, in a job object: Kill ends them all at once. (Process.Kill
// with the tree kills the parent first, then looks for its children among all processes: slow, very slow
// under a debugger, and the children run on meanwhile.) Elsewhere Kill does nothing and says so.
public sealed partial class ProcessGroup : IDisposable
{
    private IntPtr job;

    public ProcessGroup()
    {
        if (OperatingSystem.IsWindows())
            job = CreateJobObjectW(IntPtr.Zero, null);
    }

    // False when the process isn't in the group (not Windows, or Windows said no).
    public bool Add(Process process)
    {
        if (job == IntPtr.Zero)
            return false;
        try {
            return AssignProcessToJobObject(job, process.Handle);
        }
        catch (InvalidOperationException) {
            return false;
        }
    }

    // True when everything in the group was killed.
    public bool Kill() => job != IntPtr.Zero && TerminateJobObject(job, 1);

    public void Dispose()
    {
        if (job != IntPtr.Zero)
            CloseHandle(job);
        job = IntPtr.Zero;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(IntPtr job, uint exitCode);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
