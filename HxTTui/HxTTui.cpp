// HxTTui.cpp : Defines the exported functions for the DLL.
//
#include "HxTTui.h"
#include "TerminalFactory.h"
#include "Ui.h"
#include "Utf8.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstring>
#include <mutex>
#include <new>
#include <utility>
#include <vector>

// The public C enums mirror the internal ones; compared as ints so compilers don't flag mixed-enum comparisons.
static_assert(int{ HXTTUI_KEY_UP } == int{ Key::Up } && int{ HXTTUI_KEY_F12 } == int{ Key::F12 }, "HxTTuiKey out of sync with Key");
static_assert(int{ HXTTUI_MOUSE_WHEEL_DOWN } == int{ MouseButton::WheelDown }, "HxTTuiMouseButton out of sync with MouseButton");
static_assert(int{ HXTTUI_MOD_CTRL } == int{ Modifier::Ctrl }, "HxTTuiModifier out of sync with Modifier");
static_assert(HXTTUI_COLOR_DEFAULT == DefaultColor, "HXTTUI_COLOR_DEFAULT out of sync with DefaultColor");
static_assert(int{ HXTTUI_ATTR_BOLD } == int{ Attr::Bold } && int{ HXTTUI_ATTR_UNDERLINE } == int{ Attr::Underline }
	&& int{ HXTTUI_ATTR_REVERSE } == int{ Attr::Reverse } && int{ HXTTUI_ATTR_ITALIC } == int{ Attr::Italic }
	&& int{ HXTTUI_ATTR_DIM } == int{ Attr::Dim }, "HxTTuiAttr out of sync with Attr");
static_assert(HXTTUI_MOUSE_PRESS == static_cast<int>(MouseAction::Press) && HXTTUI_MOUSE_WHEEL == static_cast<int>(MouseAction::Wheel),
	"HxTTuiMouseAction out of sync with MouseAction");

struct HxTTuiApp {
	std::unique_ptr<Terminal> terminal;
	Ui ui;
	TuiEventCallback callback = nullptr;
	void* userData = nullptr;
	std::atomic<bool> running{ false };

	std::mutex postMutex;
	std::vector<std::pair<HxTTuiPostCallback, void*>> posts;
	// Set by HxTTui_post, so run can tell a post wake-up from a console error.
	std::atomic<bool> wakePending{ false };
};

namespace {
	HxTTuiEvent toPublicEvent(const UiEvent& source)
	{
		HxTTuiEvent event{};
		event.handle = source.source;
		event.index = source.index;

		switch (source.kind) {
		case UiEvent::Kind::Submit:
			event.type = HXTTUI_EVENT_SUBMIT;
			event.text = source.text.c_str();
			return event;
		case UiEvent::Kind::Select:
			event.type = HXTTUI_EVENT_SELECT;
			return event;
		case UiEvent::Kind::Activate:
			event.type = HXTTUI_EVENT_ACTIVATE;
			return event;
		case UiEvent::Kind::Copy:
			event.type = HXTTUI_EVENT_COPY;
			event.text = source.text.c_str();
			return event;
		case UiEvent::Kind::Terminal:
			break;
		}

		const TerminalEvent& terminal = source.terminal;
		switch (terminal.type) {
		case TerminalEventType::Key:    event.type = HXTTUI_EVENT_KEY; break;
		case TerminalEventType::Mouse:  event.type = HXTTUI_EVENT_MOUSE; break;
		case TerminalEventType::Resize: event.type = HXTTUI_EVENT_RESIZE; break;
		case TerminalEventType::Quit:   event.type = HXTTUI_EVENT_CLOSE; break;
		case TerminalEventType::Tick:   break;  // never forwarded by Ui
		case TerminalEventType::Paste:
			event.type = HXTTUI_EVENT_PASTE;
			event.text = terminal.text.c_str();
			break;
		}
		event.mouse_action = static_cast<HxTTuiMouseAction>(terminal.mouse);
		event.key = terminal.key;
		event.modifiers = terminal.modifiers;
		event.x = terminal.x;
		event.y = terminal.y;
		event.width = terminal.width;
		event.height = terminal.height;
		return event;
	}

	void runPosts(HxTTuiApp* app)
	{
		std::vector<std::pair<HxTTuiPostCallback, void*>> batch;
		{
			std::lock_guard lock(app->postMutex);
			batch.swap(app->posts);
		}
		for (auto& [callback, userData] : batch)
			callback(app, userData);
	}

	int64_t nowMs()
	{
		using namespace std::chrono;
		return duration_cast<milliseconds>(steady_clock::now().time_since_epoch()).count();
	}

	void render(HxTTuiApp* app)
	{
		if (app->ui.animating())
			app->ui.tick(nowMs());
		std::string frame = app->ui.render();
		if (!frame.empty())
			app->terminal->writeOutput(frame);
	}

	template <class T>
	T* findAs(HxTTuiApp* app, long panel)
	{
		return app ? dynamic_cast<T*>(app->ui.find(panel)) : nullptr;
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

	TerminalSize size = app->terminal->getSize();
	app->ui.resize(size.width, size.height);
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

	runPosts(app);
	render(app);

	TerminalEvent source{};
	UiEvents events;
	while (app->running) {
		// Wake up on a timer only while something animates.
		int timeout = app->ui.animating() ? Spinner::FrameMs : -1;
		if (!app->terminal->readEvent(source, timeout)) {
			if (!app->running)
				return 0;
			if (!app->wakePending.exchange(false)) {
				app->running = false;
				return -1;
			}
		}
		else {
			events.clear();
			app->ui.dispatch(source, events);
			for (const UiEvent& uiEvent : events) {
				if (uiEvent.kind == UiEvent::Kind::Copy)
					app->terminal->setClipboard(uiEvent.text);
				HxTTuiEvent event = toPublicEvent(uiEvent);
				if (app->callback)
					app->callback(&event, app->userData);
			}

			// The window is going away: Windows kills us a few seconds after the close event.
			if (source.type == TerminalEventType::Quit)
				app->running = false;
		}

		runPosts(app);
		render(app);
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

	runPosts(app);
	app->terminal->shutdown();
	delete app;
}

void HxTTui_post(HxTTuiApp* app, HxTTuiPostCallback callback, void* user_data) {
	if (!app || !callback)
		return;

	{
		std::lock_guard lock(app->postMutex);
		app->posts.emplace_back(callback, user_data);
	}
	app->wakePending = true;
	app->terminal->interrupt();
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

void HxTTui_set_clipboard(HxTTuiApp* app, const char* text) {
	if (app && text)
		app->terminal->setClipboard(text);
}

long HxTTui_root(HxTTuiApp* app) {
	return app ? Ui::RootId : 0;
}

long HxTTui_panel_create(HxTTuiApp* app, long parent, HxTTuiDirection direction) {
	if (!app)
		return 0;

	Panel* panel = app->ui.create<Panel>(parent);
	if (!panel)
		return 0;
	panel->direction = direction == HXTTUI_LAYOUT_ROW ? Direction::Row : Direction::Column;
	return panel->id();
}

long HxTTui_text_view_create(HxTTuiApp* app, long parent) {
	if (!app)
		return 0;

	TextView* view = app->ui.create<TextView>(parent);
	return view ? view->id() : 0;
}

long HxTTui_text_box_create(HxTTuiApp* app, long parent) {
	if (!app)
		return 0;

	TextBox* box = app->ui.create<TextBox>(parent);
	return box ? box->id() : 0;
}

long HxTTui_text_area_create(HxTTuiApp* app, long parent) {
	if (!app)
		return 0;

	TextArea* area = app->ui.create<TextArea>(parent);
	return area ? area->id() : 0;
}

long HxTTui_list_create(HxTTuiApp* app, long parent) {
	if (!app)
		return 0;

	ListView* list = app->ui.create<ListView>(parent);
	return list ? list->id() : 0;
}

long HxTTui_spinner_create(HxTTuiApp* app, long parent) {
	if (!app)
		return 0;

	Spinner* spinner = app->ui.create<Spinner>(parent);
	return spinner ? spinner->id() : 0;
}

void HxTTui_panel_destroy(HxTTuiApp* app, long panel) {
	if (app)
		app->ui.destroy(panel);
}

void HxTTui_set_direction(HxTTuiApp* app, long panel, HxTTuiDirection direction) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->direction = direction == HXTTUI_LAYOUT_ROW ? Direction::Row : Direction::Column;
		app->ui.markDirty();
	}
}

void HxTTui_set_size(HxTTuiApp* app, long panel, int fixed, int flex) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->fixedSize = fixed > 0 ? fixed : 0;
		p->flex = flex > 0 ? flex : 0;
		app->ui.markDirty();
	}
}

void HxTTui_set_border(HxTTuiApp* app, long panel, int enabled) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->border = enabled != 0;
		app->ui.markDirty();
	}
}

void HxTTui_set_title(HxTTuiApp* app, long panel, const char* title) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->title = title ? Utf8::decode(title) : std::u32string();
		app->ui.markDirty();
	}
}

void HxTTui_set_visible(HxTTuiApp* app, long panel, int visible) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->visible = visible != 0;
		app->ui.markDirty();
	}
}

void HxTTui_set_colors(HxTTuiApp* app, long panel, int fg, int bg) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->style.fg = fg;
		p->style.bg = bg;
		app->ui.markDirty();
	}
}

void HxTTui_set_focusable(HxTTuiApp* app, long panel, int focusable) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->canFocus = focusable != 0;
		if (!p->canFocus && app->ui.focus() == p)
			app->ui.setFocus(nullptr);
		app->ui.markDirty();
	}
}

void HxTTui_set_focus(HxTTuiApp* app, long panel) {
	if (!app)
		return;
	app->ui.setFocus(panel ? app->ui.find(panel) : nullptr);
}

long HxTTui_get_focus(HxTTuiApp* app) {
	Panel* focused = app ? app->ui.focus() : nullptr;
	return focused ? focused->id() : 0;
}

void HxTTui_set_text(HxTTuiApp* app, long panel, const char* text) {
	const char* value = text ? text : "";
	if (TextView* view = findAs<TextView>(app, panel))
		view->setText(value);
	else if (TextBox* box = findAs<TextBox>(app, panel))
		box->setText(value);
	else if (TextArea* area = findAs<TextArea>(app, panel))
		area->setText(value);
	else if (Spinner* spinner = findAs<Spinner>(app, panel))
		spinner->setLabel(value);
	else
		return;
	app->ui.markDirty();
}

int HxTTui_get_text(HxTTuiApp* app, long panel, char* buffer, int size) {
	std::string value;
	if (TextBox* box = findAs<TextBox>(app, panel))
		value = box->text();
	else if (TextArea* area = findAs<TextArea>(app, panel))
		value = area->text();

	if (buffer && size > 0) {
		size_t n = std::min(value.size(), static_cast<size_t>(size - 1));
		std::memcpy(buffer, value.data(), n);
		buffer[n] = '\0';
	}
	return static_cast<int>(value.size());
}

void HxTTui_append_text(HxTTuiApp* app, long panel, const char* text) {
	HxTTui_append_styled_text(app, panel, text, HXTTUI_COLOR_DEFAULT, HXTTUI_COLOR_DEFAULT, HXTTUI_ATTR_NONE);
}

void HxTTui_append_styled_text(HxTTuiApp* app, long panel, const char* text, int fg, int bg, int attrs) {
	if (!text)
		return;
	if (TextView* view = findAs<TextView>(app, panel)) {
		view->append(text, Style{ fg, bg, static_cast<uint8_t>(attrs) });
		app->ui.markDirty();
	}
}

void HxTTui_set_markdown(HxTTuiApp* app, long panel, int enabled) {
	if (TextView* view = findAs<TextView>(app, panel)) {
		view->setMarkdown(enabled != 0);
		app->ui.markDirty();
	}
}

int HxTTui_list_add(HxTTuiApp* app, long list, const char* item) {
	ListView* view = findAs<ListView>(app, list);
	if (!view)
		return -1;
	app->ui.markDirty();
	return view->addItem(item ? item : "");
}

void HxTTui_list_set(HxTTuiApp* app, long list, int index, const char* item) {
	if (ListView* view = findAs<ListView>(app, list)) {
		view->setItem(index, item ? item : "");
		app->ui.markDirty();
	}
}

void HxTTui_list_remove(HxTTuiApp* app, long list, int index) {
	if (ListView* view = findAs<ListView>(app, list)) {
		view->removeItem(index);
		app->ui.markDirty();
	}
}

void HxTTui_list_clear(HxTTuiApp* app, long list) {
	if (ListView* view = findAs<ListView>(app, list)) {
		view->clear();
		app->ui.markDirty();
	}
}

int HxTTui_list_count(HxTTuiApp* app, long list) {
	ListView* view = findAs<ListView>(app, list);
	return view ? view->count() : 0;
}

void HxTTui_list_set_selected(HxTTuiApp* app, long list, int index) {
	if (ListView* view = findAs<ListView>(app, list)) {
		view->select(index);
		app->ui.markDirty();
	}
}

int HxTTui_list_get_selected(HxTTuiApp* app, long list) {
	ListView* view = findAs<ListView>(app, list);
	return view ? view->selected() : -1;
}

void HxTTui_spinner_set_active(HxTTuiApp* app, long spinner, int active) {
	if (Spinner* view = findAs<Spinner>(app, spinner)) {
		view->setActive(active != 0);
		app->ui.markDirty();
	}
}
