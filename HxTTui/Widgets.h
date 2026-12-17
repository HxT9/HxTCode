#pragma once
#include "Effects.h"
#include "Markdown.h"
#include "ScreenBuffer.h"
#include "Theme.h"
#include "Terminal.h"

#include <algorithm>
#include <cstdint>
#include <memory>
#include <string>
#include <string_view>
#include <vector>

// What the UI hands to the app: a terminal event no widget used, or something a widget produced.
struct UiEvent {
    enum class Kind {
        Terminal,
        // Text box / text area: Enter pressed, `text` holds the content.
        Submit,
        // List: selection moved, `index` is the new one.
        Select,
        // List: Enter or a click on the selected item.
        Activate,
        // Ctrl+C with text selected (on screen, or marked in an input): `text` holds it, already on the clipboard.
        Copy,
        // Expander: opened or closed, `index` is 1 when open.
        Toggle,
        // Question form: the user backed out (Cancel or Esc).
        Cancel,
        // Text view: a link was clicked, `text` holds its URL (the app opens it).
        Link,
        // Text area with a completer: the word being completed changed, `text` holds it without the
        // trigger and `source` is the completer, so the app can refill its items.
        Query,
        // Text area: typing or a paste changed the text, `text` holds it (setText doesn't raise it).
        Change,
        // Text area: a paste longer than its foldPastesOver lines, `text` holds it; it wasn't typed in.
        Paste
    };

    Kind kind = Kind::Terminal;
    long source = 0;
    TerminalEvent terminal{ TerminalEventType::Key };
    std::string text;
    int index = -1;
};

using UiEvents = std::vector<UiEvent>;

enum class Direction { Column, Row };


class Panel {
public:
    explicit Panel(long id) : panelId(id) {}
    virtual ~Panel() = default;

    long id() const { return panelId; }
    Panel* parent() const { return parentPanel; }
    const std::vector<std::unique_ptr<Panel>>& children() const { return childPanels; }
    Panel* add(std::unique_ptr<Panel> child);
    // Detaches a direct child and hands it back (nullptr if it isn't one).
    std::unique_ptr<Panel> remove(Panel* child);

    // Layout, set by the app. fixedSize > 0 takes that many cells along the parent's direction,
    // FitContent takes the height the panel measures (in a column), otherwise the panel shares the
    // leftover space by flex weight.
    static constexpr int FitContent = -1;
    Direction direction = Direction::Column;
    int fixedSize = 0;
    int flex = 1;
    // With FitContent: gives up rows when the column is too short, so the panels after it still fit.
    bool shrinks = false;
    // > 0: a fitted or measured height (in a column) is at most this many rows. A text view that
    // gets fewer rows than its text scrolls.
    int maxSize = 0;
    // Moves on the background, under the content (it animates while on). See Effects.h.
    Effect effect = Effect::None;
    bool border = false;
    bool visible = true;
    // Lets the app opt a widget out of focus (e.g. a status bar).
    bool canFocus = true;
    // While focused, Shift+Tab goes to the app instead of moving the focus back.
    bool shiftTabToApp = false;
    std::u32string title;
    Style style;

    Rect rect() const { return area; }
    // Takes `r` without laying out the children: a scroll view's child far off screen. Its
    // children keep their old rects; nothing below it is drawn, clicked or found (see isParked).
    void park(const Rect& r) { area = r; parked = true; }
    bool isParked() const { return parked; }
    // Set by the UI while it lays out: the focused panel, and the part of the screen that shows
    // (a scroll view narrows it to its viewport for its children). Scroll views and messages lay
    // out in full the children in it and the one holding the focus, and park the rest.
    // `layoutAll`: none parked.
    static inline const Panel* layoutFocus = nullptr;
    static inline Rect layoutClip{ 0, 0, 1 << 20, 1 << 20 };
    static inline bool layoutAll = false;

    // Its height in a column at `width`, kept until touch(): a scroll view's children, so a frame
    // measures only the messages that changed, not the whole chat.
    int heldHeight(int width) const;
    // Something that may change its height changed (text, children, a setting, a key or click):
    // the heights kept for it and its parents are dropped. The app's calls, input, new or removed
    // children, text and folding do it.
    void touch();
    Rect contentRect() const { return contentIn(area); }
    // The part of `outer` that holds the children (or the widget's own content).
    virtual Rect contentIn(const Rect& outer) const { return border ? outer.inset(1) : outer; }
    // Takes the rect, then lays the children out in a column or a row.
    virtual void layout(const Rect& r);
    // Height the panel wants at `width`, used by scroll views. A plain panel adds up its children.
    virtual int measure(int width) const;
    // False hides the children (a closed expander): not drawn, not focusable, not clickable.
    virtual bool showsChildren() const { return true; }
    // Where the children may draw: the content, unless the panel places them elsewhere.
    virtual Rect childArea() const { return contentRect(); }
    // `descendant` just got the focus: scroll so it can be seen. True when something moved.
    // A plain column scrolls when its children don't fit (see layout).
    virtual bool reveal(const Panel& descendant);

    virtual bool focusable() const { return false; }
    // An arrow the focused panel doesn't use moves the focus to the next panel that way, unless this says no.
    virtual bool arrowsMoveFocus() const { return true; }
    // The focus just moved away from this panel.
    virtual void onBlur() {}
    // What Ctrl+C copies from this panel: its selected text, empty when nothing is selected.
    virtual std::string copyText() const { return {}; }
    // A right click pastes the clipboard into it.
    virtual bool pastesOnRightClick() const { return false; }
    // A left drag starting at (x, y) is the panel's own (it marks its text, moves a scrollbar...)
    // instead of starting a screen selection.
    virtual bool selectsWithMouse(int /*x*/, int /*y*/) const { return false; }
    virtual void draw(Painter& painter, bool focused) const;

    // Return true when the event was used. Widgets may push events for the app into `out`.
    virtual bool onKey(const TerminalEvent& /*event*/, UiEvents& /*out*/) { return false; }
    // A plain column that doesn't fit scrolls with the wheel.
    virtual bool onMouse(const TerminalEvent& event, UiEvents& out);
    virtual bool onPaste(const std::string& /*utf8*/, UiEvents& /*out*/) { return false; }

    // Absolute cursor position while focused; false hides the cursor.
    virtual bool cursor(int& /*x*/, int& /*y*/) const { return false; }

    // Animated widgets: while animating() is true the UI calls animate() on a timer.
    // animate returns true when the widget needs a redraw.
    virtual bool animating() const { return effect != Effect::None; }
    virtual bool animate(int64_t nowMs);

protected:
    void setRect(const Rect& r) { area = r; parked = false; }
    // Lays `child` out at `r`, or parks it there when it's out of sight (see layoutClip).
    static void place(Panel& child, const Rect& r);
    // Size along the main axis of each child when there are `total` cells (0 for hidden ones).
    // `cross` is the other axis, which FitContent children are measured at. A column whose fixed
    // and fitted children don't fit even after shrinking gives every child its own height instead
    // (flex ones what they measure, at most `total`) and sets `overflow`: the sizes add up to more.
    std::vector<int> childSizes(int total, int cross, bool* overflow = nullptr) const;
    // Height a child takes in a column: fixed, fitted or measured.
    static int stackedHeight(const Panel& child, int width);
    // measure(), held to maxSize.
    int cappedMeasure(int width) const;
    // Rows the frame (border, header...) takes around the content at `width`.
    int frameHeight(int width) const;
    int contentWidth(int width) const;

private:
    long panelId;
    Panel* parentPanel = nullptr;
    std::vector<std::unique_ptr<Panel>> childPanels;
    Rect area;
    bool parked = false;
    mutable int heldWidth = -1;
    mutable int held = 0;
    // A column too tall for its rect: its children's total height (0 when they fit), and how far it's scrolled.
    int overflowRows = 0;
    int scrollRows = 0;
    bool scrollColumn(int rows);
    // The effect's frame last animated to (time / Effects::frameMs).
    int64_t effectFrame = 0;
};

// A wrapped row: [start, end) indices into the source text.
struct LineSpan {
    size_t start;
    size_t end;
};

// Word-wraps text to `width` columns (wide chars count double). Words longer than a line are split.
std::vector<LineSpan> wrapLines(std::u32string_view text, int width);
std::vector<std::u32string> wrapText(std::u32string_view text, int width);

// Scrollable read-only text, sticks to the bottom while new text arrives (chat log style).
// Each char carries its own style; with `markdown` on, the text is rendered as markdown.
class TextView : public Panel {
public:
    using Panel::Panel;

    void setText(std::string_view utf8);
    void append(std::string_view utf8, const Style& style = {});
    const std::u32string& text() const { return content; }

    void setMarkdown(bool enabled);
    bool markdown() const { return markdownEnabled; }

    // Shows a unified diff: line numbers, added lines green, removed ones red. Replaces the text.
    void setDiff(std::string_view unifiedDiff);

    bool focusable() const override { return canFocus; }
    void draw(Painter& painter, bool focused) const override;
    // Scroll keys and the wheel are left to the parent when there's nothing to scroll.
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    // All its wrapped lines.
    int measure(int width) const override;

    // Mouse selection is the Ui's (it spans panels); a click without a drag on a link raises Link.

    // On (the default): shows the end, and new text keeps it there. Off: starts at the top.
    void setFollowTail(bool on) { followTail = on; if (!on) scroll = 0; }
    // A column on the right for a scrollbar, drawn while there's more than fits.
    bool scrollbar = false;
    Rect contentIn(const Rect& outer) const override;

    // Wrapped lines at `width` (of the text itself, without the frame).
    int linesAt(int width) const { return static_cast<int>(rendered(width).lines.size()); }
    // Wrapped lines at the current width.
    int lineCount() const { return static_cast<int>(rendered(contentRect().width).lines.size()); }
    // First visible wrapped line.
    int scrollTop() const;

private:
    struct Rendered {
        std::u32string text;
        std::vector<Style> styles;
        std::vector<LineSpan> lines;
    };

    // Display text and wrapped lines. Appends only redo the tail: markdown from its last restart
    // point, wrapping from the first changed line.
    const Rendered& rendered(int width) const;
    void scrollBy(int lines);
    int maxScroll() const;
    // content[from..] changed.
    void changed(size_t from) { dirtyFrom = std::min(dirtyFrom, from); touch(); }
    // What's drawn: the rendered markdown, or the content itself.
    std::u32string_view displayText() const;
    // Display text index of the cluster in cell (x, y). Rows past the text give its end.
    size_t indexAt(int x, int y) const;
    // Link id of the char in cell (x, y), 0 if none.
    uint32_t linkAt(int x, int y) const;

    std::u32string content;
    std::vector<Style> styles;
    bool markdownEnabled = false;
    int scroll = 0;
    bool followTail = true;

    mutable Rendered cache;
    mutable Rendered scratch;
    mutable size_t dirtyFrom = 0;
    mutable int cacheWidth = -1;
    mutable MarkdownResume resume;
    mutable bool markdownUsesWidth = false;

    // A left press landed inside, so its release may open a link.
    bool pressed = false;
};

// Single-line input. Enter submits the text and clears the box.
class TextBox : public Panel {
public:
    using Panel::Panel;

    void setText(std::string_view utf8);
    std::string text() const;
    int cursorPos() const { return caret; }
    // What Shift+arrows marked, empty when nothing is.
    std::string selectedText() const;
    std::string copyText() const override { return hidden ? std::string() : selectedText(); }
    bool pastesOnRightClick() const override { return true; }
    bool selectsWithMouse(int, int) const override { return true; }

    // For secrets (an API key): a dot per char on screen, and copying gives nothing.
    bool hidden = false;

    bool focusable() const override { return canFocus; }
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onPaste(const std::string& utf8, UiEvents& out) override;
    // A click puts the caret there, a drag marks text, Shift+click extends.
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    bool cursor(int& x, int& y) const override;
    int measure(int width) const override { return 1 + frameHeight(width); }

private:
    int viewStart() const;
    // What's drawn: the text, or as many dots when hidden (same indexes either way).
    const std::u32string& shown() const;

    std::u32string content;
    mutable std::u32string dots;
    int caret = 0;
    // The selection's other end, -1 when there is none.
    int anchor = -1;
    mutable int scrollX = 0;
};

class Completer;

// Multi-line input that wraps. Enter submits; Shift+Enter or Ctrl+Enter inserts a newline.
// Up/Down at the first/last line are left to the app (e.g. for prompt history).
class TextArea : public Panel {
public:
    using Panel::Panel;
    ~TextArea() override;

    void setText(std::string_view utf8);
    std::string text() const;
    int cursorPos() const { return caret; }
    // Types `utf8` at the caret, over what's marked. Like setText, it raises no Change.
    void insert(std::string_view utf8);
    // Pastes with more lines than this go to the app as a Paste event instead (0: never).
    int foldPastesOver = 0;
    // What Shift+arrows marked, empty when nothing is.
    std::string selectedText() const;
    std::string copyText() const override { return selectedText(); }
    bool pastesOnRightClick() const override { return true; }
    bool selectsWithMouse(int, int) const override { return true; }

    bool focusable() const override { return canFocus; }
    // Up/Down past the first/last line belong to the app (prompt history).
    bool arrowsMoveFocus() const override { return false; }
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onPaste(const std::string& utf8, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    bool cursor(int& x, int& y) const override;
    // Its wrapped lines, at least one.
    int measure(int width) const override;

    // Pop-up lists this area drives (see Completer). Unlinked on either side's destruction.
    void addCompleter(Completer* completer);
    void removeCompleter(Completer* completer);
    // Replaces the word being completed with the completer's pick; `andSubmit` then submits the text.
    void accept(Completer& completer, bool andSubmit, UiEvents& out);

private:
    bool editKey(const TerminalEvent& event, UiEvents& out);
    void submit(UiEvents& out);
    // Wrapped row holding the caret and the caret's column in it.
    void caretRowColumn(const std::vector<LineSpan>& lines, int& row, int& column) const;
    bool moveVertical(int delta, bool extend);
    // Index of the wrapped row `row`'s cluster at `column`.
    size_t indexAt(const std::vector<LineSpan>& lines, int row, int column) const;
    int viewTop(int caretRow) const;
    // Where the word `completer` completes starts (at its trigger), npos when the caret isn't in one.
    size_t tokenStart(const Completer& completer) const;
    // The caret is in the arguments of "/name ...", a command `completer` has that takes some: its entry,
    // where the word at the caret starts, and whether it's the first argument.
    bool argumentsAt(const Completer& completer, int& entry, size_t& wordStart, bool& first) const;
    // Shows, filters or hides each completer for the word at the caret.
    void updateCompleters(UiEvents* out);
    // Up/Down/Tab/Enter/Esc while a completer is up.
    bool completerKey(const TerminalEvent& event, UiEvents& out);

    std::u32string content;
    int caret = 0;
    // The selection's other end, -1 when there is none.
    int anchor = -1;
    mutable int scrollY = 0;
    std::vector<Completer*> completers;
    void changed(UiEvents& out) const;
    // Text set from outside (a prompt from the history) doesn't pop the completers up until it's edited.
    bool completersQuiet = false;
};

// Selectable list of single-line items.
class ListView : public Panel {
public:
    using Panel::Panel;

    // Typing shows only the items containing what was typed (on a "Filter:" line on top);
    // Backspace edits it, Esc clears it. Indices stay the items' own.
    bool filterable = false;
    const std::u32string& filterText() const { return filter; }

    int addItem(std::string_view utf8);
    void setItem(int index, std::string_view utf8);
    void removeItem(int index);
    void clear();
    int count() const { return static_cast<int>(items.size()); }

    int selected() const { return selection; }
    // Emits Select into `out` when the selection changes and `out` is given.
    void select(int index, UiEvents* out = nullptr);

    bool focusable() const override { return canFocus; }
    void draw(Painter& painter, bool focused) const override;
    bool onKey(const TerminalEvent& event, UiEvents& out) override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    int measure(int width) const override;

    int scrollTop() const;

protected:
    // Items passing the filter, by index.
    std::vector<int> shownItems() const;
    int filterRows() const { return filter.empty() ? 0 : 1; }
    // A new filter jumps to the first match.
    void setFilter(std::u32string text, UiEvents* out);

    std::vector<std::u32string> items;
    int selection = -1;
    mutable int scroll = 0;
    std::u32string filter;
};

// Pop-up list of completions for a text area: "/" commands, "@" files and the like.
// Put it next to the area (usually right above it, sized FitContent) and hand it to
// TextArea::addCompleter. It stays hidden until the word at the caret starts with `trigger`; then it
// shows the entries matching what follows (prefix first, then substring, then letters in order;
// when no label matches, the descriptions that contain it).
// An entry may have arguments ("[focus]"): they show dimmed after its label, aren't matched, and
// don't go in.
// Up/Down pick, Tab or Enter (or a click) puts the pick in, Esc closes it. Never takes the focus.
// Each change of the typed word raises Query, so the app can refill the entries (e.g. list a folder).
class Completer : public ListView {
public:
    explicit Completer(long id);
    ~Completer() override;

    char32_t trigger = U'/';
    // Only at the very start of the input (commands), or at the start of any word (files).
    bool startOnly = true;
    // Enter puts the pick in and submits right away (commands run at once).
    bool submitOnAccept = false;
    int maxRows = 8;

    void addEntry(std::string_view label, std::string_view description = {}, std::string_view arguments = {});
    // The values the entry's first argument takes: after "/label " they show, filtered by the word typed.
    void setChoices(std::string_view label, const std::vector<std::string>& choices);
    // The entry called `label` (ignoring case) if it takes arguments, else -1.
    int argumentsOf(std::u32string_view label) const;
    // After "/label ": the entry's argument choices matching `word` (when it's the first argument), or
    // else one row with the entry and its arguments, as a hint.
    void showArguments(int entry, std::u32string_view word, bool first);
    // The entry whose arguments show (-1: the list of entries), and whether that's only the hint row.
    int argumentEntry = -1;
    bool hinting = false;
    // Esc closed the arguments; they stay closed until the caret leaves the command's arguments.
    bool argumentsDismissed = false;
    void clearEntries();
    int entryCount() const { return static_cast<int>(entries.size()); }

    // Keeps the entries matching `query`, best first, and selects the first one.
    void filter(std::u32string_view query);
    const std::u32string& query() const { return currentQuery; }
    // Label of the selected match, empty if nothing matches.
    std::u32string selectedLabel() const;

    // Set by the text area: the caret is in a word this completer handles.
    bool active = false;
    // The word start Esc closed it at; it stays closed until the caret leaves that word.
    size_t dismissedAt = std::u32string::npos;
    TextArea* owner = nullptr;

    bool focusable() const override { return false; }
    void draw(Painter& painter, bool focused) const override;
    bool onMouse(const TerminalEvent& event, UiEvents& out) override;
    // maxRows while open, empty ones too (more scroll): the prompt doesn't move as the matches change.
    int measure(int width) const override { return maxRows + frameHeight(width); }

private:
    struct Entry {
        std::u32string label;
        std::u32string description;
        std::u32string arguments;
        std::vector<std::u32string> choices;
    };

    std::vector<Entry> entries;
    // Entry index of each shown item.
    std::vector<int> shown;
    std::u32string currentQuery;
};

// Activity indicator with a label. Spins while active.
class Spinner : public Panel {
public:
    using Panel::Panel;

    static constexpr int FrameMs = 80;
    static constexpr int FrameCount = 10;
    // The spinner char for a frame (any int, wraps around).
    static char32_t glyph(int frame);

    void setLabel(std::string_view utf8);
    void setActive(bool active);
    bool active() const { return running; }
    int frame() const { return currentFrame; }

    void draw(Painter& painter, bool focused) const override;
    int measure(int width) const override { return 1 + frameHeight(width); }
    bool animating() const override { return running; }
    bool animate(int64_t nowMs) override;

private:
    std::u32string label;
    bool running = true;
    int currentFrame = 0;
};
