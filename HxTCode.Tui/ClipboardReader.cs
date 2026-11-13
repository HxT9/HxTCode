using System.Runtime.InteropServices;

namespace HxTCode;

// What the clipboard holds besides what the terminal pastes itself: files copied in Explorer, or a
// picture (as PNG). Windows only; elsewhere it's always empty.
internal static partial class ClipboardReader
{
    public sealed record Content(IReadOnlyList<string> Files, byte[]? Png, string? Text);

    private const uint Dib = 8;
    private const uint UnicodeText = 13;
    private const uint Drop = 15;

    public static Content Read()
    {
        if (!OperatingSystem.IsWindows())
            return new([], null, null);
        // Another program may hold it for a moment.
        for (int tries = 0; !OpenClipboard(0); ++tries) {
            if (tries == 5)
                return new([], null, null);
            Thread.Sleep(20);
        }
        try {
            if (IsClipboardFormatAvailable(Drop))
                return new(Files(), null, null);
            uint png = RegisterClipboardFormatW("PNG");
            if (png != 0 && IsClipboardFormatAvailable(png) && Bytes(png) is { Length: > 0 } bytes)
                return new([], bytes, null);
            if (IsClipboardFormatAvailable(Dib) && Bytes(Dib) is { } dib && HxTCode.Png.TryFromDib(dib) is { } converted)
                return new([], converted, null);
            if (IsClipboardFormatAvailable(UnicodeText) && Bytes(UnicodeText) is { } text)
                return new([], null, System.Text.Encoding.Unicode.GetString(text).Split('\0')[0]);
            return new([], null, null);
        }
        finally {
            CloseClipboard();
        }
    }

    private static unsafe List<string> Files()
    {
        nint drop = GetClipboardData(Drop);
        var files = new List<string>();
        if (drop == 0)
            return files;
        uint count = DragQueryFileW(drop, 0xFFFFFFFF, null, 0);
        for (uint i = 0; i < count; ++i) {
            uint length = DragQueryFileW(drop, i, null, 0);
            char[] name = new char[length + 1];
            fixed (char* buffer = name)
                DragQueryFileW(drop, i, buffer, length + 1);
            files.Add(new string(name, 0, (int)length));
        }
        return files;
    }

    private static byte[]? Bytes(uint format)
    {
        nint handle = GetClipboardData(format);
        if (handle == 0)
            return null;
        nint data = GlobalLock(handle);
        if (data == 0)
            return null;
        try {
            var bytes = new byte[(int)GlobalSize(handle)];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally {
            GlobalUnlock(handle);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint owner);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll")]
    private static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormatW(string name);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint memory);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nuint GlobalSize(nint memory);

    [LibraryImport("shell32.dll")]
    private static unsafe partial uint DragQueryFileW(nint drop, uint index, char* file, uint length);
}
