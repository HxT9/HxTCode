# HxTCode

## Every interface has every feature

HxTCode has several interfaces: the CLI (TUI), the server's screen, and the Telegram bot.
A feature added to one goes in all of them, in the same change.

- A new slash command, setting, panel or action: add it to the CLI and to the Telegram bot (`HxTCode.Telegram`).
- Where a screen can't fit it, use what the interface has instead (in Telegram: buttons, one message edited in place).
- Only leave something out when it makes no sense there (`/quit` in a chat), or when it isn't safe there (API keys and tokens typed in a chat). Say why in the code.
- `TelegramBotTests.EveryCliCommandWorksFromAChat` fails when a CLI command is missing from Telegram. Don't weaken it: add the command.

## HxTTui lives in its own repo

The UI library (C++) and its .NET binding (`HxTTui.Net`) are in `..\20261027 HxTTui`, next to this repo.
`HxTCode.slnx`, `HxTCode.Tui.csproj` and `Updater.TuiRepo` point there. Build its DLL with Visual Studio or MSBuild first.
