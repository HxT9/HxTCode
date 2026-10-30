namespace HxTCode;

// Where HxTCode keeps its files. HXTCODE_HOME, when set, puts them all in that one folder
// (settings.json and the sessions), so a test run never touches the real ones.
public static class Home
{
    public static string? Variable => Environment.GetEnvironmentVariable("HXTCODE_HOME");

    public static string SettingsPath(string? home, string appData) =>
        string.IsNullOrEmpty(home) ? Path.Combine(appData, "HxTCode", "settings.json") : Path.Combine(home, "settings.json");

    public static string SessionsRoot(string? home, string userProfile) =>
        string.IsNullOrEmpty(home) ? Path.Combine(userProfile, ".HxTCode") : home;
}
