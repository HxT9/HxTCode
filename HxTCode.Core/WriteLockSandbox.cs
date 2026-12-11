using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HxTCode;

// Windows' own box: the command runs with a write-restricted copy of the user's login. It reads what the user
// can read, but changes only what is also granted to the project's own "box SID": the project, its temp
// folder, and the folders let in to change. Admin rights and privileges are dropped. (Windows' stronger boxes,
// AppContainers, can't run git: they can't open nul.) The project's grant stays once given (as do the folders
// in the settings); other folders are given for the command and taken back when it ends, or, if HxTCode
// ended first, when the next one starts: the ledger lists what is still given.
[SupportedOSPlatform("windows")]
public sealed partial class WriteLockSandbox(SandboxRules rules, string ledger) : ISandbox
{
    private static readonly object Gate = new();
    // What this HxTCode gave for a while, and how many commands use it.
    private static readonly Dictionary<(string Sid, string Path, bool Write), int> Lent = [];
    private static bool cleaned;

    // The project's box SID, made up from its path (a SID no account has).
    public static SecurityIdentifier BoxSid(string project)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToLowerInvariant()));
        uint Part(int i) => BitConverter.ToUInt32(hash, i * 4) % 1_000_000_000;
        return new SecurityIdentifier($"S-1-5-21-{Part(0)}-{Part(1)}-{Part(2)}-{1000 + Part(3) % 1_000_000}");
    }

    // Git Bash's Unix layer shares memory with every Git Bash of the user, which a restricted login may not
    // write: it won't start. cmd does.
    public ShellProgram? Shell => ShellProgram.Cmd;

    public string Where => "cmd.exe, in the sandbox (not bash: use dir, type, findstr, where; chain with &&). " +
        "It can't change files outside the project, except in folders listed in outside_write.";

    public Process Start(ProcessStartInfo start, IReadOnlyList<string> files, Action<Process> ready, Action<string?> line, out Task output)
    {
        CleanUp(ledger);
        SecurityIdentifier sid = BoxSid(rules.Project);
        var lent = new List<(string Sid, string Path, bool Write)>();
        try {
            Keep(sid, rules.Project, write: true);
            foreach (string folder in rules.FixedWrite ?? [])
                Keep(sid, folder, write: true);
            foreach (string path in rules.Write.Concat(files))
                lent.Add(Lend(sid, path, write: true, ledger));

            // Its own temp folder: the user's can't be written.
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ledger))!, "sandbox-temp", sid.Value);
            Directory.CreateDirectory(temp);
            Keep(sid, temp, write: true);
            var environment = new SortedDictionary<string, string?>(start.Environment, StringComparer.OrdinalIgnoreCase) {
                ["TEMP"] = temp,
                ["TMP"] = temp,
            };
            string commandLine = Quote(start.FileName) + " " +
                (start.Arguments.Length > 0 ? start.Arguments : string.Join(" ", start.ArgumentList.Select(Quote)));
            var (process, exited, read) = Launch(sid, commandLine, start.WorkingDirectory, environment, ready, line);
            output = read;
            Task.WhenAll(exited, read).ContinueWith(_ => GiveBack(lent, ledger), TaskScheduler.Default);
            return process;
        }
        catch {
            GiveBack(lent, ledger);
            throw;
        }
    }

    // Gives `sid` the path for good, unless it has it already.
    private static void Keep(SecurityIdentifier sid, string path, bool write)
    {
        lock (Gate)
            Grant(sid, path, write);
    }

    // Gives `sid` the path until GiveBack, noting it in the ledger.
    private static (string, string, bool) Lend(SecurityIdentifier sid, string path, bool write, string ledger)
    {
        var key = (sid.Value, Path.GetFullPath(path), write);
        lock (Gate) {
            if (Lent.TryGetValue(key, out int users)) {
                Lent[key] = users + 1;
                return key;
            }
            if (!Grant(sid, key.Item2, write))
                // It had it already, for good: nothing to give back.
                return ("", "", false);
            Lent[key] = 1;
            Note(ledger, key);
        }
        return key;
    }

    private static void GiveBack(List<(string Sid, string Path, bool Write)> lent, string ledger)
    {
        lock (Gate)
            foreach (var key in lent) {
                if (key.Sid.Length == 0 || !Lent.TryGetValue(key, out int users))
                    continue;
                if (users > 1) {
                    Lent[key] = users - 1;
                    continue;
                }
                Lent.Remove(key);
                Revoke(new SecurityIdentifier(key.Sid), key.Path, key.Write);
                Forget(ledger, key);
            }
        lent.Clear();
    }

    private static FileSystemRights Rights(bool write) =>
        (write ? FileSystemRights.Modify : FileSystemRights.ReadAndExecute) | FileSystemRights.Synchronize;

    private static FileSystemAccessRule Rule(SecurityIdentifier sid, bool folder, bool write) =>
        new(sid, Rights(write), folder ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None,
            PropagationFlags.None, AccessControlType.Allow);

    // False when it had it already (or the path isn't there).
    private static bool Grant(SecurityIdentifier sid, string path, bool write)
    {
        try {
            bool folder = Directory.Exists(path);
            if (!folder && !File.Exists(path))
                return false;
            FileSystemSecurity acl = folder ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
                : new FileInfo(path).GetAccessControl(AccessControlSections.Access);
            if (acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>().Any(r =>
                    r.IdentityReference == sid && r.AccessControlType == AccessControlType.Allow && (r.FileSystemRights & Rights(write)) == Rights(write)))
                return false;
            acl.AddAccessRule(Rule(sid, folder, write));
            Set(path, folder, acl);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException) {
            throw new IOException($"Couldn't let the sandbox into {path}: {e.Message}", e);
        }
    }

    private static void Revoke(SecurityIdentifier sid, string path, bool write)
    {
        try {
            bool folder = Directory.Exists(path);
            if (!folder && !File.Exists(path))
                return;
            FileSystemSecurity acl = folder ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
                : new FileInfo(path).GetAccessControl(AccessControlSections.Access);
            acl.RemoveAccessRuleSpecific(Rule(sid, folder, write));
            Set(path, folder, acl);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private static void Set(string path, bool folder, FileSystemSecurity acl)
    {
        if (folder)
            new DirectoryInfo(path).SetAccessControl((DirectorySecurity)acl);
        else
            new FileInfo(path).SetAccessControl((FileSecurity)acl);
    }

    // The ledger: a line per path lent, "pid, sid, 1 to change or 0 to read, path" (tab-separated).
    private static void Note(string ledger, (string Sid, string Path, bool Write) key)
    {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(ledger)!);
            File.AppendAllText(ledger, $"{Environment.ProcessId}\t{key.Sid}\t{(key.Write ? 1 : 0)}\t{key.Path}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Forget(string ledger, (string Sid, string Path, bool Write) key)
    {
        string mine = $"{Environment.ProcessId}\t{key.Sid}\t{(key.Write ? 1 : 0)}\t{key.Path}";
        Rewrite(ledger, line => line != mine);
    }

    // Once per run: what HxTCodes that ended left lent is taken back.
    private static void CleanUp(string ledger)
    {
        lock (Gate) {
            if (cleaned)
                return;
            cleaned = true;
            Rewrite(ledger, line => {
                string[] parts = line.Split('\t');
                if (parts.Length != 4 || !int.TryParse(parts[0], out int pid))
                    return false;
                if (Running(pid))
                    return true;
                Revoke(new SecurityIdentifier(parts[1]), parts[3], parts[2] == "1");
                return false;
            });
        }
    }

    private static bool Running(int pid)
    {
        try {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) {
            return false;
        }
    }

    // Keeps the ledger's lines `keep` says yes to.
    private static void Rewrite(string ledger, Func<string, bool> keep)
    {
        try {
            if (!File.Exists(ledger))
                return;
            string[] lines = File.ReadAllLines(ledger);
            string[] kept = lines.Where(l => l.Length > 0 && keep(l)).ToArray();
            if (kept.Length != lines.Length)
                File.WriteAllLines(ledger, kept);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // One argument as a program gets it back (the C runtime's rules, as .NET quotes them).
    internal static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
            return argument;
        var quoted = new StringBuilder("\"");
        for (int i = 0; ; ++i) {
            int slashes = 0;
            while (i < argument.Length && argument[i] == '\\') {
                ++slashes;
                ++i;
            }
            if (i == argument.Length) {
                quoted.Append('\\', slashes * 2);
                break;
            }
            if (argument[i] == '"')
                quoted.Append('\\', slashes * 2 + 1).Append('"');
            else
                quoted.Append('\\', slashes).Append(argument[i]);
        }
        return quoted.Append('"').ToString();
    }


    // The user's login, restricted: admin rights and privileges dropped, and writes only where the box SID
    // (or everyone, or this logon, for nul and the console) may write. What it makes is the user's and the box's.
    private static IntPtr RestrictedToken(SecurityIdentifier box)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenDuplicate | TokenQuery | TokenAssignPrimary | TokenAdjustDefault | TokenAdjustSessionId,
                out IntPtr token))
            throw new Win32Exception();
        var memory = new List<IntPtr>();
        IntPtr SidPointer(SecurityIdentifier id)
        {
            var bytes = new byte[id.BinaryLength];
            id.GetBinaryForm(bytes, 0);
            IntPtr pointer = Marshal.AllocHGlobal(bytes.Length);
            memory.Add(pointer);
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
            return pointer;
        }
        try {
            SecurityIdentifier user = WindowsIdentity.GetCurrent().User!;
            SecurityIdentifier? logon = LogonSid(token);
            var restricting = new List<SecurityIdentifier> { box, new(WellKnownSidType.WorldSid, null) };
            if (logon != null)
                restricting.Add(logon);
            SidAndAttributes[] disable = [new() { Sid = SidPointer(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)) }];
            SidAndAttributes[] restrict = restricting.Select(s => new SidAndAttributes { Sid = SidPointer(s) }).ToArray();
            if (!CreateRestrictedToken(token, DisableMaxPrivilege | WriteRestricted, disable.Length, disable, 0, IntPtr.Zero,
                    restrict.Length, restrict, out IntPtr restricted))
                throw new Win32Exception();

            var acl = new RawAcl(GenericAcl.AclRevision, 4);
            var owners = new List<SecurityIdentifier> { user, new(WellKnownSidType.LocalSystemSid, null), box };
            if (logon != null)
                owners.Add(logon);
            foreach (SecurityIdentifier owner in owners)
                acl.InsertAce(acl.Count, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, GenericAll, owner, false, null));
            var bytes = new byte[acl.BinaryLength];
            acl.GetBinaryForm(bytes, 0);
            IntPtr dacl = Marshal.AllocHGlobal(bytes.Length);
            memory.Add(dacl);
            Marshal.Copy(bytes, 0, dacl, bytes.Length);
            IntPtr holder = Marshal.AllocHGlobal(IntPtr.Size);
            memory.Add(holder);
            Marshal.WriteIntPtr(holder, dacl);
            if (!SetTokenInformation(restricted, TokenDefaultDacl, holder, IntPtr.Size)) {
                var error = new Win32Exception();
                CloseHandle(restricted);
                throw error;
            }
            return restricted;
        }
        finally {
            CloseHandle(token);
            foreach (IntPtr pointer in memory)
                Marshal.FreeHGlobal(pointer);
        }
    }

    // This logon's SID (the console and the desktop are its), or null.
    private static SecurityIdentifier? LogonSid(IntPtr token)
    {
        GetTokenInformation(token, TokenLogonSidClass, IntPtr.Zero, 0, out int size);
        if (size <= 0)
            return null;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try {
            if (!GetTokenInformation(token, TokenLogonSidClass, buffer, size, out _) || Marshal.ReadInt32(buffer) == 0)
                return null;
            return new SecurityIdentifier(Marshal.ReadIntPtr(buffer, IntPtr.Size));
        }
        finally {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // Starts the command with the restricted login, suspended until `ready` has the process; stdout and stderr go to one pipe.
    private static (Process Process, Task Exited, Task Read) Launch(SecurityIdentifier box, string commandLine, string folder,
        IDictionary<string, string?> environment, Action<Process> ready, Action<string?> line)
    {
        var allocated = new List<IntPtr>();
        IntPtr inRead = 0, inWrite = 0, outRead = 0, outWrite = 0, attributes = 0, token = 0;
        bool attributesReady = false;
        try {
            token = RestrictedToken(box);
            var inheritable = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), InheritHandle = 1 };
            if (!CreatePipe(out inRead, out inWrite, ref inheritable, 0) || !CreatePipe(out outRead, out outWrite, ref inheritable, 0))
                throw new Win32Exception();
            SetHandleInformation(inWrite, HandleFlagInherit, 0);
            SetHandleInformation(outRead, HandleFlagInherit, 0);
            // Its stdin is empty: nothing will ever write to it.
            CloseHandle(inWrite);
            inWrite = 0;

            IntPtr handles = Marshal.AllocHGlobal(IntPtr.Size * 2);
            allocated.Add(handles);
            Marshal.WriteIntPtr(handles, inRead);
            Marshal.WriteIntPtr(handles + IntPtr.Size, outWrite);
            IntPtr attributesSize = 0;
            InitializeProcThreadAttributeList(0, 1, 0, ref attributesSize);
            attributes = Marshal.AllocHGlobal(attributesSize);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref attributesSize))
                throw new Win32Exception();
            attributesReady = true;
            if (!UpdateProcThreadAttribute(attributes, 0, AttributeHandleList, handles, IntPtr.Size * 2, 0, 0))
                throw new Win32Exception();

            var block = new StringBuilder();
            foreach (var (name, value) in environment)
                if (value != null)
                    block.Append(name).Append('=').Append(value).Append('\0');
            block.Append('\0');
            IntPtr environmentBlock = Marshal.StringToHGlobalUni(block.ToString());
            allocated.Add(environmentBlock);

            var info = new StartupInfoEx();
            info.StartupInfo.Size = Marshal.SizeOf<StartupInfoEx>();
            info.StartupInfo.Flags = StartfUseStdHandles;
            info.StartupInfo.StdInput = inRead;
            info.StartupInfo.StdOutput = outWrite;
            info.StartupInfo.StdError = outWrite;
            info.AttributeList = attributes;
            if (!CreateProcessAsUserW(token, null, new StringBuilder(commandLine), 0, 0, true,
                    ExtendedStartupInfoPresent | CreateSuspended | CreateUnicodeEnvironment | CreateNoWindow,
                    environmentBlock, folder.Length > 0 ? folder : null, ref info, out ProcessInformation started))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            // Only the child holds the write end now: the pipe ends when it (and what it started) is done.
            CloseHandle(outWrite);
            outWrite = 0;
            CloseHandle(inRead);
            inRead = 0;

            Process process;
            try {
                process = Process.GetProcessById(started.ProcessId);
                _ = process.Handle;
                ready(process);
            }
            catch {
                TerminateProcess(started.Process, 1);
                CloseHandle(started.Thread);
                CloseHandle(started.Process);
                throw;
            }
            ResumeThread(started.Thread);
            CloseHandle(started.Thread);

            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var wait = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(started.Process, ownsHandle: true) };
            ThreadPool.RegisterWaitForSingleObject(wait, (_, _) => {
                wait.Dispose();
                exited.TrySetResult();
            }, null, Timeout.Infinite, executeOnlyOnce: true);

            var stream = new FileStream(new SafeFileHandle(outRead, ownsHandle: true), FileAccess.Read, 4096, false);
            outRead = 0;
            Task read = Task.Run(async () => {
                using var reader = new StreamReader(stream, new UTF8Encoding(false));
                while (await reader.ReadLineAsync() is { } text)
                    line(text);
            });
            return (process, exited.Task, read);
        }
        finally {
            foreach (IntPtr handle in new[] { inRead, inWrite, outRead, outWrite, token })
                if (handle != 0)
                    CloseHandle(handle);
            if (attributesReady)
                DeleteProcThreadAttributeList(attributes);
            if (attributes != 0)
                Marshal.FreeHGlobal(attributes);
            foreach (IntPtr memory in allocated)
                Marshal.FreeHGlobal(memory);
        }
    }

    private const int HandleFlagInherit = 1;
    private const int StartfUseStdHandles = 0x100;
    private const int ExtendedStartupInfoPresent = 0x80000;
    private const int CreateSuspended = 0x4;
    private const int CreateUnicodeEnvironment = 0x400;
    private const int CreateNoWindow = 0x08000000;
    private const int TokenAssignPrimary = 0x1, TokenDuplicate = 0x2, TokenQuery = 0x8, TokenAdjustDefault = 0x80, TokenAdjustSessionId = 0x100;
    private const int DisableMaxPrivilege = 0x1, WriteRestricted = 0x8;
    private const int TokenDefaultDacl = 6, TokenLogonSidClass = 28;
    private const int GenericAll = 0x10000000;
    private static readonly IntPtr AttributeHandleList = 0x20002;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public int Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved3, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CreateRestrictedToken(IntPtr token, int flags, int disableCount, SidAndAttributes[] disable,
        int deleteCount, IntPtr delete, int restrictCount, SidAndAttributes[] restrict, out IntPtr restricted);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(IntPtr token, int informationClass, IntPtr information, int length);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, IntPtr information, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out IntPtr read, out IntPtr write, ref SecurityAttributes attributes, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value, IntPtr size,
        IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string? application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, int flags, IntPtr environment, string? folder, ref StartupInfoEx info,
        out ProcessInformation started);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, int exitCode);
}
