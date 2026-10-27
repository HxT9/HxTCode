// HxTTui_TestConsole.cpp : This file contains the 'main' function. Program execution begins and ends there.
//
#include <atomic>
#include <chrono>
#include <string>
#include <thread>
#include <vector>
#include "..\HxTTui\HxTTui.h"
#pragma comment(lib, "HxTTui.lib")

struct Demo {
    HxTTuiApp* app = nullptr;
    long chat = 0;
    long prompt = 0;
    long status = 0;
    std::vector<std::thread> workers;
    std::atomic<bool> quitting{ false };
};

struct Chunk {
    long view;
    std::string text;
};

static void append_chunk(HxTTuiApp* app, void* user_data)
{
    Chunk* chunk = static_cast<Chunk*>(user_data);
    HxTTui_append_text(app, chunk->view, chunk->text.c_str());
    delete chunk;
}

// Fakes an agent streaming its answer token by token from another thread.
static void stream_reply(Demo* demo, std::string prompt)
{
    std::string reply = "echo: " + prompt + "\n\n";
    for (char ch : reply) {
        if (demo->quitting)
            return;
        HxTTui_post(demo->app, append_chunk, new Chunk{ demo->chat, std::string(1, ch) });
        std::this_thread::sleep_for(std::chrono::milliseconds(15));
    }
}

void on_event(const HxTTuiEvent* event, void* user_data)
{
    Demo* demo = static_cast<Demo*>(user_data);

    switch (event->type) {
    case HXTTUI_EVENT_SUBMIT:
        HxTTui_append_text(demo->app, demo->chat, ("> " + std::string(event->text) + "\n").c_str());
        demo->workers.emplace_back(stream_reply, demo, std::string(event->text));
        break;
    case HXTTUI_EVENT_KEY:
        if (event->key == 0x03)  // Ctrl+C
            HxTTui_stop(demo->app);
        break;
    case HXTTUI_EVENT_RESIZE: {
        std::string text = " Tab: focus | PgUp/PgDn, wheel: scroll | Ctrl+C: quit | "
            + std::to_string(event->width) + "x" + std::to_string(event->height);
        HxTTui_set_text(demo->app, demo->status, text.c_str());
        break;
    }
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

    demo.chat = HxTTui_text_view_create(app, root);
    HxTTui_set_border(app, demo.chat, 1);
    HxTTui_set_title(app, demo.chat, "HxTCode");
    HxTTui_set_text(app, demo.chat, "Type something and press Enter.\n\n");

    demo.prompt = HxTTui_text_box_create(app, root);
    HxTTui_set_border(app, demo.prompt, 1);
    HxTTui_set_title(app, demo.prompt, "prompt");
    HxTTui_set_size(app, demo.prompt, 3, 0);

    demo.status = HxTTui_text_view_create(app, root);
    HxTTui_set_size(app, demo.status, 1, 0);
    HxTTui_set_focusable(app, demo.status, 0);
    HxTTui_set_colors(app, demo.status, 0x000000, 0x5FAFFF);
    HxTTui_set_text(app, demo.status, " Tab: focus | PgUp/PgDn, wheel: scroll | Ctrl+C: quit");

    HxTTui_set_focus(app, demo.prompt);
    HxTTui_set_callback(app, on_event, &demo);

    int result = HxTTui_run(app);

    demo.quitting = true;
    for (auto& worker : demo.workers)
        worker.join();

    HxTTui_destroy(app);
    return result == 0 ? 0 : 1;
}
