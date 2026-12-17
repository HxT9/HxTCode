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
		// Also a long paste a text area folds (see HxTTui_text_area_fold_pastes), with `handle` the area.
		HXTTUI_EVENT_PASTE,
		// Ctrl+C copied the selected text (a text view's mouse selection, or an input's marked text):
		// `text` holds it, already on the clipboard.
		HXTTUI_EVENT_COPY,
		// An expander was opened or closed: `index` is 1 when open.
		HXTTUI_EVENT_TOGGLE,
		// A question form was cancelled (Cancel or Esc).
		HXTTUI_EVENT_CANCEL,
		// A link in a text view was clicked: `text` holds the URL. Opening it is up to the app.
		HXTTUI_EVENT_LINK,
		// The word a completer completes changed: `handle` is the completer, `text` the word without
		// its trigger. Refill the completer here if its entries depend on it.
		HXTTUI_EVENT_QUERY,
		// Typing or a paste changed a text area: `text` holds its content. HxTTui_set_text doesn't raise it.
		HXTTUI_EVENT_CHANGE,
		// The terminal window got (`index` 1) or lost (`index` 0) the focus. Only from terminals that
		// report it (the Windows console, Windows Terminal, and others that know focus reports, ESC[?1004h).
		HXTTUI_EVENT_FOCUS
	} HxTTuiEventType;

	typedef enum {
		HXTTUI_LAYOUT_COLUMN,
		HXTTUI_LAYOUT_ROW
	} HxTTuiDirection;

	// 0xRRGGBB, or HXTTUI_COLOR_DEFAULT for the terminal's own color.
#define HXTTUI_COLOR_DEFAULT (-1)

	// The colors widgets draw with (HxTTui_set_theme_color). TEXT and BACKGROUND go to every cell
	// still at HXTTUI_COLOR_DEFAULT when a frame is drawn: set them to paint the whole screen.
	typedef enum {
		HXTTUI_THEME_TEXT,
		HXTTUI_THEME_BACKGROUND,
		HXTTUI_THEME_BORDER_FOCUSED,
		HXTTUI_THEME_BORDER,
		HXTTUI_THEME_SELECTION,
		HXTTUI_THEME_SPINNER,
		HXTTUI_THEME_MARK,
		HXTTUI_THEME_PLACEHOLDER,
		HXTTUI_THEME_TRACK,
		HXTTUI_THEME_THUMB,
		HXTTUI_THEME_INACTIVE,
		HXTTUI_THEME_DIFF_GUTTER,
		HXTTUI_THEME_WARNING,
		HXTTUI_THEME_CODE_TEXT,
		HXTTUI_THEME_KEYWORD,
		HXTTUI_THEME_STRING,
		HXTTUI_THEME_COMMENT,
		HXTTUI_THEME_NUMBER,
		HXTTUI_THEME_FUNCTION,
		HXTTUI_THEME_VARIABLE,
		HXTTUI_THEME_DIFF_ADDED,
		HXTTUI_THEME_DIFF_REMOVED,
		HXTTUI_THEME_DIFF_HUNK,
		HXTTUI_THEME_HEADING,
		HXTTUI_THEME_CODE,
		HXTTUI_THEME_QUOTE,
		HXTTUI_THEME_RULE,
		HXTTUI_THEME_LINK,
		HXTTUI_THEME_DONE,
		HXTTUI_THEME_COUNT
	} HxTTuiThemeColor;

	// Moves on a panel's background, under its content (HxTTui_set_effect).
	typedef enum {
		HXTTUI_EFFECT_NONE,
		HXTTUI_EFFECT_STARS,
		HXTTUI_EFFECT_SNOW,
		HXTTUI_EFFECT_RAIN,
		HXTTUI_EFFECT_FIREFLIES,
		HXTTUI_EFFECT_AURORA
	} HxTTuiEffect;

	typedef enum {
		HXTTUI_ATTR_NONE = 0,
		HXTTUI_ATTR_BOLD = 1 << 0,
		HXTTUI_ATTR_UNDERLINE = 1 << 1,
		HXTTUI_ATTR_REVERSE = 1 << 2,
		HXTTUI_ATTR_ITALIC = 1 << 3,
		HXTTUI_ATTR_DIM = 1 << 4,
		HXTTUI_ATTR_STRIKE = 1 << 5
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
		// SUBMIT, PASTE, COPY, LINK, QUERY: UTF-8 text, valid only during the callback. NULL otherwise.
		// SUBMIT from a question form: the recap, one "Header: answers" line per question.
		const char* text;
		// MOUSE only.
		HxTTuiMouseAction mouse_action;
		// SELECT/ACTIVATE: item index (for a choice list, the option that was checked or unchecked).
		// TOGGLE: 1 open, 0 closed. -1 otherwise.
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

	typedef enum {
		// The terminal bell (BEL).
		HXTTUI_NOTIFY_BELL = 1 << 0,
		// A desktop notification where the terminal shows one (OSC 9 and OSC 777), and on Windows the
		// window flashes in the taskbar until it's focused.
		HXTTUI_NOTIFY_SYSTEM = 1 << 1
	} HxTTuiNotify;

	// Tells the user something is done while they look elsewhere. `flags` combines HxTTuiNotify;
	// `title` and `body` (UTF-8) are for the desktop notification.
	HXTTUI_API void HxTTui_notify(HxTTuiApp* app, const char* title, const char* body, int flags);

	// Panels. Everything below must be called from the thread running HxTTui_run (or before it starts).
	// Creation returns the new panel's handle, 0 if `parent` doesn't exist.
	HXTTUI_API long HxTTui_root(HxTTuiApp* app);
	// Container: lays its children out in a column or a row.
	HXTTUI_API long HxTTui_panel_create(HxTTuiApp* app, long parent, HxTTuiDirection direction);
	// Scrollable read-only text that follows new output (chat log). Supports styled text and markdown.
	HXTTUI_API long HxTTui_text_view_create(HxTTuiApp* app, long parent);
	// Single-line input; Enter raises HXTTUI_EVENT_SUBMIT and clears it.
	HXTTUI_API long HxTTui_text_box_create(HxTTuiApp* app, long parent);
	// Hidden: a dot per char on screen, and copying gives nothing (for secrets).
	HXTTUI_API void HxTTui_text_box_set_hidden(HxTTuiApp* app, long box, int hidden);
	// Multi-line wrapping input; Enter raises HXTTUI_EVENT_SUBMIT, Shift+Enter / Ctrl+Enter add a newline.
	// Up/Down on the first/last line reach the app (e.g. for prompt history).
	HXTTUI_API long HxTTui_text_area_create(HxTTuiApp* app, long parent);
	// Pastes with more than `lines` lines aren't typed in: they raise HXTTUI_EVENT_PASTE on the area (0: never).
	HXTTUI_API void HxTTui_text_area_fold_pastes(HxTTuiApp* app, long area, int lines);
	// Types `text` at the caret, over what's marked. Raises no HXTTUI_EVENT_CHANGE.
	HXTTUI_API void HxTTui_text_area_insert(HxTTuiApp* app, long area, const char* text);
	// Selectable list; raises HXTTUI_EVENT_SELECT and HXTTUI_EVENT_ACTIVATE.
	HXTTUI_API long HxTTui_list_create(HxTTuiApp* app, long parent);
	// Animated activity indicator with a label (set with HxTTui_set_text). Starts active.
	HXTTUI_API long HxTTui_spinner_create(HxTTuiApp* app, long parent);

	// Deletes a panel and all its children. Their handles become invalid. The root can't be deleted.
	HXTTUI_API void HxTTui_panel_destroy(HxTTuiApp* app, long panel);

	HXTTUI_API void HxTTui_set_direction(HxTTuiApp* app, long panel, HxTTuiDirection direction);
	// `fixed` for HxTTui_set_size: as tall as the panel's content (inside a column).
#define HXTTUI_SIZE_FIT (-1)

	// fixed > 0: that many cells along the parent's direction; HXTTUI_SIZE_FIT: as tall as the content.
	// Otherwise shares leftover space by `flex` weight.
	HXTTUI_API void HxTTui_set_size(HxTTuiApp* app, long panel, int fixed, int flex);
	// For a HXTTUI_SIZE_FIT panel: when the column is too short it gives up rows (and scrolls, if it's a
	// scroll view) instead of pushing the panels after it off screen.
	HXTTUI_API void HxTTui_set_shrink(HxTTuiApp* app, long panel, int enabled);
	// rows > 0: a fitted or measured height (in a column) is at most `rows`; a text view with more
	// lines than that scrolls. 0: no limit.
	HXTTUI_API void HxTTui_set_max_size(HxTTuiApp* app, long panel, int rows);
	// A text view taller than its rows: 1 shows its end, and new text keeps it there (the default);
	// 0 starts it at the top.
	HXTTUI_API void HxTTui_text_follow_tail(HxTTuiApp* app, long view, int follow);
	// 1: a column on the right of the text view for a scrollbar, drawn while there's more than fits.
	HXTTUI_API void HxTTui_text_scrollbar(HxTTuiApp* app, long view, int enabled);
	// A night sky behind the panel: dim stars that fade in and out, drawn under its content.
	// Same as HxTTui_set_effect with HXTTUI_EFFECT_STARS (or NONE).
	HXTTUI_API void HxTTui_set_stars(HxTTuiApp* app, long panel, int enabled);
	// An HxTTuiEffect on the panel's background: it animates on the blank cells, under the content.
	// Unknown values turn it off.
	HXTTUI_API void HxTTui_set_effect(HxTTuiApp* app, long panel, int effect);
	// Changes one HxTTuiThemeColor (0xRRGGBB or HXTTUI_COLOR_DEFAULT) for every widget. Text already
	// rendered as markdown keeps the colors it had. The theme is one for the whole process.
	HXTTUI_API void HxTTui_set_theme_color(HxTTuiApp* app, int role, int color);
	// Back to the built-in colors.
	HXTTUI_API void HxTTui_reset_theme(HxTTuiApp* app);
	HXTTUI_API void HxTTui_set_border(HxTTuiApp* app, long panel, int enabled);
	HXTTUI_API void HxTTui_set_title(HxTTuiApp* app, long panel, const char* title);
	HXTTUI_API void HxTTui_set_visible(HxTTuiApp* app, long panel, int visible);
	HXTTUI_API void HxTTui_set_colors(HxTTuiApp* app, long panel, int fg, int bg);
	// Widgets are focusable by default (spinners and plain panels never are).
	HXTTUI_API void HxTTui_set_focusable(HxTTuiApp* app, long panel, int focusable);
	// While `panel` has the focus, Shift+Tab reaches the app as a key instead of moving the focus back.
	HXTTUI_API void HxTTui_set_shift_tab_to_app(HxTTuiApp* app, long panel, int enabled);
	HXTTUI_API void HxTTui_set_focus(HxTTuiApp* app, long panel);
	HXTTUI_API long HxTTui_get_focus(HxTTuiApp* app);
	// While `panel` is shown, the focus stays in it (a question waiting for its answer); 0 clears it.
	HXTTUI_API void HxTTui_set_modal(HxTTuiApp* app, long panel);

	// Text views, text boxes, text areas, spinner and progress labels, and the left side of status bars.
	HXTTUI_API void HxTTui_set_text(HxTTuiApp* app, long panel, const char* text);
	// Text boxes and text areas. Copies UTF-8 into `buffer` (always NUL-terminated when size > 0)
	// and returns the full length in bytes, so a too-small buffer can be retried.
	HXTTUI_API int HxTTui_get_text(HxTTuiApp* app, long panel, char* buffer, int size);

	// Text views only.
	HXTTUI_API void HxTTui_append_text(HxTTuiApp* app, long panel, const char* text);
	// `attrs` is a combination of HxTTuiAttr.
	HXTTUI_API void HxTTui_append_styled_text(HxTTuiApp* app, long panel, const char* text, int fg, int bg, int attrs);
	// Renders the view's text as markdown: headings, ``` code blocks (colored for cpp, cs, js/ts, java,
	// rust, go, python, bash, powershell, sql, json, diff), `code`, **bold**, *italic*, ~~strike~~,
	// links (clicking one raises HXTTUI_EVENT_LINK), bullet / numbered / nested lists, - [ ] task boxes,
	// quotes, --- rules and pipe tables (fitted to the view's width).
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
	// Typing filters the items by "contains" (on a line of its own); Backspace edits it, Esc clears it.
	// Events still carry the items' own indices. Off by default.
	HXTTUI_API void HxTTui_list_set_filterable(HxTTuiApp* app, long list, int filterable);

	// Spinners.
	HXTTUI_API void HxTTui_spinner_set_active(HxTTuiApp* app, long spinner, int active);

	// Scroll view: stacks its children top to bottom, each as tall as its content, and scrolls them
	// (e.g. a chat made of messages). Sticks to the bottom while it's there. Create children under it.
	HXTTUI_API long HxTTui_scroll_view_create(HxTTuiApp* app, long parent);
	// Empty rows between the children.
	HXTTUI_API void HxTTui_scroll_view_set_gap(HxTTuiApp* app, long view, int rows);

	// Chat message: a colored bar on the left, a bold label, markdown text below. It's a text view:
	// HxTTui_set_text, HxTTui_append_text and the rest work on it. Not focusable.
	// Panels created under it (a thinking expander, tool cards) stack under the label, above the text.
	HXTTUI_API long HxTTui_message_create(HxTTuiApp* app, long parent, const char* label, int color);
	// A glyph (UTF-8, its first char) on the message's first row, in its color, instead of the bar.
	// Empty: the bar again.
	HXTTUI_API void HxTTui_message_set_mark(HxTTuiApp* app, long message, const char* mark);

	// Expander: a header line that shows or hides its children; raises HXTTUI_EVENT_TOGGLE.
	// Starts closed. Change the header with HxTTui_set_title.
	HXTTUI_API long HxTTui_expander_create(HxTTuiApp* app, long parent, const char* title);
	// Doesn't raise HXTTUI_EVENT_TOGGLE.
	HXTTUI_API void HxTTui_expander_set_expanded(HxTTuiApp* app, long expander, int expanded);
	HXTTUI_API int HxTTui_expander_get_expanded(HxTTuiApp* app, long expander);
	// The fold arrow's color (0xRRGGBB). The title takes HxTTui_set_colors. Only the arrow toggles on a click.
	HXTTUI_API void HxTTui_expander_set_mark_color(HxTTuiApp* app, long expander, int color);
	// Open, the content sits in a rounded frame, indented under the title.
	HXTTUI_API void HxTTui_expander_set_boxed(HxTTuiApp* app, long expander, int boxed);
	// The title's first `chars` chars in `color` (0xRRGGBB), bold; the rest plain. 0 chars: all bold.
	HXTTUI_API void HxTTui_expander_set_title_accent(HxTTuiApp* app, long expander, int chars, int color);

	// Choice list: options picked one (`multi` 0, radio buttons) or many (`multi` 1, checkboxes).
	// Enter, Space or a number checks an option and raises HXTTUI_EVENT_SELECT. HxTTui_get_text /
	// HxTTui_set_text read and write the custom row's text. For questions with a Submit, use a form.
	HXTTUI_API long HxTTui_choice_create(HxTTuiApp* app, long parent, int multi);
	// Returns the option's index.
	HXTTUI_API int HxTTui_choice_add(HxTTuiApp* app, long choice, const char* option);
	HXTTUI_API void HxTTui_choice_clear(HxTTuiApp* app, long choice);
	// Adds a last row the user types an answer into ("Other: ..."). NULL or "" label removes it.
	HXTTUI_API void HxTTui_choice_set_custom(HxTTuiApp* app, long choice, const char* label, const char* placeholder);
	// `index` equal to the option count is the custom row.
	HXTTUI_API int HxTTui_choice_get_checked(HxTTuiApp* app, long choice, int index);
	HXTTUI_API void HxTTui_choice_set_checked(HxTTuiApp* app, long choice, int index, int checked);
	// A dropdown shows only the pick; Enter, Space or a click opens the list, a pick or Esc closes it.
	HXTTUI_API void HxTTui_choice_set_dropdown(HxTTuiApp* app, long choice, int dropdown);
	// Typing away from the custom row shows only the options containing it; a closed dropdown opens on it.
	HXTTUI_API void HxTTui_choice_set_filterable(HxTTuiApp* app, long choice, int filterable);

	// Buttons in a row ("[ Yes ]  [ No ]"): add labels with HxTTui_list_add. Enter, a click or a
	// label's first letter raises HXTTUI_EVENT_ACTIVATE with the button's index.
	HXTTUI_API long HxTTui_buttons_create(HxTTuiApp* app, long parent);
	// Tabs in a row: add labels with HxTTui_list_add. Switching raises HXTTUI_EVENT_SELECT.
	HXTTUI_API long HxTTui_tabs_create(HxTTuiApp* app, long parent);

	// Progress bar with a percentage and a label (HxTTui_set_text).
	HXTTUI_API long HxTTui_progress_create(HxTTuiApp* app, long parent);
	// 0 to 1.
	HXTTUI_API void HxTTui_progress_set(HxTTuiApp* app, long bar, double value);

	// Question form: several questions behind one Submit. A step bar on top lists them, each question is
	// a page of options, the last page recaps the answers with Submit and Cancel. Enter checks an option
	// (and moves on for pick-one questions); only the submit page submits. Raises HXTTUI_EVENT_SUBMIT
	// (`text` is the recap) or HXTTUI_EVENT_CANCEL. Meant to stand in for the prompt box: hide the prompt,
	// show the form in its place with HxTTui_set_size(app, form, HXTTUI_SIZE_FIT, 0), and swap back after.
	HXTTUI_API long HxTTui_form_create(HxTTuiApp* app, long parent);
	// `header` is the short name in the step bar. Returns the question's index.
	HXTTUI_API int HxTTui_form_add_question(HxTTuiApp* app, long form, const char* header, const char* question, int multi);
	HXTTUI_API int HxTTui_form_add_option(HxTTuiApp* app, long form, int question, const char* option);
	// A last row the user types an answer into ("Other: ...").
	HXTTUI_API void HxTTui_form_set_custom(HxTTuiApp* app, long form, int question, const char* label, const char* placeholder);
	// Removes all questions and goes back to the first page.
	HXTTUI_API void HxTTui_form_clear(HxTTuiApp* app, long form);
	// `index` equal to the question's option count is the custom row.
	HXTTUI_API int HxTTui_form_get_checked(HxTTuiApp* app, long form, int question, int index);
	// Same contract as HxTTui_get_text.
	HXTTUI_API int HxTTui_form_get_custom(HxTTuiApp* app, long form, int question, char* buffer, int size);

	// Text views: shows a unified diff with line numbers, added lines green and removed ones red.
	HXTTUI_API void HxTTui_set_diff(HxTTuiApp* app, long view, const char* diff);

	typedef enum {
		HXTTUI_TODO_PENDING,
		HXTTUI_TODO_ACTIVE,
		HXTTUI_TODO_DONE
	} HxTTuiTodoState;

	// Todo list: the agent's plan as a checklist. The active step is bold, done ones are struck through.
	HXTTUI_API long HxTTui_todo_create(HxTTuiApp* app, long parent);
	// Returns the item's index.
	HXTTUI_API int HxTTui_todo_add(HxTTuiApp* app, long todo, const char* text, HxTTuiTodoState state);
	HXTTUI_API void HxTTui_todo_set(HxTTuiApp* app, long todo, int index, const char* text);
	HXTTUI_API void HxTTui_todo_set_state(HxTTuiApp* app, long todo, int index, HxTTuiTodoState state);
	HXTTUI_API void HxTTui_todo_clear(HxTTuiApp* app, long todo);

	typedef enum {
		HXTTUI_TOOL_RUNNING,
		HXTTUI_TOOL_DONE,
		HXTTUI_TOOL_FAILED
	} HxTTuiToolStatus;

	// Tool call card: "<status> Name(detail)  summary". Spins while running, then a tick or a cross.
	// It's an expander: create the tool's output under it and it folds open (HxTTui_expander_* work).
	HXTTUI_API long HxTTui_tool_create(HxTTuiApp* app, long parent, const char* name, const char* detail);
	HXTTUI_API void HxTTui_tool_set_status(HxTTuiApp* app, long tool, HxTTuiToolStatus status);
	// Short text after the header, e.g. "42 lines" or "exit 1".
	HXTTUI_API void HxTTui_tool_set_summary(HxTTuiApp* app, long tool, const char* summary);

	// Completer: a pop-up list for a text area, shown while the word at the caret starts with `trigger`
	// (a code point, e.g. '/' or '@'). `at_start` 1: only at the very start of the input (commands);
	// 0: at any word (files). Create it right before the text area (panels lay out in creation order),
	// it sizes itself to its rows and shows and hides itself. Then hand it the area with
	// HxTTui_completer_attach. Up/Down pick, Tab/Enter/click put the pick in, Esc closes it.
	// Raises HXTTUI_EVENT_QUERY when the typed word changes.
	HXTTUI_API long HxTTui_completer_create(HxTTuiApp* app, long parent, int trigger, int at_start);
	// The text area whose words it completes (0 detaches it).
	HXTTUI_API void HxTTui_completer_attach(HxTTuiApp* app, long completer, long text_area);
	HXTTUI_API void HxTTui_completer_add(HxTTuiApp* app, long completer, const char* label, const char* description);
	// Like HxTTui_completer_add, with arguments shown dimmed after the label ("[focus]"), not put in.
	HXTTUI_API void HxTTui_completer_add_with_arguments(HxTTuiApp* app, long completer, const char* label,
		const char* arguments, const char* description);
	HXTTUI_API void HxTTui_completer_clear(HxTTuiApp* app, long completer);
	// The values the first argument of the entry `label` takes, one per line: after "/label " they show,
	// filtered by the typed word, and Tab puts the pick in.
	HXTTUI_API void HxTTui_completer_set_choices(HxTTuiApp* app, long completer, const char* label, const char* choices);
	// 1: Enter puts the pick in and submits the text area at once (for commands).
	HXTTUI_API void HxTTui_completer_set_submit(HxTTuiApp* app, long completer, int enabled);

	// A short note in the top-right corner over everything, gone after `duration_ms`.
	// `color` is the border (HXTTUI_COLOR_DEFAULT for the usual blue).
	HXTTUI_API void HxTTui_toast(HxTTuiApp* app, const char* text, int duration_ms, int color);

	// Status bar: one row, text on the left (also HxTTui_set_text), text and a token meter on the right.
	HXTTUI_API long HxTTui_status_create(HxTTuiApp* app, long parent);
	HXTTUI_API void HxTTui_status_set_right(HxTTuiApp* app, long bar, const char* text);
	// The left text's color (0xRRGGBB); HXTTUI_COLOR_DEFAULT takes the bar's (HxTTui_set_colors).
	HXTTUI_API void HxTTui_status_set_left_color(HxTTuiApp* app, long bar, int color);
	// Context use: "12.3k / 200k (6%)" with a bar that turns yellow past 50% and red past 80%.
	// `limit` 0 shows only the count; both 0 hide it.
	HXTTUI_API void HxTTui_status_set_tokens(HxTTuiApp* app, long bar, long long used, long long limit);

#ifdef __cplusplus
}
#endif
