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
    long chat = 0;
    long spinner = 0;
    long prompt = 0;
    long status = 0;
    long tools = 0;
    int streaming = 0;
    std::vector<std::thread> workers;
    std::atomic<bool> quitting{ false };
};

static const char* help = " Enter: send | Shift+Enter: newline | Tab: focus | drag: copy | F2: tools | Ctrl+N: new session | Ctrl+C: quit";

struct Chunk {
    Demo* demo;
    std::string text;
};

static void append_chunk(HxTTuiApp* app, void* user_data)
{
    Chunk* chunk = static_cast<Chunk*>(user_data);
    HxTTui_append_text(app, chunk->demo->chat, chunk->text.c_str());
    delete chunk;
}

static void stream_done(HxTTuiApp* app, void* user_data)
{
    Demo* demo = static_cast<Demo*>(user_data);
    if (--demo->streaming == 0)
        HxTTui_set_visible(app, demo->spinner, 0);
}

// Fakes an agent streaming a markdown answer token by token from another thread.
static void stream_reply(Demo* demo, std::string prompt)
{
    std::string reply =
        "## Echo\n"
        "You said **" + prompt + "**, here's some `inline code` and *italics*.\n"
        "```\n"
        "int main() { return 0; }\n"
        "```\n"
        "- wide chars: \xE4\xBD\xA0\xE5\xA5\xBD" " and \xF0\x9F\x98\x80\n"
        "- > quotes work too\n"
        "> like this\n\n";

    size_t pos = 0;
    while (pos < reply.size() && !demo->quitting) {
        // Never split a UTF-8 sequence across chunks.
        size_t end = std::min(reply.size(), pos + 3);
        while (end < reply.size() && (static_cast<unsigned char>(reply[end]) & 0xC0) == 0x80)
            ++end;
        HxTTui_post(demo->app, append_chunk, new Chunk{ demo, reply.substr(pos, end - pos) });
        pos = end;
        std::this_thread::sleep_for(std::chrono::milliseconds(20));
    }
    HxTTui_post(demo->app, stream_done, demo);
}

static void set_status(Demo* demo, const std::string& text)
{
    HxTTui_set_text(demo->app, demo->status, text.c_str());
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

void on_event(const HxTTuiEvent* event, void* user_data)
{
    Demo* demo = static_cast<Demo*>(user_data);
    HxTTuiApp* app = demo->app;

    switch (event->type) {
    case HXTTUI_EVENT_SUBMIT:
        HxTTui_append_styled_text(app, demo->chat, ("> " + std::string(event->text) + "\n").c_str(),
            0x87D787, HXTTUI_COLOR_DEFAULT, HXTTUI_ATTR_BOLD);
        HxTTui_set_visible(app, demo->spinner, 1);
        ++demo->streaming;
        demo->workers.emplace_back(stream_reply, demo, std::string(event->text));
        break;
    case HXTTUI_EVENT_SELECT:
        set_status(demo, " selected item " + std::to_string(event->index) + " of panel " + std::to_string(event->handle));
        break;
    case HXTTUI_EVENT_ACTIVATE:
        if (event->handle == demo->sessions)
            HxTTui_append_styled_text(app, demo->chat, ("switched to session " + std::to_string(event->index + 1) + "\n").c_str(),
                HXTTUI_COLOR_DEFAULT, HXTTUI_COLOR_DEFAULT, HXTTUI_ATTR_ITALIC | HXTTUI_ATTR_DIM);
        else
            set_status(demo, " activated item " + std::to_string(event->index));
        break;
    case HXTTUI_EVENT_KEY:
        if (event->key == 0x03)  // Ctrl+C
            HxTTui_stop(app);
        else if (event->key == 0x0E) {  // Ctrl+N
            int count = HxTTui_list_count(app, demo->sessions);
            HxTTui_list_add(app, demo->sessions, ("session " + std::to_string(count + 1)).c_str());
        }
        else if (event->key == HXTTUI_KEY_F2)
            toggle_tools(demo);
        break;
    case HXTTUI_EVENT_RESIZE:
        set_status(demo, help);
        break;
    case HXTTUI_EVENT_COPY:
        set_status(demo, " copied " + std::to_string(std::string(event->text).size()) + " bytes to the clipboard");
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

    demo.chat = HxTTui_text_view_create(app, demo.right);
    HxTTui_set_border(app, demo.chat, 1);
    HxTTui_set_title(app, demo.chat, "HxTCode");
    HxTTui_set_markdown(app, demo.chat, 1);
    HxTTui_set_text(app, demo.chat, "# Welcome\nType something and press **Enter**.\n\n");

    demo.spinner = HxTTui_spinner_create(app, demo.right);
    HxTTui_set_size(app, demo.spinner, 1, 0);
    HxTTui_set_text(app, demo.spinner, "thinking...");
    HxTTui_set_visible(app, demo.spinner, 0);

    demo.prompt = HxTTui_text_area_create(app, demo.right);
    HxTTui_set_border(app, demo.prompt, 1);
    HxTTui_set_title(app, demo.prompt, "prompt");
    HxTTui_set_size(app, demo.prompt, 5, 0);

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
