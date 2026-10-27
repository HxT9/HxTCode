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
		HXTTUI_EVENT_CLOSE
	} HxTTuiEventType;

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
	// Blocks, dispatching events to the callback. Returns 0 on stop/close, -1 on error.
	HXTTUI_API int HxTTui_run(HxTTuiApp* app);
	// Safe from the callback or from another thread.
	HXTTUI_API void HxTTui_stop(HxTTuiApp* app);
	// Restores the console.
	HXTTUI_API void HxTTui_destroy(HxTTuiApp* app);

	// UTF-8 text, may contain VT escape sequences. Call from the thread running HxTTui_run.
	HXTTUI_API void HxTTui_write(HxTTuiApp* app, const char* text);
	HXTTUI_API void HxTTui_get_size(HxTTuiApp* app, int* width, int* height);

#ifdef __cplusplus
}
#endif
