// HxTTui_TestConsole.cpp : This file contains the 'main' function. Program execution begins and ends there.
//
#include <algorithm>
#include <atomic>
#include <chrono>
#include <string>
#include <thread>
#include <vector>
#include "../HxTTui/HxTTui.h"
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
    long prompt = 0;
    // Stand in for the prompt while the agent asks something: a question form, or a yes/no box.
    long form = 0;
    long confirmBox = 0;
    long confirmText = 0;
    long buttons = 0;
    long status = 0;
    long tools = 0;
    int streaming = 0;
    std::vector<std::thread> workers;
    std::atomic<bool> quitting{ false };
};

static const char* help = " Enter: send | Tab: focus | drag: copy | F2: tools | F3: questions | F5: confirm | Ctrl+C: quit";

static const int UserColor = 0x87D787;
static const int AgentColor = 0x5FAFFF;

struct Chunk {
    Demo* demo;
    long message;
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

static void append_chunk(HxTTuiApp* app, void* user_data)
{
    Chunk* chunk = static_cast<Chunk*>(user_data);
    HxTTui_append_text(app, chunk->message, chunk->text.c_str());
    HxTTui_progress_set(app, chunk->demo->progress, chunk->progress);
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
    Demo* demo = static_cast<Demo*>(user_data);

    // A finished tool call: closed by default, Enter or a click shows the diff.
    long tool = HxTTui_expander_create(app, demo->chat, "edit_file main.cpp  (+1 -1)");
    long diff = HxTTui_text_view_create(app, tool);
    HxTTui_set_diff(app, diff, sampleDiff);

    if (--demo->streaming == 0) {
        HxTTui_set_visible(app, demo->spinner, 0);
        HxTTui_set_visible(app, demo->progress, 0);
    }
}

// Fakes an agent streaming a markdown answer token by token from another thread.
static void stream_reply(Demo* demo, long message, std::string prompt)
{
    std::string reply =
        "## Echo\n"
        "You said **" + prompt + "**, here's some `inline code` and *italics*.\n"
        "```\n"
        "int main() { return 0; }\n"
        "```\n"
        "- wide chars: \xE4\xBD\xA0\xE5\xA5\xBD and \xF0\x9F\x98\x80 \xF0\x9F\x87\xAE\xF0\x9F\x87\xB9\n"
        "> quotes work too";

    size_t pos = 0;
    while (pos < reply.size() && !demo->quitting) {
        // Never split a UTF-8 sequence across chunks.
        size_t end = std::min(reply.size(), pos + 3);
        while (end < reply.size() && (static_cast<unsigned char>(reply[end]) & 0xC0) == 0x80)
            ++end;
        double progress = static_cast<double>(end) / reply.size();
        HxTTui_post(demo->app, append_chunk, new Chunk{ demo, message, reply.substr(pos, end - pos), progress });
        pos = end;
        std::this_thread::sleep_for(std::chrono::milliseconds(20));
    }
    HxTTui_post(demo->app, stream_done, demo);
}

static void add_message(Demo* demo, const char* label, int color, const std::string& text)
{
    long message = HxTTui_message_create(demo->app, demo->chat, label, color);
    HxTTui_set_text(demo->app, message, text.c_str());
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

void on_event(const HxTTuiEvent* event, void* user_data)
{
    Demo* demo = static_cast<Demo*>(user_data);
    HxTTuiApp* app = demo->app;

    switch (event->type) {
    case HXTTUI_EVENT_SUBMIT:
        if (event->handle == demo->form) {
            cover_prompt(demo, 0);
            add_message(demo, "you", UserColor, event->text);
            break;
        }
        add_message(demo, "you", UserColor, event->text);
        {
            long reply = HxTTui_message_create(app, demo->chat, "agent", AgentColor);
            HxTTui_set_visible(app, demo->spinner, 1);
            HxTTui_set_visible(app, demo->progress, 1);
            HxTTui_progress_set(app, demo->progress, 0);
            ++demo->streaming;
            demo->workers.emplace_back(stream_reply, demo, reply, std::string(event->text));
        }
        log_line(demo, "sent: " + std::string(event->text));
        break;
    case HXTTUI_EVENT_SELECT:
        if (event->handle == demo->tabs) {
            HxTTui_set_visible(app, demo->chat, event->index == 0);
            HxTTui_set_visible(app, demo->log, event->index == 1);
        }
        else if (event->handle != demo->buttons) {
            set_status(demo, " selected item " + std::to_string(event->index) + " of panel " + std::to_string(event->handle));
        }
        break;
    case HXTTUI_EVENT_ACTIVATE:
        if (event->handle == demo->buttons) {
            confirmed(demo, event->index);
        }
        else if (event->handle == demo->sessions) {
            add_message(demo, "system", 0x808080, "*switched to session " + std::to_string(event->index + 1) + "*");
        }
        else {
            set_status(demo, " activated item " + std::to_string(event->index));
        }
        break;
    case HXTTUI_EVENT_CANCEL:
        cover_prompt(demo, 0);
        add_message(demo, "you", UserColor, "*skipped the questions*");
        break;
    case HXTTUI_EVENT_TOGGLE:
        log_line(demo, std::string("tool output ") + (event->index ? "opened" : "closed"));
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
        set_status(demo, " copied " + std::to_string(std::string(event->text).size()) + " bytes to the clipboard");
        break;
    case HXTTUI_EVENT_RESIZE:
        set_status(demo, help);
        break;
    default:
        break;
    }
}

int main()
{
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
    add_message(&demo, "HxTCode", AgentColor, "# Welcome\nType something and press **Enter**. Try **F3** and **F5** too.");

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

    demo.prompt = HxTTui_text_area_create(app, demo.right);
    HxTTui_set_border(app, demo.prompt, 1);
    HxTTui_set_title(app, demo.prompt, "prompt");
    HxTTui_set_size(app, demo.prompt, 5, 0);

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

    demo.status = HxTTui_text_view_create(app, demo.right);
    HxTTui_set_size(app, demo.status, 1, 0);
    HxTTui_set_focusable(app, demo.status, 0);
    HxTTui_set_colors(app, demo.status, 0x000000, 0x5FAFFF);
    HxTTui_set_text(app, demo.status, help);

    HxTTui_set_focus(app, demo.prompt);
    HxTTui_set_callback(app, on_event, &demo);

    int result = HxTTui_run(app);

    demo.quitting = true;
    for (auto& worker : demo.workers)
        worker.join();

    HxTTui_destroy(app);
    return result == 0 ? 0 : 1;
}
