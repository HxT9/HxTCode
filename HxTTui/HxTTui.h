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

	typedef struct {
		HxTTuiEventType type;
		long handle;
	} HxTTuiEvent;

	typedef void (*TuiEventCallback)(
		const HxTTuiEvent* event,
		void* user_data
		);

	HXTTUI_API HxTTuiApp* HxTTui_create(void);
	HXTTUI_API void HxTTui_set_callback(
		HxTTuiApp* app,
		TuiEventCallback callback,
		void* user_data
	);
	HXTTUI_API int HxTTui_run(HxTTuiApp* app);
	HXTTUI_API void HxTTui_stop(HxTTuiApp* app);
	HXTTUI_API void HxTTui_destroy(HxTTuiApp* app);

#ifdef __cplusplus
}
#endif