using HxTCode.Telegram;

namespace HxTCode.Server;

// The Telegram bot, running with the server when the settings have a token.
internal sealed class TelegramService(SessionRegistry registry, Settings settings, ILogger<TelegramService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        TelegramOptions options = settings.Telegram;
        if (options.Users.Count == 0)
            logger.LogWarning("Telegram: no user may use the bot until Telegram.Users has their id (it tells them theirs)");
        var api = new TelegramApi(options.Token);
        using var bot = new TelegramBot(api, new RegistryHost(registry, "telegram"), options.Users,
            () => ServerRows.StartFolder(settings.Server, Environment.CurrentDirectory), message => logger.LogWarning("{Message}", message),
            memory: new ChatMemory(Path.Combine(SessionStore.DefaultRoot, "telegram-chats.json")), settings: settings,
            settingsPath: Settings.DefaultPath, commandsFolder: Home.CommandsFolder(Home.Variable, Home.UserProfile));
        await bot.ShowCommandsAsync(stopping);
        await api.RunAsync(bot.HandleAsync, message => logger.LogWarning("{Message}", message), stopping);
    }
}
