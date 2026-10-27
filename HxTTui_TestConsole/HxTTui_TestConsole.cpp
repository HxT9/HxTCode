// HxTTui_TestConsole.cpp : This file contains the 'main' function. Program execution begins and ends there.
//
#include <iostream>
#include "..\HxTTui\HxTTui.h"
#pragma comment(lib, "HxTTui.lib")

void on_event(const HxTTuiEvent* event, void* user_data)
{
    switch (event->type) {

    }
}

int main()
{
    HxTTuiApp* HxTTui = HxTTui_create();

    if (!HxTTui)
        return 1;

    HxTTui_set_callback(HxTTui, on_event, nullptr);
}
