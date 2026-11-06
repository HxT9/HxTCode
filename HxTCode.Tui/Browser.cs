using System.ComponentModel;
using System.Diagnostics;

namespace HxTCode;

// Opens a web page in the user's browser.
public static class Browser
{
    // False when nothing could open it (then show the address instead).
    public static bool Open(string url)
    {
        try {
            ProcessStartInfo start = OperatingSystem.IsWindows() ? new(url) { UseShellExecute = true }
                : OperatingSystem.IsMacOS() ? new("open", [url])
                : new("xdg-open", [url]);
            using Process? process = Process.Start(start);
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) {
            return false;
        }
    }
}
