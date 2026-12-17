// HxTTui.cpp : Defines the exported functions for the DLL.
//
#include "HxTTui.h"
#include "AgentWidgets.h"
#include "Components.h"
#include "Notify.h"
#include "TerminalFactory.h"
#include "Ui.h"
#include "Utf8.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <new>
#include <utility>
#include <vector>

// The public C enums mirror the internal ones; compared as ints so compilers don't flag mixed-enum comparisons.
static_assert(int{ HXTTUI_KEY_UP } == int{ Key::Up } && int{ HXTTUI_KEY_F12 } == int{ Key::F12 }, "HxTTuiKey out of sync with Key");
static_assert(int{ HXTTUI_MOUSE_WHEEL_DOWN } == int{ MouseButton::WheelDown }, "HxTTuiMouseButton out of sync with MouseButton");
static_assert(int{ HXTTUI_MOD_CTRL } == int{ Modifier::Ctrl }, "HxTTuiModifier out of sync with Modifier");
static_assert(int{ HXTTUI_NOTIFY_BELL } == int{ Notify::Bell } && int{ HXTTUI_NOTIFY_SYSTEM } == int{ Notify::System },
	"HxTTuiNotify out of sync with Notify");
static_assert(HXTTUI_SIZE_FIT == Panel::FitContent, "HXTTUI_SIZE_FIT out of sync with Panel::FitContent");
static_assert(HXTTUI_COLOR_DEFAULT == DefaultColor, "HXTTUI_COLOR_DEFAULT out of sync with DefaultColor");
static_assert(int{ HXTTUI_ATTR_BOLD } == int{ Attr::Bold } && int{ HXTTUI_ATTR_UNDERLINE } == int{ Attr::Underline }
	&& int{ HXTTUI_ATTR_REVERSE } == int{ Attr::Reverse } && int{ HXTTUI_ATTR_ITALIC } == int{ Attr::Italic }
	&& int{ HXTTUI_ATTR_DIM } == int{ Attr::Dim } && int{ HXTTUI_ATTR_STRIKE } == int{ Attr::Strike },
	"HxTTuiAttr out of sync with Attr");
static_assert(HXTTUI_THEME_COUNT == Theme::Count, "HxTTuiThemeColor out of sync with Theme::Slots");
static_assert(HXTTUI_EFFECT_AURORA == static_cast<int>(Effect::Aurora) && HXTTUI_EFFECT_AURORA + 1 == Effects::Count,
	"HxTTuiEffect out of sync with Effect");
static_assert(HXTTUI_TODO_DONE == static_cast<int>(TodoList::State::Done), "HxTTuiTodoState out of sync with TodoList::State");
static_assert(HXTTUI_TOOL_FAILED == static_cast<int>(ToolCard::Status::Failed), "HxTTuiToolStatus out of sync with ToolCard::Status");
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
		case UiEvent::Kind::Toggle:
			event.type = HXTTUI_EVENT_TOGGLE;
			return event;
		case UiEvent::Kind::Cancel:
			event.type = HXTTUI_EVENT_CANCEL;
			return event;
		case UiEvent::Kind::Link:
			event.type = HXTTUI_EVENT_LINK;
			event.text = source.text.c_str();
			return event;
		case UiEvent::Kind::Query:
			event.type = HXTTUI_EVENT_QUERY;
			event.text = source.text.c_str();
			return event;
		case UiEvent::Kind::Change:
			event.type = HXTTUI_EVENT_CHANGE;
			event.text = source.text.c_str();
			return event;
		case UiEvent::Kind::Paste:
			event.type = HXTTUI_EVENT_PASTE;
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
		case TerminalEventType::Focus:
			event.type = HXTTUI_EVENT_FOCUS;
			event.index = terminal.key;
			return event;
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

	// HXTTUI_TRACE=<file>: a line for each turn of the loop slower than slowMs, with where the time
	// went, to find what makes typing lag. Nothing is written when it's unset.
	struct Trace {
		using Clock = std::chrono::steady_clock;
		// HXTTUI_TRACE_MS: from how many ms a turn is written (15 if unset).
		double slowMs = 15;

		FILE* file = nullptr;
		Clock::time_point start;
		int keys = 0;
		int posts = 0;
		double dispatch = 0, app = 0, postMs = 0, write = 0;
		size_t bytes = 0;

#ifdef _MSC_VER
#pragma warning(push)
#pragma warning(disable : 4996)  // getenv and fopen: portable, and only read once
#endif
		Trace()
		{
			const char* path = std::getenv("HXTTUI_TRACE");
			if (path && *path)
				file = std::fopen(path, "a");
			if (const char* ms = std::getenv("HXTTUI_TRACE_MS"))
				slowMs = std::atof(ms);
		}
#ifdef _MSC_VER
#pragma warning(pop)
#endif
		~Trace() { if (file) std::fclose(file); }

		static double since(Clock::time_point from) { return std::chrono::duration<double, std::milli>(Clock::now() - from).count(); }
		void begin()
		{
			start = Clock::now();
			keys = posts = 0;
			dispatch = app = postMs = write = 0;
			bytes = 0;
		}
		void end(const Ui& ui)
		{
			double total = since(start);
			if (!file || total < slowMs)
				return;
			Ui::FrameTimes f = ui.frameTimes();
			std::fprintf(file, "%7.1f ms  events %d: ui %.1f app %.1f | posts %d: %.1f | layout %.1f draw %.1f diff %.1f | write %zu B: %.1f\n",
				total, keys, dispatch, app, posts, postMs, f.layout, f.draw, f.diff, bytes, write);
			std::fflush(file);
		}
	};

	void runPosts(HxTTuiApp* app, Trace* trace = nullptr)
	{
		std::vector<std::pair<HxTTuiPostCallback, void*>> batch;
		{
			std::lock_guard lock(app->postMutex);
			batch.swap(app->posts);
		}
		Trace::Clock::time_point start = Trace::Clock::now();
		for (auto& [callback, userData] : batch)
			callback(app, userData);
		if (trace) {
			trace->posts += static_cast<int>(batch.size());
			trace->postMs += Trace::since(start);
		}
	}

	int64_t nowMs()
	{
		using namespace std::chrono;
		return duration_cast<milliseconds>(steady_clock::now().time_since_epoch()).count();
	}

	void render(HxTTuiApp* app, Trace* trace = nullptr)
	{
		if (app->ui.animating())
			app->ui.tick(nowMs());
		std::string frame = app->ui.render();
		if (!frame.empty()) {
			Trace::Clock::time_point start = Trace::Clock::now();
			app->terminal->writeOutput(frame);
			if (trace) {
				trace->bytes = frame.size();
				trace->write = Trace::since(start);
			}
		}
	}

	template <class T>
	T* findAs(HxTTuiApp* app, long panel)
	{
		T* found = app ? dynamic_cast<T*>(app->ui.find(panel)) : nullptr;
		// Any call may change what it measures: the scroll view measures it again.
		if (found)
			found->touch();
		return found;
	}

	// Copies UTF-8 into `buffer` (NUL-terminated when size > 0); returns the full length.
	int copyOut(const std::string& value, char* buffer, int size)
	{
		if (buffer && size > 0) {
			size_t n = std::min(value.size(), static_cast<size_t>(size - 1));
			std::memcpy(buffer, value.data(), n);
			buffer[n] = '\0';
		}
		return static_cast<int>(value.size());
	}

	template <class T>
	long createIn(HxTTuiApp* app, long parent)
	{
		T* panel = app ? app->ui.create<T>(parent) : nullptr;
		return panel ? panel->id() : 0;
	}
}

// Not exported: the tests run the loop on a terminal of their own.
HxTTuiApp* HxTTui_create_on(std::unique_ptr<Terminal> terminal)
{
	auto app = new (std::nothrow) HxTTuiApp;
	if (!app)
		return nullptr;

	app->terminal = std::move(terminal);
	app->ui.readClipboard = [app] { return app->terminal->getClipboard(); };

	if (!app->terminal->initialize()) {
		delete app;
		return nullptr;
	}

	TerminalSize size = app->terminal->getSize();
	app->ui.resize(size.width, size.height);
	return app;
}

HxTTuiApp* HxTTui_create(void) {
	try {
		return HxTTui_create_on(createTerminal());
	}
	catch (...) {
		return nullptr;
	}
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
	Trace trace;
	while (app->running) {
		// Wake up on a timer only while something animates.
		int timeout = app->ui.animating() ? Spinner::FrameMs : -1;
		bool got = app->terminal->readEvent(source, timeout);
		trace.begin();
		if (!got) {
			// Woken up: by a stop, by a post, or late by a post that already ran (a flag can't tell those
			// apart from an error, so the terminal says when it broke).
			if (!app->running)
				return 0;
			if (app->terminal->failed()) {
				app->running = false;
				return -1;
			}
		}
		else {
			// Keys already waiting (a paste on one line comes as a key each) are all handled before the
			// screen is drawn: a frame per key made a paste crawl in. Drawn at least every BurstMs.
			constexpr int64_t BurstMs = 50;
			int64_t start = nowMs();
			while (true) {
				events.clear();
				Trace::Clock::time_point step = Trace::Clock::now();
				app->ui.dispatch(source, events);
				trace.dispatch += Trace::since(step);
				++trace.keys;
				step = Trace::Clock::now();
				for (const UiEvent& uiEvent : events) {
					if (uiEvent.kind == UiEvent::Kind::Copy)
						app->terminal->setClipboard(uiEvent.text);
					HxTTuiEvent event = toPublicEvent(uiEvent);
					if (app->callback)
						app->callback(&event, app->userData);
				}
				trace.app += Trace::since(step);

				// The window is going away: Windows kills us a few seconds after the close event.
				if (source.type == TerminalEventType::Quit)
					app->running = false;
				if (!app->running || !app->terminal->hasPending() || nowMs() - start >= BurstMs)
					break;
				runPosts(app, &trace);
				if (!app->terminal->readEvent(source, 0))
					break;
			}
		}

		runPosts(app, &trace);
		render(app, &trace);
		trace.end(app->ui);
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

void HxTTui_notify(HxTTuiApp* app, const char* title, const char* body, int flags) {
	if (!app)
		return;

	// Between frames (this runs on the loop's thread), so it never lands inside one. A popup the system
	// showed makes the terminal's notification codes needless.
	std::string head = title ? title : "", text = body ? body : "";
	int codes = flags;
	if ((flags & HXTTUI_NOTIFY_SYSTEM) && app->terminal->popup(head, text))
		codes &= ~HXTTUI_NOTIFY_SYSTEM;
	std::string out = Notify::sequence(head, text, codes);
	if (!out.empty())
		app->terminal->writeOutput(out);
	if (flags & HXTTUI_NOTIFY_SYSTEM)
		app->terminal->flash();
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

void HxTTui_text_box_set_hidden(HxTTuiApp* app, long box, int hidden) {
	if (TextBox* view = findAs<TextBox>(app, box)) {
		view->hidden = hidden != 0;
		app->ui.markDirty();
	}
}

long HxTTui_text_area_create(HxTTuiApp* app, long parent) {
	if (!app)
		return 0;

	TextArea* area = app->ui.create<TextArea>(parent);
	return area ? area->id() : 0;
}

void HxTTui_text_area_fold_pastes(HxTTuiApp* app, long area, int lines) {
	if (TextArea* view = findAs<TextArea>(app, area))
		view->foldPastesOver = std::max(0, lines);
}

void HxTTui_text_area_insert(HxTTuiApp* app, long area, const char* text) {
	if (TextArea* view = findAs<TextArea>(app, area)) {
		view->insert(text ? text : "");
		app->ui.markDirty();
	}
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

void HxTTui_set_max_size(HxTTuiApp* app, long panel, int rows) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->maxSize = std::max(0, rows);
		app->ui.markDirty();
	}
}

void HxTTui_text_follow_tail(HxTTuiApp* app, long view, int follow) {
	if (TextView* text = findAs<TextView>(app, view)) {
		text->setFollowTail(follow != 0);
		app->ui.markDirty();
	}
}

void HxTTui_text_scrollbar(HxTTuiApp* app, long view, int enabled) {
	if (TextView* text = findAs<TextView>(app, view)) {
		text->scrollbar = enabled != 0;
		app->ui.markDirty();
	}
}

void HxTTui_set_size(HxTTuiApp* app, long panel, int fixed, int flex) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->fixedSize = fixed > 0 ? fixed : fixed == HXTTUI_SIZE_FIT ? Panel::FitContent : 0;
		p->flex = flex > 0 ? flex : 0;
		app->ui.markDirty();
	}
}

void HxTTui_set_shrink(HxTTuiApp* app, long panel, int enabled) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->shrinks = enabled != 0;
		app->ui.markDirty();
	}
}

void HxTTui_set_stars(HxTTuiApp* app, long panel, int enabled) {
	HxTTui_set_effect(app, panel, enabled ? HXTTUI_EFFECT_STARS : HXTTUI_EFFECT_NONE);
}

void HxTTui_set_effect(HxTTuiApp* app, long panel, int effect) {
	if (Panel* p = findAs<Panel>(app, panel)) {
		p->effect = effect > 0 && effect < Effects::Count ? static_cast<Effect>(effect) : Effect::None;
		app->ui.markDirty();
	}
}

void HxTTui_set_theme_color(HxTTuiApp* app, int role, int color) {
	if (app && Theme::set(role, color))
		app->ui.markDirty();
}

void HxTTui_reset_theme(HxTTuiApp* app) {
	if (app) {
		Theme::reset();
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

void HxTTui_set_shift_tab_to_app(HxTTuiApp* app, long panel, int enabled) {
	if (Panel* p = findAs<Panel>(app, panel))
		p->shiftTabToApp = enabled != 0;
}

void HxTTui_set_focus(HxTTuiApp* app, long panel) {
	if (!app)
		return;
	app->ui.setFocus(panel ? app->ui.find(panel) : nullptr);
}

void HxTTui_set_modal(HxTTuiApp* app, long panel) {
	if (!app)
		return;
	app->ui.setModal(panel ? app->ui.find(panel) : nullptr);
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
	else if (ChoiceList* choice = findAs<ChoiceList>(app, panel))
		choice->setCustomText(value);
	else if (ProgressBar* bar = findAs<ProgressBar>(app, panel))
		bar->setLabel(value);
	else if (StatusBar* status = findAs<StatusBar>(app, panel))
		status->setLeft(value);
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
	else if (ChoiceList* choice = findAs<ChoiceList>(app, panel))
		value = choice->customText();

	return copyOut(value, buffer, size);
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

void HxTTui_list_set_filterable(HxTTuiApp* app, long list, int filterable) {
	if (ListView* view = findAs<ListView>(app, list)) {
		view->filterable = filterable != 0;
		app->ui.markDirty();
	}
}

void HxTTui_spinner_set_active(HxTTuiApp* app, long spinner, int active) {
	if (Spinner* view = findAs<Spinner>(app, spinner)) {
		view->setActive(active != 0);
		app->ui.markDirty();
	}
}

long HxTTui_scroll_view_create(HxTTuiApp* app, long parent) {
	return createIn<ScrollView>(app, parent);
}

void HxTTui_scroll_view_set_gap(HxTTuiApp* app, long view, int rows) {
	if (ScrollView* scroll = findAs<ScrollView>(app, view)) {
		scroll->gap = std::max(0, rows);
		app->ui.markDirty();
	}
}

long HxTTui_message_create(HxTTuiApp* app, long parent, const char* label, int color) {
	long id = createIn<MessageView>(app, parent);
	if (MessageView* message = findAs<MessageView>(app, id)) {
		message->label = label ? Utf8::decode(label) : std::u32string();
		message->accent = color;
	}
	return id;
}

void HxTTui_message_set_mark(HxTTuiApp* app, long message, const char* mark) {
	if (MessageView* m = findAs<MessageView>(app, message)) {
		std::u32string text = mark ? Utf8::decode(mark) : std::u32string();
		m->mark = text.substr(0, 1);
		app->ui.markDirty();
	}
}

void HxTTui_expander_set_title_accent(HxTTuiApp* app, long expander, int chars, int color) {
	if (Expander* e = findAs<Expander>(app, expander)) {
		e->titleAccentChars = std::max(0, chars);
		e->titleAccent = color;
		app->ui.markDirty();
	}
}

long HxTTui_expander_create(HxTTuiApp* app, long parent, const char* title) {
	long id = createIn<Expander>(app, parent);
	if (Expander* expander = findAs<Expander>(app, id))
		expander->title = title ? Utf8::decode(title) : std::u32string();
	return id;
}

void HxTTui_expander_set_expanded(HxTTuiApp* app, long expander, int expanded) {
	if (Expander* panel = findAs<Expander>(app, expander)) {
		panel->setExpanded(expanded != 0);
		app->ui.markDirty();
	}
}

void HxTTui_expander_set_mark_color(HxTTuiApp* app, long expander, int color) {
	if (Expander* e = findAs<Expander>(app, expander)) {
		e->markColor = color;
		app->ui.markDirty();
	}
}

void HxTTui_expander_set_boxed(HxTTuiApp* app, long expander, int boxed) {
	if (Expander* e = findAs<Expander>(app, expander)) {
		e->boxed = boxed != 0;
		app->ui.markDirty();
	}
}

int HxTTui_expander_get_expanded(HxTTuiApp* app, long expander) {
	Expander* panel = findAs<Expander>(app, expander);
	return panel && panel->expanded() ? 1 : 0;
}

long HxTTui_choice_create(HxTTuiApp* app, long parent, int multi) {
	long id = createIn<ChoiceList>(app, parent);
	if (ChoiceList* choice = findAs<ChoiceList>(app, id))
		choice->multi = multi != 0;
	return id;
}

int HxTTui_choice_add(HxTTuiApp* app, long choice, const char* option) {
	ChoiceList* list = findAs<ChoiceList>(app, choice);
	if (!list)
		return -1;
	app->ui.markDirty();
	return list->addOption(option ? option : "");
}

void HxTTui_choice_clear(HxTTuiApp* app, long choice) {
	if (ChoiceList* list = findAs<ChoiceList>(app, choice)) {
		list->clearOptions();
		app->ui.markDirty();
	}
}

void HxTTui_choice_set_custom(HxTTuiApp* app, long choice, const char* label, const char* placeholder) {
	if (ChoiceList* list = findAs<ChoiceList>(app, choice)) {
		list->setCustom(label ? label : "", placeholder ? placeholder : "");
		app->ui.markDirty();
	}
}

int HxTTui_choice_get_checked(HxTTuiApp* app, long choice, int index) {
	ChoiceList* list = findAs<ChoiceList>(app, choice);
	return list && list->checked(index) ? 1 : 0;
}

void HxTTui_choice_set_checked(HxTTuiApp* app, long choice, int index, int checked) {
	if (ChoiceList* list = findAs<ChoiceList>(app, choice)) {
		list->setChecked(index, checked != 0);
		app->ui.markDirty();
	}
}

void HxTTui_choice_set_dropdown(HxTTuiApp* app, long choice, int dropdown) {
	if (ChoiceList* list = findAs<ChoiceList>(app, choice)) {
		list->setOpen(false);
		list->dropdown = dropdown != 0;
		app->ui.markDirty();
	}
}

void HxTTui_choice_set_filterable(HxTTuiApp* app, long choice, int filterable) {
	if (ChoiceList* list = findAs<ChoiceList>(app, choice)) {
		list->filterable = filterable != 0;
		app->ui.markDirty();
	}
}

long HxTTui_buttons_create(HxTTuiApp* app, long parent) {
	return createIn<ButtonRow>(app, parent);
}

long HxTTui_tabs_create(HxTTuiApp* app, long parent) {
	return createIn<TabBar>(app, parent);
}

long HxTTui_progress_create(HxTTuiApp* app, long parent) {
	return createIn<ProgressBar>(app, parent);
}

void HxTTui_progress_set(HxTTuiApp* app, long bar, double value) {
	if (ProgressBar* progress = findAs<ProgressBar>(app, bar)) {
		progress->setValue(value);
		app->ui.markDirty();
	}
}

void HxTTui_set_diff(HxTTuiApp* app, long view, const char* diff) {
	if (TextView* text = findAs<TextView>(app, view)) {
		text->setDiff(diff ? diff : "");
		app->ui.markDirty();
	}
}

long HxTTui_form_create(HxTTuiApp* app, long parent) {
	return createIn<QuestionForm>(app, parent);
}

int HxTTui_form_add_question(HxTTuiApp* app, long form, const char* header, const char* question, int multi) {
	QuestionForm* panel = findAs<QuestionForm>(app, form);
	if (!panel)
		return -1;
	app->ui.markDirty();
	return panel->addQuestion(header ? header : "", question ? question : "", multi != 0);
}

int HxTTui_form_add_option(HxTTuiApp* app, long form, int question, const char* option) {
	QuestionForm* panel = findAs<QuestionForm>(app, form);
	ChoiceList* list = panel ? panel->question(question) : nullptr;
	if (!list)
		return -1;
	app->ui.markDirty();
	return list->addOption(option ? option : "");
}

void HxTTui_form_set_custom(HxTTuiApp* app, long form, int question, const char* label, const char* placeholder) {
	QuestionForm* panel = findAs<QuestionForm>(app, form);
	if (ChoiceList* list = panel ? panel->question(question) : nullptr) {
		list->setCustom(label ? label : "", placeholder ? placeholder : "");
		app->ui.markDirty();
	}
}

void HxTTui_form_clear(HxTTuiApp* app, long form) {
	if (QuestionForm* panel = findAs<QuestionForm>(app, form)) {
		panel->clear();
		app->ui.markDirty();
	}
}

int HxTTui_form_get_checked(HxTTuiApp* app, long form, int question, int index) {
	QuestionForm* panel = findAs<QuestionForm>(app, form);
	const ChoiceList* list = panel ? panel->question(question) : nullptr;
	return list && list->checked(index) ? 1 : 0;
}

int HxTTui_form_get_custom(HxTTuiApp* app, long form, int question, char* buffer, int size) {
	QuestionForm* panel = findAs<QuestionForm>(app, form);
	const ChoiceList* list = panel ? panel->question(question) : nullptr;
	return copyOut(list ? list->customText() : std::string(), buffer, size);
}

long HxTTui_todo_create(HxTTuiApp* app, long parent) {
	return createIn<TodoList>(app, parent);
}

int HxTTui_todo_add(HxTTuiApp* app, long todo, const char* text, HxTTuiTodoState state) {
	TodoList* list = findAs<TodoList>(app, todo);
	if (!list)
		return -1;
	app->ui.markDirty();
	return list->addItem(text ? text : "", static_cast<TodoList::State>(state));
}

void HxTTui_todo_set(HxTTuiApp* app, long todo, int index, const char* text) {
	if (TodoList* list = findAs<TodoList>(app, todo)) {
		list->setItem(index, text ? text : "");
		app->ui.markDirty();
	}
}

void HxTTui_todo_set_state(HxTTuiApp* app, long todo, int index, HxTTuiTodoState state) {
	if (TodoList* list = findAs<TodoList>(app, todo)) {
		list->setState(index, static_cast<TodoList::State>(state));
		app->ui.markDirty();
	}
}

void HxTTui_todo_clear(HxTTuiApp* app, long todo) {
	if (TodoList* list = findAs<TodoList>(app, todo)) {
		list->clear();
		app->ui.markDirty();
	}
}

long HxTTui_tool_create(HxTTuiApp* app, long parent, const char* name, const char* detail) {
	long id = createIn<ToolCard>(app, parent);
	if (ToolCard* card = findAs<ToolCard>(app, id)) {
		card->name = name ? Utf8::decode(name) : std::u32string();
		card->detail = detail ? Utf8::decode(detail) : std::u32string();
	}
	return id;
}

void HxTTui_tool_set_status(HxTTuiApp* app, long tool, HxTTuiToolStatus status) {
	if (ToolCard* card = findAs<ToolCard>(app, tool)) {
		card->setStatus(static_cast<ToolCard::Status>(status));
		app->ui.markDirty();
	}
}

void HxTTui_tool_set_summary(HxTTuiApp* app, long tool, const char* summary) {
	if (ToolCard* card = findAs<ToolCard>(app, tool)) {
		card->summary = summary ? Utf8::decode(summary) : std::u32string();
		app->ui.markDirty();
	}
}

long HxTTui_completer_create(HxTTuiApp* app, long parent, int trigger, int at_start) {
	if (trigger <= 0 || trigger > 0x10FFFF)
		return 0;
	long id = createIn<Completer>(app, parent);
	if (Completer* completer = findAs<Completer>(app, id)) {
		completer->trigger = static_cast<char32_t>(trigger);
		completer->startOnly = at_start != 0;
		completer->fixedSize = Panel::FitContent;
	}
	return id;
}

void HxTTui_completer_attach(HxTTuiApp* app, long completer, long text_area) {
	Completer* list = findAs<Completer>(app, completer);
	if (!list)
		return;
	if (TextArea* area = findAs<TextArea>(app, text_area))
		area->addCompleter(list);
	else if (list->owner)
		list->owner->removeCompleter(list);
	app->ui.markDirty();
}

void HxTTui_completer_add(HxTTuiApp* app, long completer, const char* label, const char* description) {
	if (Completer* list = findAs<Completer>(app, completer)) {
		list->addEntry(label ? label : "", description ? description : "");
		app->ui.markDirty();
	}
}

void HxTTui_completer_add_with_arguments(HxTTuiApp* app, long completer, const char* label, const char* arguments,
	const char* description) {
	if (Completer* list = findAs<Completer>(app, completer)) {
		list->addEntry(label ? label : "", description ? description : "", arguments ? arguments : "");
		app->ui.markDirty();
	}
}

void HxTTui_completer_clear(HxTTuiApp* app, long completer) {
	if (Completer* list = findAs<Completer>(app, completer)) {
		list->clearEntries();
		app->ui.markDirty();
	}
}

void HxTTui_completer_set_choices(HxTTuiApp* app, long completer, const char* label, const char* choices) {
	Completer* list = findAs<Completer>(app, completer);
	if (!list || !label)
		return;
	std::vector<std::string> each;
	std::string_view rest = choices ? choices : "";
	while (!rest.empty()) {
		size_t end = rest.find('\n');
		std::string_view one = rest.substr(0, end);
		if (!one.empty())
			each.emplace_back(one);
		rest = end == std::string_view::npos ? std::string_view() : rest.substr(end + 1);
	}
	list->setChoices(label, each);
	app->ui.markDirty();
}

void HxTTui_completer_set_submit(HxTTuiApp* app, long completer, int enabled) {
	if (Completer* list = findAs<Completer>(app, completer))
		list->submitOnAccept = enabled != 0;
}

void HxTTui_toast(HxTTuiApp* app, const char* text, int duration_ms, int color) {
	if (app && text)
		app->ui.toast(text, duration_ms, color == HXTTUI_COLOR_DEFAULT ? Theme::BorderFocused : color);
}

long HxTTui_status_create(HxTTuiApp* app, long parent) {
	return createIn<StatusBar>(app, parent);
}

void HxTTui_status_set_right(HxTTuiApp* app, long bar, const char* text) {
	if (StatusBar* status = findAs<StatusBar>(app, bar)) {
		status->setRight(text ? text : "");
		app->ui.markDirty();
	}
}

void HxTTui_status_set_left_color(HxTTuiApp* app, long bar, int color) {
	if (StatusBar* status = findAs<StatusBar>(app, bar)) {
		status->setLeftColor(color);
		app->ui.markDirty();
	}
}

void HxTTui_status_set_tokens(HxTTuiApp* app, long bar, long long used, long long limit) {
	if (StatusBar* status = findAs<StatusBar>(app, bar)) {
		status->setTokens(used, limit);
		app->ui.markDirty();
	}
}
