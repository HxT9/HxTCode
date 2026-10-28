#pragma once

#if defined(_WIN32)
#ifdef HXTTUI_EXPORTS
#define HXTTUI_API __declspec(dllexport)
#else
#define HXTTUI_API __declspec(dllimport)
#endif
#else
#define HXTTUI_API __attribute__((visibility("default")))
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
		// A text box or text area was submitted with Enter: `text` holds its content.
		HXTTUI_EVENT_SUBMIT,
		// A list's selection moved: `index` is the new one.
		HXTTUI_EVENT_SELECT,
		// A list item was activated (Enter, or a click on the selected item): `index` is the item.
		HXTTUI_EVENT_ACTIVATE,
		// Text was pasted and no widget took it (text boxes and text areas do): `text` holds it, newlines as \n.
		HXTTUI_EVENT_PASTE,
		// Text was selected with the mouse in a text view and is already on the clipboard: `text` holds it.
		HXTTUI_EVENT_COPY
	} HxTTuiEventType;

	typedef enum {
		HXTTUI_LAYOUT_COLUMN,
		HXTTUI_LAYOUT_ROW
	} HxTTuiDirection;

	// 0xRRGGBB, or HXTTUI_COLOR_DEFAULT for the terminal's own color.
#define HXTTUI_COLOR_DEFAULT (-1)

	typedef enum {
		HXTTUI_ATTR_NONE = 0,
		HXTTUI_ATTR_BOLD = 1 << 0,
		HXTTUI_ATTR_UNDERLINE = 1 << 1,
		HXTTUI_ATTR_REVERSE = 1 << 2,
		HXTTUI_ATTR_ITALIC = 1 << 3,
		HXTTUI_ATTR_DIM = 1 << 4
	} HxTTuiAttr;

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
		HXTTUI_MOUSE_PRESS,
		HXTTUI_MOUSE_RELEASE,
		// Moved with a button held.
		HXTTUI_MOUSE_DRAG,
		HXTTUI_MOUSE_WHEEL
	} HxTTuiMouseAction;

	typedef enum {
		HXTTUI_MOD_NONE = 0,
		HXTTUI_MOD_SHIFT = 1 << 0,
		HXTTUI_MOD_ALT = 1 << 1,
		HXTTUI_MOD_CTRL = 1 << 2
	} HxTTuiModifier;

	typedef struct {
		HxTTuiEventType type;
		// Panel the event belongs to: the focused one for keys, the one under the mouse for clicks,
		// the widget for SUBMIT/SELECT/ACTIVATE. 0 when none.
		long handle;
		// KEY: Unicode code point or HxTTuiKey.
		// MOUSE: HxTTuiMouseButton: the button(s) that changed for PRESS/RELEASE, the held ones for DRAG,
		// the wheel value for WHEEL.
		int key;
		int modifiers;
		// MOUSE: cell position, 0-based from the top-left.
		int x;
		int y;
		// RESIZE: new size in cells.
		int width;
		int height;
		// SUBMIT, PASTE, COPY: UTF-8 text, valid only during the callback. NULL otherwise.
		const char* text;
		// MOUSE only.
		HxTTuiMouseAction mouse_action;
		// SELECT/ACTIVATE: item index. -1 otherwise.
		int index;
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
	// Widgets handle the events they understand; the callback gets widget events plus whatever no widget used.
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

	// Puts UTF-8 text on the system clipboard (Win32 clipboard on Windows, OSC 52 through the terminal elsewhere).
	HXTTUI_API void HxTTui_set_clipboard(HxTTuiApp* app, const char* text);

	// Panels. Everything below must be called from the thread running HxTTui_run (or before it starts).
	// Creation returns the new panel's handle, 0 if `parent` doesn't exist.
	HXTTUI_API long HxTTui_root(HxTTuiApp* app);
	// Container: lays its children out in a column or a row.
	HXTTUI_API long HxTTui_panel_create(HxTTuiApp* app, long parent, HxTTuiDirection direction);
	// Scrollable read-only text that follows new output (chat log). Supports styled text and markdown.
	HXTTUI_API long HxTTui_text_view_create(HxTTuiApp* app, long parent);
	// Single-line input; Enter raises HXTTUI_EVENT_SUBMIT and clears it.
	HXTTUI_API long HxTTui_text_box_create(HxTTuiApp* app, long parent);
	// Multi-line wrapping input; Enter raises HXTTUI_EVENT_SUBMIT, Shift+Enter / Ctrl+Enter add a newline.
	// Up/Down on the first/last line reach the app (e.g. for prompt history).
	HXTTUI_API long HxTTui_text_area_create(HxTTuiApp* app, long parent);
	// Selectable list; raises HXTTUI_EVENT_SELECT and HXTTUI_EVENT_ACTIVATE.
	HXTTUI_API long HxTTui_list_create(HxTTuiApp* app, long parent);
	// Animated activity indicator with a label (set with HxTTui_set_text). Starts active.
	HXTTUI_API long HxTTui_spinner_create(HxTTuiApp* app, long parent);

	// Deletes a panel and all its children. Their handles become invalid. The root can't be deleted.
	HXTTUI_API void HxTTui_panel_destroy(HxTTuiApp* app, long panel);

	HXTTUI_API void HxTTui_set_direction(HxTTuiApp* app, long panel, HxTTuiDirection direction);
	// fixed > 0: that many cells along the parent's direction. Otherwise shares leftover space by `flex` weight.
	HXTTUI_API void HxTTui_set_size(HxTTuiApp* app, long panel, int fixed, int flex);
	HXTTUI_API void HxTTui_set_border(HxTTuiApp* app, long panel, int enabled);
	HXTTUI_API void HxTTui_set_title(HxTTuiApp* app, long panel, const char* title);
	HXTTUI_API void HxTTui_set_visible(HxTTuiApp* app, long panel, int visible);
	HXTTUI_API void HxTTui_set_colors(HxTTuiApp* app, long panel, int fg, int bg);
	// Widgets are focusable by default (spinners and plain panels never are).
	HXTTUI_API void HxTTui_set_focusable(HxTTuiApp* app, long panel, int focusable);
	HXTTUI_API void HxTTui_set_focus(HxTTuiApp* app, long panel);
	HXTTUI_API long HxTTui_get_focus(HxTTuiApp* app);

	// Text views, text boxes, text areas, and spinner labels.
	HXTTUI_API void HxTTui_set_text(HxTTuiApp* app, long panel, const char* text);
	// Text boxes and text areas. Copies UTF-8 into `buffer` (always NUL-terminated when size > 0)
	// and returns the full length in bytes, so a too-small buffer can be retried.
	HXTTUI_API int HxTTui_get_text(HxTTuiApp* app, long panel, char* buffer, int size);

	// Text views only.
	HXTTUI_API void HxTTui_append_text(HxTTuiApp* app, long panel, const char* text);
	// `attrs` is a combination of HxTTuiAttr.
	HXTTUI_API void HxTTui_append_styled_text(HxTTuiApp* app, long panel, const char* text, int fg, int bg, int attrs);
	// Renders the view's text as markdown: headings, ``` code blocks, `code`, **bold**, *italic*, lists, quotes.
	HXTTUI_API void HxTTui_set_markdown(HxTTuiApp* app, long panel, int enabled);

	// Lists. Items are single lines.
	HXTTUI_API int HxTTui_list_add(HxTTuiApp* app, long list, const char* item);
	HXTTUI_API void HxTTui_list_set(HxTTuiApp* app, long list, int index, const char* item);
	HXTTUI_API void HxTTui_list_remove(HxTTuiApp* app, long list, int index);
	HXTTUI_API void HxTTui_list_clear(HxTTuiApp* app, long list);
	HXTTUI_API int HxTTui_list_count(HxTTuiApp* app, long list);
	// Doesn't raise HXTTUI_EVENT_SELECT.
	HXTTUI_API void HxTTui_list_set_selected(HxTTuiApp* app, long list, int index);
	// -1 when the list is empty.
	HXTTUI_API int HxTTui_list_get_selected(HxTTuiApp* app, long list);

	// Spinners.
	HXTTUI_API void HxTTui_spinner_set_active(HxTTuiApp* app, long spinner, int active);

#ifdef __cplusplus
}
#endif
