namespace HxTCode;

// Where HxTCode keeps its files: ~/.HxTCode (settings.json, mcp.json, the sessions). HXTCODE_HOME,
// when set, puts them all in that one folder instead, so a test run never touches the real ones.
public static class Home
{
    public static string? Variable => Environment.GetEnvironmentVariable("HXTCODE_HOME");

    public static string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string SettingsPath(string? home, string userProfile) => Path.Combine(SessionsRoot(home, userProfile), "settings.json");

    // The user's MCP servers, next to settings.json.
    public static string McpPath(string? home, string userProfile) => Path.Combine(SessionsRoot(home, userProfile), "mcp.json");

    public static string SessionsRoot(string? home, string userProfile) =>
        string.IsNullOrEmpty(home) ? Path.Combine(userProfile, ".HxTCode") : home;

    // The user's own slash commands, one <name>.md each, next to the sessions.
    public static string CommandsFolder(string? home, string userProfile) => Path.Combine(SessionsRoot(home, userProfile), "commands");

    // Settings used to live in <appData>/HxTCode: its files are copied to ~/.HxTCode, unless one of
    // the same name is already there. The old ones are left as they were.
    public static void BringOld(string? home, string userProfile, string appData)
    {
        string old = Path.Combine(appData, "HxTCode");
        if (!string.IsNullOrEmpty(home) || !Directory.Exists(old))
            return;
        string root = SessionsRoot(home, userProfile);
        foreach (string file in Directory.GetFiles(old)) {
            string to = Path.Combine(root, Path.GetFileName(file));
            if (File.Exists(to))
                continue;
            try {
                Directory.CreateDirectory(root);
                File.Copy(file, to);
            }
            catch (IOException) {
                // In use or there already: the app starts anyway.
            }
            catch (UnauthorizedAccessException) {
            }
        }
    }

    public static void BringOld() =>
        BringOld(Variable, UserProfile, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
}
