using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace HxTCode.Native;

internal sealed record UiEvent(EventType Type, long Handle, int Key, int Modifiers, string? Text, int Index);

// The terminal UI. Everything but Post must run on the thread inside Run (or before it starts).
internal sealed unsafe class Tui : IDisposable
{
    private nint app;
    private GCHandle self;
    private readonly Lock postLock = new();
    // An exception thrown inside a callback can't cross into C: it stops the loop and Run rethrows it.
    private ExceptionDispatchInfo? failure;

    public event Action<UiEvent>? Event;

    private Tui(nint app)
    {
        this.app = app;
        self = GCHandle.Alloc(this);
        NativeMethods.SetCallback(app, &OnEvent, GCHandle.ToIntPtr(self));
    }

    // Null when there is no usable console.
    public static Tui? Create()
    {
        nint app = NativeMethods.Create();
        return app == 0 ? null : new Tui(app);
    }

    public void Run()
    {
        NativeMethods.Run(app);
        failure?.Throw();
    }

    public void Stop() => NativeMethods.Stop(app);

    // Runs `action` on the UI thread. Safe from any thread; dropped once the UI is gone.
    public void Post(Action action)
    {
        lock (postLock) {
            if (app == 0)
                return;
            GCHandle handle = GCHandle.Alloc((Action)(() => Guard(action)));
            NativeMethods.Post(app, &OnPost, GCHandle.ToIntPtr(handle));
        }
    }

    public void Dispose()
    {
        lock (postLock) {
            if (app == 0)
                return;
            NativeMethods.Destroy(app);
            app = 0;
        }
        self.Free();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnEvent(NativeEvent* native, nint userData)
    {
        var tui = (Tui)GCHandle.FromIntPtr(userData).Target!;
        var e = new UiEvent(native->Type, (long)native->Handle.Value, native->Key, native->Modifiers,
            native->Text == 0 ? null : Marshal.PtrToStringUTF8(native->Text), native->Index);
        tui.Guard(() => tui.Event?.Invoke(e));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnPost(nint app, nint userData)
    {
        GCHandle handle = GCHandle.FromIntPtr(userData);
        var action = (Action)handle.Target!;
        handle.Free();
        action();
    }

    private void Guard(Action action)
    {
        try {
            action();
        }
        catch (Exception e) {
            failure ??= ExceptionDispatchInfo.Capture(e);
            if (app != 0)
                NativeMethods.Stop(app);
        }
    }

    private static CLong H(long handle) => new((nint)handle);

    public long Root => (long)NativeMethods.Root(app).Value;

    public long Panel(long parent, bool row = false) =>
        (long)NativeMethods.PanelCreate(app, H(parent), row ? NativeMethods.RowLayout : NativeMethods.ColumnLayout).Value;
    public long TextView(long parent) => (long)NativeMethods.TextViewCreate(app, H(parent)).Value;
    public long TextBox(long parent) => (long)NativeMethods.TextBoxCreate(app, H(parent)).Value;
    public void TextBoxHidden(long box, bool hidden) => NativeMethods.TextBoxSetHidden(app, H(box), hidden ? 1 : 0);
    public long TextArea(long parent) => (long)NativeMethods.TextAreaCreate(app, H(parent)).Value;
    // Pastes with more than `lines` lines raise a Paste event on the area instead of being typed in.
    public void FoldPastes(long area, int lines) => NativeMethods.TextAreaFoldPastes(app, H(area), lines);
    public void Insert(long area, string text) => NativeMethods.TextAreaInsert(app, H(area), text);
    public long List(long parent) => (long)NativeMethods.ListCreate(app, H(parent)).Value;
    public long Spinner(long parent) => (long)NativeMethods.SpinnerCreate(app, H(parent)).Value;
    public long ScrollView(long parent) => (long)NativeMethods.ScrollViewCreate(app, H(parent)).Value;
    public long Message(long parent, string label, int color) => (long)NativeMethods.MessageCreate(app, H(parent), label, color).Value;
    // Starts closed; the title is its header line (SetTitle changes it).
    public long Expander(long parent, string title) => (long)NativeMethods.ExpanderCreate(app, H(parent), title).Value;
    public void ExpanderMarkColor(long expander, int color) => NativeMethods.ExpanderSetMarkColor(app, H(expander), color);
    public void Expand(long expander, bool expanded) => NativeMethods.ExpanderSetExpanded(app, H(expander), expanded ? 1 : 0);
    public long Choice(long parent, bool multi = false) => (long)NativeMethods.ChoiceCreate(app, H(parent), multi ? 1 : 0).Value;
    public long Buttons(long parent) => (long)NativeMethods.ButtonsCreate(app, H(parent)).Value;
    public long Completer(long parent, char trigger, bool atStart) =>
        (long)NativeMethods.CompleterCreate(app, H(parent), trigger, atStart ? 1 : 0).Value;
    public long Status(long parent) => (long)NativeMethods.StatusCreate(app, H(parent)).Value;

    public void Destroy(long panel) => NativeMethods.PanelDestroy(app, H(panel));

    // `fixedSize` > 0 cells, NativeMethods.SizeFit for the content's height, otherwise `flex` shares.
    public void SetSize(long panel, int fixedSize, int flex = 0) => NativeMethods.SetSize(app, H(panel), fixedSize, flex);
    public void SetBorder(long panel, bool enabled) => NativeMethods.SetBorder(app, H(panel), enabled ? 1 : 0);
    public void SetTitle(long panel, string title) => NativeMethods.SetTitle(app, H(panel), title);
    public void SetVisible(long panel, bool visible) => NativeMethods.SetVisible(app, H(panel), visible ? 1 : 0);
    public void SetColors(long panel, int fg, int bg) => NativeMethods.SetColors(app, H(panel), fg, bg);
    // 0 clears it.
    public void SetModal(long panel) => NativeMethods.SetModal(app, H(panel));
    public void SetEffect(long panel, BackgroundEffect effect) => NativeMethods.SetEffect(app, H(panel), (int)effect);

    // The colors every widget draws with, the screen's text and background included.
    public void SetTheme(Palette palette)
    {
        int[] colors = palette.ThemeColors();
        for (int role = 0; role < colors.Length; ++role)
            NativeMethods.SetThemeColor(app, role, colors[role]);
    }
    // rows > 0: a fitted or measured height is at most that; a text view with more lines scrolls.
    public void SetMaxSize(long panel, int rows) => NativeMethods.SetMaxSize(app, H(panel), rows);
    // A text taller than its rows: true shows its end (the default), false its start.
    public void FollowTail(long view, bool follow) => NativeMethods.TextFollowTail(app, H(view), follow ? 1 : 0);
    // A scrollbar column on the right of a text view, drawn while there's more than fits.
    public void TextScrollbar(long view, bool on = true) => NativeMethods.TextScrollbar(app, H(view), on ? 1 : 0);
    public void ExpanderBoxed(long expander, bool boxed = true) => NativeMethods.ExpanderSetBoxed(app, H(expander), boxed ? 1 : 0);
    // The title's first `chars` chars in `color`, bold (a tool's verb); the rest plain.
    public void ExpanderTitleAccent(long expander, int chars, int color) => NativeMethods.ExpanderSetTitleAccent(app, H(expander), chars, color);
    // A glyph on the message's first row instead of the bar ("" for the bar).
    public void MessageMark(long message, string mark) => NativeMethods.MessageSetMark(app, H(message), mark);
    public void SetShrink(long panel, bool shrinks) => NativeMethods.SetShrink(app, H(panel), shrinks ? 1 : 0);
    public void SetFocusable(long panel, bool focusable) => NativeMethods.SetFocusable(app, H(panel), focusable ? 1 : 0);
    // While it has the focus, Shift+Tab comes as a key event instead of moving the focus back.
    public void SetShiftTabToApp(long panel, bool enabled) => NativeMethods.SetShiftTabToApp(app, H(panel), enabled ? 1 : 0);
    public void Focus(long panel) => NativeMethods.SetFocus(app, H(panel));
    public void SetText(long panel, string text) => NativeMethods.SetText(app, H(panel), text);
    public void AppendText(long panel, string text) => NativeMethods.AppendText(app, H(panel), text);
    public void AppendStyled(long panel, string text, int fg, int attrs = 0) =>
        NativeMethods.AppendStyledText(app, H(panel), text, fg, Colors.Default, attrs);
    public void SetMarkdown(long panel, bool enabled) => NativeMethods.SetMarkdown(app, H(panel), enabled ? 1 : 0);

    public string GetText(long panel)
    {
        int size = NativeMethods.GetText(app, H(panel), null, 0);
        if (size <= 0)
            return "";
        var buffer = new byte[size + 1];
        fixed (byte* p = buffer)
            NativeMethods.GetText(app, H(panel), p, buffer.Length);
        return System.Text.Encoding.UTF8.GetString(buffer, 0, size);
    }

    public int ListAdd(long list, string item) => NativeMethods.ListAdd(app, H(list), item);
    public void ListClear(long list) => NativeMethods.ListClear(app, H(list));
    public void ListSelect(long list, int index) => NativeMethods.ListSetSelected(app, H(list), index);
    public void SetGap(long scrollView, int rows) => NativeMethods.ScrollViewSetGap(app, H(scrollView), rows);

    public int ChoiceAdd(long choice, string option) => NativeMethods.ChoiceAdd(app, H(choice), option);
    public void ChoiceClear(long choice) => NativeMethods.ChoiceClear(app, H(choice));
    public void ChoiceSetCustom(long choice, string? label, string? placeholder) =>
        NativeMethods.ChoiceSetCustom(app, H(choice), label, placeholder);
    public bool ChoiceChecked(long choice, int index) => NativeMethods.ChoiceGetChecked(app, H(choice), index) != 0;
    public void ChoiceCheck(long choice, int index, bool isChecked = true) =>
        NativeMethods.ChoiceSetChecked(app, H(choice), index, isChecked ? 1 : 0);
    public void ChoiceDropdown(long choice, bool dropdown) => NativeMethods.ChoiceSetDropdown(app, H(choice), dropdown ? 1 : 0);
    public void ChoiceFilterable(long choice, bool filterable) => NativeMethods.ChoiceSetFilterable(app, H(choice), filterable ? 1 : 0);
    public void ListFilterable(long list, bool filterable) => NativeMethods.ListSetFilterable(app, H(list), filterable ? 1 : 0);

    public void CompleterAttach(long completer, long textArea) => NativeMethods.CompleterAttach(app, H(completer), H(textArea));
    public void CompleterAdd(long completer, string label, string? description = null) =>
        NativeMethods.CompleterAdd(app, H(completer), label, description);
    // `arguments` ("[focus]") show dimmed after the label, and don't go in.
    public void CompleterAdd(long completer, string label, string arguments, string? description) =>
        NativeMethods.CompleterAddWithArguments(app, H(completer), label, arguments, description);
    // What `label`'s first argument takes: after "/label " they show, filtered as typed; Tab puts one in.
    public void CompleterChoices(long completer, string label, IEnumerable<string> choices) =>
        NativeMethods.CompleterSetChoices(app, H(completer), label, string.Join('\n', choices));
    public void CompleterClear(long completer) => NativeMethods.CompleterClear(app, H(completer));
    public void CompleterSubmits(long completer, bool enabled) => NativeMethods.CompleterSetSubmit(app, H(completer), enabled ? 1 : 0);

    public void Toast(string text, int durationMs = 3000, int color = Colors.Default) => NativeMethods.Toast(app, text, durationMs, color);
    // The bell, and a desktop notification (plus a flashing taskbar button on Windows) for System.
    public void Notify(string title, string body, NotifyFlags flags) => NativeMethods.Notify(app, title, body, (int)flags);
    public void StatusRight(long bar, string text) => NativeMethods.StatusSetRight(app, H(bar), text);
    public void StatusLeftColor(long bar, int color) => NativeMethods.StatusSetLeftColor(app, H(bar), color);
}
