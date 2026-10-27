// HxTTui.cpp : Defines the exported functions for the DLL.
//
#include "HxTTui.h"
#include "TerminalFactory.h"

#include <atomic>
#include <new>

static_assert(HXTTUI_KEY_UP == Key::Up && HXTTUI_KEY_F12 == Key::F12, "HxTTuiKey out of sync with Key");
static_assert(HXTTUI_MOUSE_WHEEL_DOWN == MouseButton::WheelDown, "HxTTuiMouseButton out of sync with MouseButton");
static_assert(HXTTUI_MOD_CTRL == Modifier::Ctrl, "HxTTuiModifier out of sync with Modifier");

struct HxTTuiApp {
	std::unique_ptr<Terminal> terminal;
	TuiEventCallback callback = nullptr;
	void* userData = nullptr;
	std::atomic<bool> running{ false };
};

namespace {
	HxTTuiEvent toPublicEvent(const TerminalEvent& source)
	{
		HxTTuiEvent event{};
		switch (source.type) {
		case TerminalEventType::Key:    event.type = HXTTUI_EVENT_KEY; break;
		case TerminalEventType::Mouse:  event.type = HXTTUI_EVENT_MOUSE; break;
		case TerminalEventType::Resize: event.type = HXTTUI_EVENT_RESIZE; break;
		case TerminalEventType::Quit:   event.type = HXTTUI_EVENT_CLOSE; break;
		}
		event.key = source.key;
		event.modifiers = source.modifiers;
		event.x = source.x;
		event.y = source.y;
		event.width = source.width;
		event.height = source.height;
		return event;
	}
}

HxTTuiApp* HxTTui_create(void) {
	auto app = new (std::nothrow) HxTTuiApp;
	if (!app)
		return nullptr;

	try {
		app->terminal = createTerminal();
	}
	catch (...) {
		delete app;
		return nullptr;
	}

	if (!app->terminal->initialize()) {
		delete app;
		return nullptr;
	}

	return app;
}

void HxTTui_set_callback(HxTTuiApp* app, TuiEventCallback callback, void* user_data) {
	if (!app)
		return;

	app->callback = callback;
	app->userData = user_data;
}

int HxTTui_run(HxTTuiApp* app) {
	if (!app || app->running.exchange(true))
		return -1;

	TerminalEvent source{};
	while (app->running) {
		if (!app->terminal->readEvent(source))
			// Interrupted by HxTTui_stop, or a console error if we're still meant to be running.
			return app->running.exchange(false) ? -1 : 0;

		HxTTuiEvent event = toPublicEvent(source);
		if (app->callback)
			app->callback(&event, app->userData);

		// The window is going away: Windows kills us a few seconds after the close event.
		if (source.type == TerminalEventType::Quit)
			app->running = false;
	}

	return 0;
}

void HxTTui_stop(HxTTuiApp* app) {
	if (!app)
		return;

	// Only wake a loop that is actually running, so no stale wake-up is left behind.
	if (app->running.exchange(false))
		app->terminal->interrupt();
}

void HxTTui_destroy(HxTTuiApp* app) {
	if (!app)
		return;

	app->terminal->shutdown();
	delete app;
}

void HxTTui_write(HxTTuiApp* app, const char* text) {
	if (!app || !text)
		return;

	app->terminal->writeOutput(text);
}

void HxTTui_get_size(HxTTuiApp* app, int* width, int* height) {
	TerminalSize size{ 0, 0 };
	if (app)
		size = app->terminal->getSize();

	if (width)
		*width = size.width;
	if (height)
		*height = size.height;
}
