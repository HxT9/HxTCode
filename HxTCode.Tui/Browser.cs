using System.ComponentModel;
using System.Diagnostics;

namespace HxTCode;

// Opens a web page in the user's browser.
public static class Browser
{
    // The address of a link the model wrote, when it's a web page; else null. Windows would run
    // anything else (file:///C:/x.exe).
    public static string? WebPage(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;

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
