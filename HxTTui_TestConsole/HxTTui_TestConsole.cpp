// HxTTui_TestConsole.cpp : This file contains the 'main' function. Program execution begins and ends there.
//
#include <iostream>
#include <string>
#include "..\HxTTui\HxTTui.h"
#pragma comment(lib, "HxTTui.lib")

static std::string utf8(int cp)
{
    std::string s;
    if (cp < 0x80) {
        s += static_cast<char>(cp);
    }
    else if (cp < 0x800) {
        s += static_cast<char>(0xC0 | (cp >> 6));
        s += static_cast<char>(0x80 | (cp & 0x3F));
    }
    else if (cp < 0x10000) {
        s += static_cast<char>(0xE0 | (cp >> 12));
        s += static_cast<char>(0x80 | ((cp >> 6) & 0x3F));
        s += static_cast<char>(0x80 | (cp & 0x3F));
    }
    else {
        s += static_cast<char>(0xF0 | (cp >> 18));
        s += static_cast<char>(0x80 | ((cp >> 12) & 0x3F));
        s += static_cast<char>(0x80 | ((cp >> 6) & 0x3F));
        s += static_cast<char>(0x80 | (cp & 0x3F));
    }
    return s;
}

static std::string keyName(int key)
{
    static const char* special[] = {
        "Up", "Down", "Left", "Right", "Home", "End", "PageUp", "PageDown", "Insert", "Delete",
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12"
    };
    if (key >= HXTTUI_KEY_UP && key <= HXTTUI_KEY_F12)
        return special[key - HXTTUI_KEY_UP];

    switch (key) {
    case '\r':   return "Enter";
    case '\t':   return "Tab";
    case '\b':   return "Backspace";
    case 0x1B:   return "Esc";
    case ' ':    return "Space";
    }
    if (key < 0x20)
        return "^" + std::string(1, static_cast<char>('@' + key));
    return "'" + utf8(key) + "'";
}

static std::string modifierNames(int mods)
{
    std::string s;
    if (mods & HXTTUI_MOD_CTRL)  s += "Ctrl+";
    if (mods & HXTTUI_MOD_ALT)   s += "Alt+";
    if (mods & HXTTUI_MOD_SHIFT) s += "Shift+";
    return s;
}

void on_event(const HxTTuiEvent* event, void* user_data)
{
    HxTTuiApp* app = static_cast<HxTTuiApp*>(user_data);
    std::string line;

    switch (event->type) {
    case HXTTUI_EVENT_KEY:
        line = "key    " + modifierNames(event->modifiers) + keyName(event->key);
        if (event->key == 'q' || event->key == 0x03) {  // q or Ctrl+C
            HxTTui_stop(app);
            return;
        }
        break;
    case HXTTUI_EVENT_MOUSE:
        line = "mouse  " + modifierNames(event->modifiers) + "buttons=" + std::to_string(event->key)
            + " at " + std::to_string(event->x) + "," + std::to_string(event->y);
        break;
    case HXTTUI_EVENT_RESIZE:
        line = "resize " + std::to_string(event->width) + "x" + std::to_string(event->height);
        break;
    case HXTTUI_EVENT_CLOSE:
        line = "close";
        break;
    }

    // Raw mode: \n alone does not return the carriage.
    HxTTui_write(app, (line + "\r\n").c_str());
}

int main()
{
    HxTTuiApp* HxTTui = HxTTui_create();

    if (!HxTTui)
        return 1;

    HxTTui_set_callback(HxTTui, on_event, HxTTui);

    int width = 0, height = 0;
    HxTTui_get_size(HxTTui, &width, &height);
    HxTTui_write(HxTTui, ("HxTTui test console " + std::to_string(width) + "x" + std::to_string(height)
        + " - press keys, click, resize. q or Ctrl+C to quit.\r\n").c_str());

    int result = HxTTui_run(HxTTui);
    HxTTui_destroy(HxTTui);
    return result == 0 ? 0 : 1;
}
