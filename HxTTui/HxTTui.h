#pragma once

#ifdef HXTTUI_EXPORTS
#define HXTTUI_API __declspec(dllexport)
#else
#define HXTTUI_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif
	typedef struct HxTTuiApp HxTTuiApp;

	typedef enum {
		HXTTUI_EVENT_KEY,
		HXTTUI_EVENT_MOUSE,
		HXTTUI_EVENT_RESIZE,
		HXTTUI_EVENT_CLOSE,
		// A text box was submitted with Enter: `text` holds its content.
		HXTTUI_EVENT_SUBMIT
	} HxTTuiEventType;

	typedef enum {
		HXTTUI_LAYOUT_COLUMN,
		HXTTUI_LAYOUT_ROW
	} HxTTuiDirection;

	// 0xRRGGBB, or HXTTUI_COLOR_DEFAULT for the terminal's own color.
#define HXTTUI_COLOR_DEFAULT (-1)

	// Non-character keys, above the Unicode range.
	typedef enum {
		HXTTUI_KEY_UP = 0x110000,
		HXTTUI_KEY_DOWN,
		HXTTUI_KEY_LEFT,
		HXTTUI_KEY_RIGHT,
		HXTTUI_KEY_HOME,
		HXTTUI_KEY_END,
		HXTTUI_KEY_PAGE_UP,
		HXTTUI_KEY_PAGE_DOWN,
		HXTTUI_KEY_INSERT,
		HXTTUI_KEY_DELETE,
		HXTTUI_KEY_F1, HXTTUI_KEY_F2, HXTTUI_KEY_F3, HXTTUI_KEY_F4,
		HXTTUI_KEY_F5, HXTTUI_KEY_F6, HXTTUI_KEY_F7, HXTTUI_KEY_F8,
		HXTTUI_KEY_F9, HXTTUI_KEY_F10, HXTTUI_KEY_F11, HXTTUI_KEY_F12
	} HxTTuiKey;

	typedef enum {
		HXTTUI_MOUSE_NONE = 0,
		HXTTUI_MOUSE_LEFT = 1 << 0,
		HXTTUI_MOUSE_RIGHT = 1 << 1,
		HXTTUI_MOUSE_MIDDLE = 1 << 2,
		HXTTUI_MOUSE_WHEEL_UP = 1 << 8,
		HXTTUI_MOUSE_WHEEL_DOWN = 1 << 9
	} HxTTuiMouseButton;

	typedef enum {
		HXTTUI_MOD_NONE = 0,
		HXTTUI_MOD_SHIFT = 1 << 0,
		HXTTUI_MOD_ALT = 1 << 1,
		HXTTUI_MOD_CTRL = 1 << 2
	} HxTTuiModifier;

	typedef struct {
		HxTTuiEventType type;
		// Panel the event belongs to: the focused one for keys, the one under the mouse for clicks,
		// the text box for SUBMIT. 0 when none.
		long handle;
		// KEY: Unicode code point or HxTTuiKey. MOUSE: HxTTuiMouseButton (held buttons bitmask, or a wheel value).
		int key;
		int modifiers;
		// MOUSE: cell position, 0-based from the top-left.
		int x;
		int y;
		// RESIZE: new size in cells.
		int width;
		int height;
		// SUBMIT: UTF-8 text, valid only during the callback. NULL otherwise.
		const char* text;
	} HxTTuiEvent;

	typedef void (*TuiEventCallback)(
		const HxTTuiEvent* event,
		void* user_data
		);

	// Takes over the console (raw mode, alternate screen). NULL if there is no usable console.
	HXTTUI_API HxTTuiApp* HxTTui_create(void);
	HXTTUI_API void HxTTui_set_callback(
		HxTTuiApp* app,
		TuiEventCallback callback,
		void* user_data
	);
	// Blocks, dispatching events to the callback and redrawing the panels. Returns 0 on stop/close, -1 on error.
	// Widgets handle the events they understand; the callback gets SUBMIT plus whatever no widget used.
	HXTTUI_API int HxTTui_run(HxTTuiApp* app);
	// Safe from the callback or from another thread.
	HXTTUI_API void HxTTui_stop(HxTTuiApp* app);
	// Runs posts still queued, then restores the console.
	HXTTUI_API void HxTTui_destroy(HxTTuiApp* app);

	// Runs `callback` on the thread running HxTTui_run. The only call that is safe from any thread:
	// use it to update panels from a worker (e.g. streaming text).
	typedef void (*HxTTuiPostCallback)(HxTTuiApp* app, void* user_data);
	HXTTUI_API void HxTTui_post(HxTTuiApp* app, HxTTuiPostCallback callback, void* user_data);

	HXTTUI_API void HxTTui_get_size(HxTTuiApp* app, int* width, int* height);

	// Panels. Everything below must be called from the thread running HxTTui_run (or before it starts).
	// Creation returns the new panel's handle, 0 if `parent` doesn't exist.
	HXTTUI_API long HxTTui_root(HxTTuiApp* app);
	// Container: lays its children out in a column or a row.
	HXTTUI_API long HxTTui_panel_create(HxTTuiApp* app, long parent, HxTTuiDirection direction);
	// Scrollable read-only text that follows new output (chat log).
	HXTTUI_API long HxTTui_text_view_create(HxTTuiApp* app, long parent);
	// Single-line input; Enter raises HXTTUI_EVENT_SUBMIT and clears it.
	HXTTUI_API long HxTTui_text_box_create(HxTTuiApp* app, long parent);

	HXTTUI_API void HxTTui_set_direction(HxTTuiApp* app, long panel, HxTTuiDirection direction);
	// fixed > 0: that many cells along the parent's direction. Otherwise shares leftover space by `flex` weight.
	HXTTUI_API void HxTTui_set_size(HxTTuiApp* app, long panel, int fixed, int flex);
	HXTTUI_API void HxTTui_set_border(HxTTuiApp* app, long panel, int enabled);
	HXTTUI_API void HxTTui_set_title(HxTTuiApp* app, long panel, const char* title);
	HXTTUI_API void HxTTui_set_visible(HxTTuiApp* app, long panel, int visible);
	HXTTUI_API void HxTTui_set_colors(HxTTuiApp* app, long panel, int fg, int bg);
	// Text views and boxes are focusable by default.
	HXTTUI_API void HxTTui_set_focusable(HxTTuiApp* app, long panel, int focusable);
	HXTTUI_API void HxTTui_set_focus(HxTTuiApp* app, long panel);
	HXTTUI_API long HxTTui_get_focus(HxTTuiApp* app);

	// Text views and text boxes.
	HXTTUI_API void HxTTui_set_text(HxTTuiApp* app, long panel, const char* text);
	// Text views only.
	HXTTUI_API void HxTTui_append_text(HxTTuiApp* app, long panel, const char* text);

#ifdef __cplusplus
}
#endif
