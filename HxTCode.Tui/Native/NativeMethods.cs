using System.Runtime.InteropServices;

namespace HxTCode.Native;

internal enum EventType
{
    Key, Mouse, Resize, Close, Submit, Select, Activate, Paste, Copy, Toggle, Cancel, Link, Query, Change,
    // Index 1: the terminal window got the focus, 0: lost it.
    Focus,
}

// Mirrors HxTTuiNotify.
[Flags]
internal enum NotifyFlags { None = 0, Bell = 1, System = 2 }

internal static class Keys
{
    public const int CtrlC = 0x03;
    public const int CtrlB = 0x02;
    public const int Esc = 0x1B;
    public const int Up = 0x110000;
    public const int Down = 0x110001;
    public const int Tab = '\t';
    // In UiEvent.Modifiers.
    public const int Shift = 1;
    public const int Alt = 2;
    public const int Ctrl = 4;
    public const int CtrlV = 0x16;

    // Alt+V, or Ctrl+V as a control char or a whole key.
    public static bool IsPaste(int key, int modifiers) =>
        key == CtrlV || ((key == 'v' || key == 'V') && (modifiers & (Ctrl | Alt)) != 0);

    // The control char, or b with Ctrl (terminals that report keys whole).
    public static bool IsCtrlB(int key, int modifiers) =>
        key == CtrlB || ((key == 'b' || key == 'B') && (modifiers & Ctrl) != 0);

    public const int CtrlS = 0x13;

    public static bool IsCtrlS(int key, int modifiers) =>
        key == CtrlS || ((key == 's' || key == 'S') && (modifiers & Ctrl) != 0);
}

internal static class Colors
{
    public const int Default = -1;
}

// Mirrors HxTTuiEvent. `long` in C is 32 bits on Windows and 64 on Linux, hence CLong.
[StructLayout(LayoutKind.Sequential)]
internal struct NativeEvent
{
    public EventType Type;
    public CLong Handle;
    public int Key;
    public int Modifiers;
    public int X;
    public int Y;
    public int Width;
    public int Height;
    public nint Text;
    public int MouseAction;
    public int Index;
}

// The HxTTui C API. Strings go in as UTF-8. Panel handles are C longs.
internal static unsafe partial class NativeMethods
{
    private const string Lib = "HxTTui";

    public const int SizeFit = -1;
    public const int ColumnLayout = 0;
    public const int RowLayout = 1;

    [LibraryImport(Lib, EntryPoint = "HxTTui_create")]
    public static partial nint Create();

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_callback")]
    public static partial void SetCallback(nint app, delegate* unmanaged[Cdecl]<NativeEvent*, nint, void> callback, nint userData);

    [LibraryImport(Lib, EntryPoint = "HxTTui_run")]
    public static partial int Run(nint app);

    [LibraryImport(Lib, EntryPoint = "HxTTui_stop")]
    public static partial void Stop(nint app);

    [LibraryImport(Lib, EntryPoint = "HxTTui_destroy")]
    public static partial void Destroy(nint app);

    [LibraryImport(Lib, EntryPoint = "HxTTui_post")]
    public static partial void Post(nint app, delegate* unmanaged[Cdecl]<nint, nint, void> callback, nint userData);

    [LibraryImport(Lib, EntryPoint = "HxTTui_root")]
    public static partial CLong Root(nint app);

    [LibraryImport(Lib, EntryPoint = "HxTTui_panel_create")]
    public static partial CLong PanelCreate(nint app, CLong parent, int direction);

    [LibraryImport(Lib, EntryPoint = "HxTTui_text_view_create")]
    public static partial CLong TextViewCreate(nint app, CLong parent);

    [LibraryImport(Lib, EntryPoint = "HxTTui_text_box_create")]
    public static partial CLong TextBoxCreate(nint app, CLong parent);

    [LibraryImport(Lib, EntryPoint = "HxTTui_text_box_set_hidden")]
    public static partial void TextBoxSetHidden(nint app, CLong box, int hidden);

    [LibraryImport(Lib, EntryPoint = "HxTTui_text_area_create")]
    public static partial CLong TextAreaCreate(nint app, CLong parent);

    [LibraryImport(Lib, EntryPoint = "HxTTui_text_area_fold_pastes")]
    public static partial void TextAreaFoldPastes(nint app, CLong area, int lines);

    [LibraryImport(Lib, EntryPoint = "HxTTui_text_area_insert", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void TextAreaInsert(nint app, CLong area, string text);

    [LibraryImport(Lib, EntryPoint = "HxTTui_list_create")]
    public static partial CLong ListCreate(nint app, CLong parent);

    [LibraryImport(Lib, EntryPoint = "HxTTui_spinner_create")]
    public static partial CLong SpinnerCreate(nint app, CLong parent);

    [LibraryImport(Lib, EntryPoint = "HxTTui_panel_destroy")]
    public static partial void PanelDestroy(nint app, CLong panel);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_size")]
    public static partial void SetSize(nint app, CLong panel, int fixedSize, int flex);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_border")]
    public static partial void SetBorder(nint app, CLong panel, int enabled);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_title", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void SetTitle(nint app, CLong panel, string title);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_visible")]
    public static partial void SetVisible(nint app, CLong panel, int visible);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_colors")]
    public static partial void SetColors(nint app, CLong panel, int fg, int bg);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_modal")]
    public static partial void SetModal(nint app, CLong panel);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_effect")]
    public static partial void SetEffect(nint app, CLong panel, int effect);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_theme_color")]
    public static partial void SetThemeColor(nint app, int role, int color);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_max_size")]
    public static partial void SetMaxSize(nint app, CLong panel, int rows);

    [LibraryImport(Lib, EntryPoint = "HxTTui_text_follow_tail")]
    public static partial void TextFollowTail(nint app, CLong view, int follow);

    [LibraryImport(Lib, EntryPoint = "HxTTui_text_scrollbar")]
    public static partial void TextScrollbar(nint app, CLong view, int enabled);

    [LibraryImport(Lib, EntryPoint = "HxTTui_expander_set_boxed")]
    public static partial void ExpanderSetBoxed(nint app, CLong expander, int boxed);

    [LibraryImport(Lib, EntryPoint = "HxTTui_expander_set_title_accent")]
    public static partial void ExpanderSetTitleAccent(nint app, CLong expander, int chars, int color);

    [LibraryImport(Lib, EntryPoint = "HxTTui_message_set_mark", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void MessageSetMark(nint app, CLong message, string mark);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_shrink")]
    public static partial void SetShrink(nint app, CLong panel, int enabled);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_focusable")]
    public static partial void SetFocusable(nint app, CLong panel, int focusable);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_shift_tab_to_app")]
    public static partial void SetShiftTabToApp(nint app, CLong panel, int enabled);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_focus")]
    public static partial void SetFocus(nint app, CLong panel);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_text", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void SetText(nint app, CLong panel, string text);

    [LibraryImport(Lib, EntryPoint = "HxTTui_get_text")]
    public static partial int GetText(nint app, CLong panel, byte* buffer, int size);

    [LibraryImport(Lib, EntryPoint = "HxTTui_append_text", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void AppendText(nint app, CLong panel, string text);

    [LibraryImport(Lib, EntryPoint = "HxTTui_append_styled_text", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void AppendStyledText(nint app, CLong panel, string text, int fg, int bg, int attrs);

    [LibraryImport(Lib, EntryPoint = "HxTTui_set_markdown")]
    public static partial void SetMarkdown(nint app, CLong panel, int enabled);

    [LibraryImport(Lib, EntryPoint = "HxTTui_list_add", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ListAdd(nint app, CLong list, string item);

    [LibraryImport(Lib, EntryPoint = "HxTTui_list_clear")]
    public static partial void ListClear(nint app, CLong list);

    [LibraryImport(Lib, EntryPoint = "HxTTui_list_set_selected")]
    public static partial void ListSetSelected(nint app, CLong list, int index);

    [LibraryImport(Lib, EntryPoint = "HxTTui_scroll_view_create")]
    public static partial CLong ScrollViewCreate(nint app, CLong parent);

    [LibraryImport(Lib, EntryPoint = "HxTTui_scroll_view_set_gap")]
    public static partial void ScrollViewSetGap(nint app, CLong view, int rows);

    [LibraryImport(Lib, EntryPoint = "HxTTui_message_create", StringMarshalling = StringMarshalling.Utf8)]
    public static partial CLong MessageCreate(nint app, CLong parent, string label, int color);

    [LibraryImport(Lib, EntryPoint = "HxTTui_expander_create", StringMarshalling = StringMarshalling.Utf8)]
    public static partial CLong ExpanderCreate(nint app, CLong parent, string title);

    [LibraryImport(Lib, EntryPoint = "HxTTui_expander_set_expanded")]
    public static partial void ExpanderSetExpanded(nint app, CLong expander, int expanded);

    [LibraryImport(Lib, EntryPoint = "HxTTui_expander_set_mark_color")]
    public static partial void ExpanderSetMarkColor(nint app, CLong expander, int color);

    [LibraryImport(Lib, EntryPoint = "HxTTui_choice_create")]
    public static partial CLong ChoiceCreate(nint app, CLong parent, int multi);

    [LibraryImport(Lib, EntryPoint = "HxTTui_choice_add", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int ChoiceAdd(nint app, CLong choice, string option);

    [LibraryImport(Lib, EntryPoint = "HxTTui_choice_clear")]
    public static partial void ChoiceClear(nint app, CLong choice);

    [LibraryImport(Lib, EntryPoint = "HxTTui_choice_set_custom", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void ChoiceSetCustom(nint app, CLong choice, string? label, string? placeholder);

    [LibraryImport(Lib, EntryPoint = "HxTTui_choice_get_checked")]
    public static partial int ChoiceGetChecked(nint app, CLong choice, int index);

    [LibraryImport(Lib, EntryPoint = "HxTTui_choice_set_checked")]
    public static partial void ChoiceSetChecked(nint app, CLong choice, int index, int isChecked);

    [LibraryImport(Lib, EntryPoint = "HxTTui_choice_set_dropdown")]
    public static partial void ChoiceSetDropdown(nint app, CLong choice, int dropdown);

    [LibraryImport(Lib, EntryPoint = "HxTTui_choice_set_filterable")]
    public static partial void ChoiceSetFilterable(nint app, CLong choice, int filterable);

    [LibraryImport(Lib, EntryPoint = "HxTTui_list_set_filterable")]
    public static partial void ListSetFilterable(nint app, CLong list, int filterable);

    [LibraryImport(Lib, EntryPoint = "HxTTui_buttons_create")]
    public static partial CLong ButtonsCreate(nint app, CLong parent);

    [LibraryImport(Lib, EntryPoint = "HxTTui_completer_create")]
    public static partial CLong CompleterCreate(nint app, CLong parent, int trigger, int atStart);

    [LibraryImport(Lib, EntryPoint = "HxTTui_completer_attach")]
    public static partial void CompleterAttach(nint app, CLong completer, CLong textArea);

    [LibraryImport(Lib, EntryPoint = "HxTTui_completer_add", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void CompleterAdd(nint app, CLong completer, string label, string? description);

    [LibraryImport(Lib, EntryPoint = "HxTTui_completer_add_with_arguments", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void CompleterAddWithArguments(nint app, CLong completer, string label, string arguments, string? description);

    [LibraryImport(Lib, EntryPoint = "HxTTui_completer_set_choices", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void CompleterSetChoices(nint app, CLong completer, string label, string choices);

    [LibraryImport(Lib, EntryPoint = "HxTTui_completer_clear")]
    public static partial void CompleterClear(nint app, CLong completer);

    [LibraryImport(Lib, EntryPoint = "HxTTui_completer_set_submit")]
    public static partial void CompleterSetSubmit(nint app, CLong completer, int enabled);

    [LibraryImport(Lib, EntryPoint = "HxTTui_toast", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void Toast(nint app, string text, int durationMs, int color);

    [LibraryImport(Lib, EntryPoint = "HxTTui_notify", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void Notify(nint app, string title, string body, int flags);

    [LibraryImport(Lib, EntryPoint = "HxTTui_status_create")]
    public static partial CLong StatusCreate(nint app, CLong parent);

    [LibraryImport(Lib, EntryPoint = "HxTTui_status_set_right", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void StatusSetRight(nint app, CLong bar, string text);

    [LibraryImport(Lib, EntryPoint = "HxTTui_status_set_left_color")]
    public static partial void StatusSetLeftColor(nint app, CLong bar, int color);
}
