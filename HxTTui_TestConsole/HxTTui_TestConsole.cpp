// HxTTui_TestConsole.cpp : This file contains the 'main' function. Program execution begins and ends there.
//
#include <algorithm>
#include <atomic>
#include <chrono>
#include <filesystem>
#include <string>
#include <thread>
#include <vector>
#include "../HxTTui/HxTTui.h"
#ifdef _WIN32
#define NOMINMAX
#include <windows.h>
#include <shellapi.h>
#else
#include <csignal>
#include <fcntl.h>
#include <unistd.h>
#endif
#ifdef _MSC_VER
#pragma comment(lib, "HxTTui.lib")
#endif

struct Demo {
    HxTTuiApp* app = nullptr;
    long sessions = 0;
    long right = 0;
    long tabs = 0;
    long chat = 0;
    long log = 0;
    long spinner = 0;
    long progress = 0;
    long commands = 0;
    long files = 0;
    long prompt = 0;
    // Stand in for the prompt while the agent asks something: a question form, or a yes/no box.
    long form = 0;
    long confirmBox = 0;
    long confirmText = 0;
    long buttons = 0;
    long status = 0;
    long tools = 0;
    // Everything in the chat, so /clear can remove it.
    std::vector<long> chatItems;
    long long tokens = 0;
    int streaming = 0;
    std::vector<std::thread> workers;
    std::atomic<bool> quitting{ false };
};

static const char* help = " Enter: send | / commands | @ files | drag: copy | F3: questions | F5: confirm | Ctrl+C: quit";

static const int UserColor = 0x87D787;
static const int AgentColor = 0x5FAFFF;
static const long long ContextLimit = 200000;

// One answer in the chat: the plan, the streamed message and the tool call it makes.
struct Reply {
    Demo* demo;
    long todo;
    long message;
    long tool;
};

struct Chunk {
    Reply* reply;
    std::string text;
    double progress;
};

static void set_status(Demo* demo, const std::string& text)
{
    HxTTui_set_text(demo->app, demo->status, text.c_str());
}

static void log_line(Demo* demo, const std::string& text)
{
    HxTTui_append_text(demo->app, demo->log, (text + "\n").c_str());
}

// Roughly four chars a token, like most tokenizers on English text.
static void count_tokens(Demo* demo, const std::string& text)
{
    demo->tokens += static_cast<long long>(text.size() + 3) / 4;
    HxTTui_status_set_tokens(demo->app, demo->status, demo->tokens, ContextLimit);
}

static long track(Demo* demo, long panel)
{
    demo->chatItems.push_back(panel);
    return panel;
}

static void append_chunk(HxTTuiApp* app, void* user_data)
{
    Chunk* chunk = static_cast<Chunk*>(user_data);
    Reply* reply = chunk->reply;
    HxTTui_append_text(app, reply->message, chunk->text.c_str());
    HxTTui_progress_set(app, reply->demo->progress, chunk->progress);
    count_tokens(reply->demo, chunk->text);
    delete chunk;
}

static const char* sampleDiff =
    "--- a/main.cpp\n"
    "+++ b/main.cpp\n"
    "@@ -1,4 +1,4 @@\n"
    " int main()\n"
    " {\n"
    "-    return 1;\n"
    "+    return 0;\n"
    " }\n";

static void stream_done(HxTTuiApp* app, void* user_data)
{
    Reply* reply = static_cast<Reply*>(user_data);
    Demo* demo = reply->demo;

    HxTTui_todo_set_state(app, reply->todo, 1, HXTTUI_TODO_DONE);
    HxTTui_todo_set_state(app, reply->todo, 2, HXTTUI_TODO_DONE);

    // The tool call finished: closed by default, Enter or a click shows the diff.
    HxTTui_tool_set_status(app, reply->tool, HXTTUI_TOOL_DONE);
    HxTTui_tool_set_summary(app, reply->tool, "+1 -1");
    long diff = HxTTui_text_view_create(app, reply->tool);
    HxTTui_set_diff(app, diff, sampleDiff);

    if (--demo->streaming == 0) {
        HxTTui_set_visible(app, demo->spinner, 0);
        HxTTui_set_visible(app, demo->progress, 0);
    }
    delete reply;
}

// Fakes an agent streaming a markdown answer token by token from another thread.
static void stream_reply(Reply* reply, std::string prompt)
{
    Demo* demo = reply->demo;
    std::string text =
        "## Echo\n"
        "You said **" + prompt + "**. Here is `inline code`, *italics* and ~~a mistake~~.\n"
        "\n"
        "| Feature | Status | Notes |\n"
        "|---|:---:|---|\n"
        "| Tables | done | fit to the width, cells wrap when it's tight |\n"
        "| Code colors | done | cpp, cs, py, json, bash, diff... |\n"
        "| Links | done | click [the repo](https://github.com/HxT9/HxTCode) |\n"
        "\n"
        "1. Read the prompt\n"
        "2. Plan the change\n"
        "   - nested items get a hollow bullet\n"
        "   - and numbers keep their place\n"
        "3. Edit the code\n"
        "\n"
        "```cpp\n"
        "#include <cstdio>\n"
        "// say hello\n"
        "int main() { std::printf(\"hi %d\\n\", 42); return 0; }\n"
        "```\n"
        "\n"
        "- [x] wide chars: \xE4\xBD\xA0\xE5\xA5\xBD and \xF0\x9F\x98\x80 \xF0\x9F\x87\xAE\xF0\x9F\x87\xB9\n"
        "- [ ] bare links too: https://example.com\n"
        "\n"
        "---\n"
        "> quotes work too";

    size_t pos = 0;
    while (pos < text.size() && !demo->quitting) {
        // Never split a UTF-8 sequence across chunks.
        size_t end = std::min(text.size(), pos + 4);
        while (end < text.size() && (static_cast<unsigned char>(text[end]) & 0xC0) == 0x80)
            ++end;
        double progress = static_cast<double>(end) / text.size();
        HxTTui_post(demo->app, append_chunk, new Chunk{ reply, text.substr(pos, end - pos), progress });
        pos = end;
        std::this_thread::sleep_for(std::chrono::milliseconds(15));
    }
    HxTTui_post(demo->app, stream_done, reply);
}

static void add_message(Demo* demo, const char* label, int color, const std::string& text)
{
    long message = track(demo, HxTTui_message_create(demo->app, demo->chat, label, color));
    HxTTui_set_text(demo->app, message, text.c_str());
}

static void start_reply(Demo* demo, const std::string& prompt)
{
    HxTTuiApp* app = demo->app;
    Reply* reply = new Reply{ demo };

    reply->todo = track(demo, HxTTui_todo_create(app, demo->chat));
    HxTTui_todo_add(app, reply->todo, "Read the prompt", HXTTUI_TODO_DONE);
    HxTTui_todo_add(app, reply->todo, "Write the answer", HXTTUI_TODO_ACTIVE);
    HxTTui_todo_add(app, reply->todo, "Fix main.cpp", HXTTUI_TODO_PENDING);

    reply->message = track(demo, HxTTui_message_create(app, demo->chat, "agent", AgentColor));
    reply->tool = track(demo, HxTTui_tool_create(app, demo->chat, "Edit", "main.cpp"));

    HxTTui_set_visible(app, demo->spinner, 1);
    HxTTui_set_visible(app, demo->progress, 1);
    HxTTui_progress_set(app, demo->progress, 0);
    ++demo->streaming;
    demo->workers.emplace_back(stream_reply, reply, prompt);
}

static void toggle_tools(Demo* demo)
{
    if (demo->tools) {
        HxTTui_panel_destroy(demo->app, demo->tools);
        demo->tools = 0;
        return;
    }

    demo->tools = HxTTui_list_create(demo->app, demo->right);
    HxTTui_set_border(demo->app, demo->tools, 1);
    HxTTui_set_title(demo->app, demo->tools, "tools");
    HxTTui_set_size(demo->app, demo->tools, 5, 0);
    HxTTui_list_add(demo->app, demo->tools, "read_file");
    HxTTui_list_add(demo->app, demo->tools, "write_file");
    HxTTui_list_add(demo->app, demo->tools, "run_command");
}

// `panel` (the form or the yes/no box) takes the prompt's place until it's answered; 0 brings the prompt back.
static void cover_prompt(Demo* demo, long panel)
{
    HxTTuiApp* app = demo->app;
    HxTTui_set_visible(app, demo->prompt, panel == 0);
    HxTTui_set_visible(app, demo->form, panel == demo->form);
    HxTTui_set_visible(app, demo->confirmBox, panel == demo->confirmBox);
    HxTTui_set_focus(app, panel == demo->confirmBox ? demo->buttons : panel ? panel : demo->prompt);
}

static void ask(Demo* demo)
{
    HxTTuiApp* app = demo->app;
    long form = demo->form;
    add_message(demo, "agent", AgentColor, "Before I start, a couple of questions.");

    HxTTui_form_clear(app, form);
    int language = HxTTui_form_add_question(app, form, "Language", "Which language should I use?", 0);
    HxTTui_form_add_option(app, form, language, "C++");
    HxTTui_form_add_option(app, form, language, "C#");
    HxTTui_form_add_option(app, form, language, "Python");
    HxTTui_form_set_custom(app, form, language, "Other", "type an answer");

    int tests = HxTTui_form_add_question(app, form, "Tests", "Which tests should I add?", 1);
    HxTTui_form_add_option(app, form, tests, "Unit tests");
    HxTTui_form_add_option(app, form, tests, "Integration tests");
    HxTTui_form_add_option(app, form, tests, "End-to-end tests");
    HxTTui_form_set_custom(app, form, tests, "Other", "type an answer");

    cover_prompt(demo, form);
}

static const char* confirmLabels[] = { "Yes", "No", "Always" };

static void confirm(Demo* demo)
{
    add_message(demo, "agent", AgentColor, "I need to run `rm -rf build`.");
    HxTTui_set_text(demo->app, demo->confirmText, "Allow `rm -rf build`?");
    HxTTui_list_set_selected(demo->app, demo->buttons, 0);
    cover_prompt(demo, demo->confirmBox);
}

static void confirmed(Demo* demo, int index)
{
    cover_prompt(demo, 0);
    add_message(demo, "you", UserColor, confirmLabels[std::clamp(index, 0, 2)]);
}

static void clear_chat(Demo* demo)
{
    for (long item : demo->chatItems)
        HxTTui_panel_destroy(demo->app, item);
    demo->chatItems.clear();
    demo->tokens = 0;
    HxTTui_status_set_tokens(demo->app, demo->status, 0, ContextLimit);
    HxTTui_toast(demo->app, "Chat cleared", 2000, HXTTUI_COLOR_DEFAULT);
}

// Only web links, and never through a shell: the URL comes from model output.
static void open_link(const std::string& url)
{
    if (url.rfind("https://", 0) != 0 && url.rfind("http://", 0) != 0)
        return;
#ifdef _WIN32
    ShellExecuteA(nullptr, "open", url.c_str(), nullptr, nullptr, SW_SHOWNORMAL);
#else
    if (fork() == 0) {
        int null = open("/dev/null", O_RDWR);
        dup2(null, 0);
        dup2(null, 1);
        dup2(null, 2);
#ifdef __APPLE__
        execlp("open", "open", url.c_str(), static_cast<char*>(nullptr));
#else
        execlp("xdg-open", "xdg-open", url.c_str(), static_cast<char*>(nullptr));
#endif
        _exit(127);
    }
#endif
}

// "/name" typed into the prompt. False if it isn't a command.
static bool run_command(Demo* demo, const std::string& text)
{
    if (text == "/help")
        HxTTui_toast(demo->app, help + 1, 6000, HXTTUI_COLOR_DEFAULT);
    else if (text == "/clear")
        clear_chat(demo);
    else if (text == "/questions")
        ask(demo);
    else if (text == "/confirm")
        confirm(demo);
    else if (text == "/tools")
        toggle_tools(demo);
    else if (text == "/quit")
        HxTTui_stop(demo->app);
    else
        return false;
    return true;
}

// Project files for "@": a few levels deep, build output and dot folders left out.
static void list_files(Demo* demo)
{
    namespace fs = std::filesystem;
    std::error_code error;
    fs::path base = fs::current_path(error);
    int added = 0;
    for (auto it = fs::recursive_directory_iterator(base, fs::directory_options::skip_permission_denied, error);
        it != fs::recursive_directory_iterator() && added < 300; it.increment(error)) {
        if (error)
            break;
        std::string name = it->path().filename().string();
        bool skipped = name.empty() || name[0] == '.' || name == "x64" || name == "build" || name == "Debug"
            || name == "Release" || name == "node_modules" || name == "bin" || name == "obj";
        if (it->is_directory(error)) {
            if (skipped || it.depth() >= 2)
                it.disable_recursion_pending();
            continue;
        }
        if (skipped)
            continue;
        std::string relative = fs::relative(it->path(), base, error).generic_string();
        HxTTui_completer_add(demo->app, demo->files, relative.c_str(), nullptr);
        ++added;
    }
}

void on_event(const HxTTuiEvent* event, void* user_data)
{
    Demo* demo = static_cast<Demo*>(user_data);
    HxTTuiApp* app = demo->app;

    switch (event->type) {
    case HXTTUI_EVENT_SUBMIT: {
        std::string text = event->text;
        if (event->handle == demo->form) {
            cover_prompt(demo, 0);
            add_message(demo, "you", UserColor, text);
            break;
        }
        if (text[0] == '/' && run_command(demo, text)) {
            log_line(demo, "command: " + text);
            break;
        }
        add_message(demo, "you", UserColor, text);
        count_tokens(demo, text);
        start_reply(demo, text);
        log_line(demo, "sent: " + text);
        break;
    }
    case HXTTUI_EVENT_SELECT:
        if (event->handle == demo->tabs) {
            HxTTui_set_visible(app, demo->chat, event->index == 0);
            HxTTui_set_visible(app, demo->log, event->index == 1);
        }
        else if (event->handle == demo->sessions) {
            HxTTui_status_set_right(app, demo->status, ("session " + std::to_string(event->index + 1)).c_str());
        }
        break;
    case HXTTUI_EVENT_ACTIVATE:
        if (event->handle == demo->buttons) {
            confirmed(demo, event->index);
        }
        else if (event->handle == demo->sessions) {
            add_message(demo, "system", 0x808080, "*switched to session " + std::to_string(event->index + 1) + "*");
        }
        break;
    case HXTTUI_EVENT_CANCEL:
        cover_prompt(demo, 0);
        add_message(demo, "you", UserColor, "*skipped the questions*");
        break;
    case HXTTUI_EVENT_TOGGLE:
        log_line(demo, std::string("tool output ") + (event->index ? "opened" : "closed"));
        break;
    case HXTTUI_EVENT_LINK:
        HxTTui_toast(app, (std::string("Opening ") + event->text).c_str(), 3000, HXTTUI_COLOR_DEFAULT);
        open_link(event->text);
        break;
    case HXTTUI_EVENT_QUERY:
        log_line(demo, std::string("completing: ") + event->text);
        break;
    case HXTTUI_EVENT_KEY:
        if (event->key == 0x03)  // Ctrl+C
            HxTTui_stop(app);
        else if (event->key == 0x1B && event->handle == demo->buttons)  // Esc on the yes/no box: No
            confirmed(demo, 1);
        else if (event->key == 0x0E) {  // Ctrl+N
            int count = HxTTui_list_count(app, demo->sessions);
            HxTTui_list_add(app, demo->sessions, ("session " + std::to_string(count + 1)).c_str());
        }
        else if (event->key == HXTTUI_KEY_F2)
            toggle_tools(demo);
        else if (event->key == HXTTUI_KEY_F3)
            ask(demo);
        else if (event->key == HXTTUI_KEY_F5)
            confirm(demo);
        break;
    case HXTTUI_EVENT_COPY:
        HxTTui_toast(app, ("Copied " + std::to_string(std::string(event->text).size()) + " bytes").c_str(), 2000, 0x87D787);
        break;
    default:
        break;
    }
}

int main()
{
#ifndef _WIN32
    // Link openers are started and never waited for.
    std::signal(SIGCHLD, SIG_IGN);
#endif
    Demo demo;
    demo.app = HxTTui_create();

    if (!demo.app)
        return 1;

    HxTTuiApp* app = demo.app;
    long root = HxTTui_root(app);
    HxTTui_set_direction(app, root, HXTTUI_LAYOUT_ROW);

    demo.sessions = HxTTui_list_create(app, root);
    HxTTui_set_border(app, demo.sessions, 1);
    HxTTui_set_title(app, demo.sessions, "sessions");
    HxTTui_set_size(app, demo.sessions, 22, 0);
    for (int i = 1; i <= 3; ++i)
        HxTTui_list_add(app, demo.sessions, ("session " + std::to_string(i)).c_str());

    demo.right = HxTTui_panel_create(app, root, HXTTUI_LAYOUT_COLUMN);

    demo.tabs = HxTTui_tabs_create(app, demo.right);
    HxTTui_set_size(app, demo.tabs, 1, 0);
    HxTTui_list_add(app, demo.tabs, "chat");
    HxTTui_list_add(app, demo.tabs, "log");

    demo.chat = HxTTui_scroll_view_create(app, demo.right);
    HxTTui_set_border(app, demo.chat, 1);
    HxTTui_set_title(app, demo.chat, "HxTCode");
    HxTTui_scroll_view_set_gap(app, demo.chat, 1);
    add_message(&demo, "HxTCode", AgentColor,
        "# Welcome\nType something and press **Enter**. Type `/` for commands and `@` for files.");

    demo.log = HxTTui_text_view_create(app, demo.right);
    HxTTui_set_border(app, demo.log, 1);
    HxTTui_set_title(app, demo.log, "log");
    HxTTui_set_visible(app, demo.log, 0);

    demo.spinner = HxTTui_spinner_create(app, demo.right);
    HxTTui_set_size(app, demo.spinner, 1, 0);
    HxTTui_set_text(app, demo.spinner, "thinking...");
    HxTTui_set_visible(app, demo.spinner, 0);

    demo.progress = HxTTui_progress_create(app, demo.right);
    HxTTui_set_size(app, demo.progress, 1, 0);
    HxTTui_set_text(app, demo.progress, "streaming");
    HxTTui_set_visible(app, demo.progress, 0);

    // The pop-ups sit right above the prompt.
    demo.commands = HxTTui_completer_create(app, demo.right, '/', 1);
    HxTTui_completer_set_submit(app, demo.commands, 1);
    HxTTui_completer_add(app, demo.commands, "help", "Show the keys");
    HxTTui_completer_add(app, demo.commands, "clear", "Clear the chat");
    HxTTui_completer_add(app, demo.commands, "questions", "Ask a couple of questions (F3)");
    HxTTui_completer_add(app, demo.commands, "confirm", "Ask for permission (F5)");
    HxTTui_completer_add(app, demo.commands, "tools", "Show or hide the tool list (F2)");
    HxTTui_completer_add(app, demo.commands, "quit", "Leave (Ctrl+C)");
    demo.files = HxTTui_completer_create(app, demo.right, '@', 0);
    list_files(&demo);

    demo.prompt = HxTTui_text_area_create(app, demo.right);
    HxTTui_set_border(app, demo.prompt, 1);
    HxTTui_set_title(app, demo.prompt, "prompt");
    HxTTui_set_size(app, demo.prompt, 5, 0);
    HxTTui_completer_attach(app, demo.commands, demo.prompt);
    HxTTui_completer_attach(app, demo.files, demo.prompt);

    demo.form = HxTTui_form_create(app, demo.right);
    HxTTui_set_border(app, demo.form, 1);
    HxTTui_set_title(app, demo.form, "questions");
    HxTTui_set_size(app, demo.form, HXTTUI_SIZE_FIT, 0);
    HxTTui_set_visible(app, demo.form, 0);

    demo.confirmBox = HxTTui_panel_create(app, demo.right, HXTTUI_LAYOUT_COLUMN);
    HxTTui_set_border(app, demo.confirmBox, 1);
    HxTTui_set_title(app, demo.confirmBox, "confirm");
    HxTTui_set_size(app, demo.confirmBox, HXTTUI_SIZE_FIT, 0);
    HxTTui_set_visible(app, demo.confirmBox, 0);
    demo.confirmText = HxTTui_text_view_create(app, demo.confirmBox);
    HxTTui_set_markdown(app, demo.confirmText, 1);
    HxTTui_set_focusable(app, demo.confirmText, 0);
    HxTTui_set_size(app, demo.confirmText, HXTTUI_SIZE_FIT, 0);
    demo.buttons = HxTTui_buttons_create(app, demo.confirmBox);
    HxTTui_set_size(app, demo.buttons, 1, 0);
    for (const char* label : confirmLabels)
        HxTTui_list_add(app, demo.buttons, label);

    demo.status = HxTTui_status_create(app, demo.right);
    HxTTui_set_size(app, demo.status, 1, 0);
    HxTTui_set_colors(app, demo.status, 0x000000, 0x5FAFFF);
    HxTTui_set_text(app, demo.status, help);
    HxTTui_status_set_right(app, demo.status, "session 1");
    HxTTui_status_set_tokens(app, demo.status, 0, ContextLimit);

    HxTTui_set_focus(app, demo.prompt);
    HxTTui_set_callback(app, on_event, &demo);

    int result = HxTTui_run(app);

    demo.quitting = true;
    for (auto& worker : demo.workers)
        worker.join();

    HxTTui_destroy(app);
    return result == 0 ? 0 : 1;
}
