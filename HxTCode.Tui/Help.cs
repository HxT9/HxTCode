namespace HxTCode;

// What /help shows: the keys, the commands (each one in Commands.All), and how to add your own.
public static class Help
{
    public static string Text()
    {
        var text = new System.Text.StringBuilder();
        text.Append("**Talking**\n");
        text.Append("- Type a message and press **Enter**. While it answers, what you send joins its next step.\n");
        text.Append("- **Esc** stops the answer. On an empty prompt it lists your messages, to go back to before one " +
            "(and undo the file changes since); twice clears the prompt.\n");
        text.Append("- **Shift+Up** brings back what you typed before.\n");
        text.Append("- `@path` attaches a file or a folder; `!command` runs a shell command (`!command &` in the background).\n");
        text.Append("- **Alt+V** pastes a copied picture (sent to the model as an image) or copied files (as `@path`s).\n");
        text.Append("- **Shift+Tab** changes what the tools may do without asking.\n");
        text.Append("- **Down** from the prompt goes to the subagents: **Enter** opens one's chat (you can write to it), " +
            "**x** twice stops it, **Esc** goes back.\n");
        text.Append("- **Ctrl+B** moves the command running now (a `!command` or the model's) to the background, as a job.\n");
        text.Append("- **Ctrl+C** copies the selection; twice with nothing selected quits.\n");

        text.Append("\n**Commands**\n");
        foreach (var (name, arguments, description, _) in Commands.All)
            text.Append($"- `/{name}{(arguments.Length > 0 ? " " + arguments : "")}`: {description}\n");

        text.Append("\n**Your own**\n");
        text.Append("- Commands: `.hxtcode/commands/<name>.md` in the project (or `~/.HxTCode/commands` for all of them), " +
            "run as `/<name>`; " +
            "`$ARGUMENTS` (or `$1`, `$2`...) in it takes what you type after the name.\n");
        text.Append("- Instructions for the model: `HXTCODE.md` in the project (`/init` writes one).");
        return text.ToString();
    }
}
