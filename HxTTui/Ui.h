#pragma once
#include "Widgets.h"

#include <chrono>
#include <cstdint>
#include <functional>
#include <string>
#include <unordered_map>

// Owns the panel tree: layout, focus, event routing and rendering. Single-threaded.
class Ui {
public:
    static constexpr long RootId = 1;

    Ui();

    Panel& root() { return *rootPanel; }
    Panel* find(long id) const;

    // Creates a widget under `parentId`. Returns nullptr if the parent doesn't exist.
    template <class T>
    T* create(long parentId)
    {
        Panel* parent = find(parentId);
        if (!parent)
            return nullptr;

        long id = nextId++;
        auto* widget = static_cast<T*>(parent->add(std::make_unique<T>(id)));
        panels[id] = widget;
        markDirty();
        return widget;
    }

    // Deletes a panel and its children. The root can't be deleted.
    bool destroy(long id);

    Panel* focus() const { return focused; }
    void setFocus(Panel* panel);
    // Tab order is the tree's depth-first order.
    void focusNext(bool backwards = false);
    // While `panel` (a question waiting for its answer) is set and shown, the focus stays in it or its
    // children: clicks, Tab and setFocus elsewhere leave it where it is. nullptr clears it.
    void setModal(Panel* panel) { modal = panel; }
    // Focuses the nearest focusable panel past the focused one in the arrow's direction. False when there is none.
    bool focusToward(int arrow);

    void resize(int width, int height);
    void markDirty() { dirty = true; }
    bool isDirty() const { return dirty; }

    // Routes the event to widgets. Whatever the app should see is appended to `out`.
    // Ctrl+C with something selected raises Copy instead of reaching the app; a right click on a
    // text input focuses it and pastes what readClipboard gives.
    void dispatch(const TerminalEvent& event, UiEvents& out);
    // Milliseconds, for telling a scroll from the next one (tests set their own).
    std::function<int64_t()> now = [] {
        return std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now().time_since_epoch()).count();
    };
    // A wheel turn this long after the last, or this many cells away, starts a new scroll.
    static constexpr int64_t WheelPauseMs = 400;
    static constexpr int WheelMove = 2;

    std::function<std::string()> readClipboard;

    // A left drag selects the screen itself, across panels, like a terminal does. It stays until
    // the next press, a scroll or a resize. The text is what's shown, one line per row.
    bool hasSelection() const { return selected; }
    std::string selectedText() const;
    void clearSelection();

    // True while a visible widget animates or a toast is up: the run loop should then call tick() on a timer.
    bool animating() const;
    void tick(int64_t nowMs);

    // A short note in the top-right corner, drawn over everything. It goes away `durationMs` after
    // the next tick. At most MaxToasts stay up (the oldest goes first), newest at the bottom.
    static constexpr int MaxToasts = 4;
    void toast(std::string_view utf8, int durationMs = 3000, Color accent = Theme::BorderFocused);
    int toastCount() const { return static_cast<int>(toasts.size()); }

    // Lays out and draws if something changed. Returns the VT output to write (empty if nothing to do).
    std::string render();
    // Where the last render's time went, in ms (see HXTTUI_TRACE).
    struct FrameTimes { double layout = 0, draw = 0, diff = 0; };
    FrameTimes frameTimes() const { return times; }

    // The last rendered frame.
    const ScreenBuffer& screen() const { return front; }

private:
    FrameTimes times;
    void drawTree(const Panel& panel, const Rect& clip);
    Panel* hitTest(Panel& panel, int x, int y);
    void collectFocusable(Panel& panel, std::vector<Panel*>& out);
    // The selection's ends in reading order, as cell indices (y * width + x).
    std::pair<int, int> selectionSpan() const;
    void drawSelection();
    bool isShown(const Panel* panel) const;
    void unregister(Panel& panel);
    static bool anyAnimating(const Panel& panel);
    bool tickTree(Panel& panel, int64_t nowMs);
    void drawToasts();

    struct Toast {
        std::u32string text;
        Color accent;
        int durationMs;
        // Set by the first tick after it shows up.
        int64_t until = 0;
    };
    std::vector<Toast> toasts;

    std::unique_ptr<Panel> rootPanel;
    std::unordered_map<long, Panel*> panels;
    long nextId = RootId + 1;
    Panel* focused = nullptr;
    Panel* modal = nullptr;
    // Got the last mouse press: drags and the release go to it until then.
    Panel* captured = nullptr;
    // Took the last turn of the wheel: the next turns go to it while the mouse stays put and they
    // come quickly, so a box that comes under the mouse doesn't stop the chat scrolling.
    Panel* wheeled = nullptr;
    int wheelX = 0, wheelY = 0;
    int64_t wheelAt = 0;
    // Focus the scroll views were last asked to reveal.
    Panel* revealed = nullptr;

    ScreenBuffer front;
    ScreenBuffer back;
    int width = 0;
    int height = 0;
    bool dirty = true;

    // The press that may start a selection, and where the drag is now.
    bool selecting = false;
    bool selected = false;
    int selectFromX = 0, selectFromY = 0;
    int selectToX = 0, selectToY = 0;
};
