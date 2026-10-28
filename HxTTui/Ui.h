#pragma once
#include "Widgets.h"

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

    void resize(int width, int height);
    void markDirty() { dirty = true; }
    bool isDirty() const { return dirty; }

    // Routes the event to widgets. Whatever the app should see is appended to `out`.
    void dispatch(const TerminalEvent& event, UiEvents& out);

    // True while a visible widget animates: the run loop should then call tick() on a timer.
    bool animating() const;
    void tick(int64_t nowMs);

    // Lays out and draws if something changed. Returns the VT output to write (empty if nothing to do).
    std::string render();

    // The last rendered frame.
    const ScreenBuffer& screen() const { return front; }

private:
    void drawTree(const Panel& panel, const Rect& clip);
    Panel* hitTest(Panel& panel, int x, int y);
    void collectFocusable(Panel& panel, std::vector<Panel*>& out);
    bool isShown(const Panel* panel) const;
    void unregister(Panel& panel);
    static bool anyAnimating(const Panel& panel);
    bool tickTree(Panel& panel, int64_t nowMs);

    std::unique_ptr<Panel> rootPanel;
    std::unordered_map<long, Panel*> panels;
    long nextId = RootId + 1;
    Panel* focused = nullptr;
    // Got the last mouse press: drags and the release go to it until then.
    Panel* captured = nullptr;
    // Focus the scroll views were last asked to reveal.
    Panel* revealed = nullptr;

    ScreenBuffer front;
    ScreenBuffer back;
    int width = 0;
    int height = 0;
    bool dirty = true;
};
