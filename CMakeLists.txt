# Linux / macOS build. On Windows use HxTCode.slnx.
cmake_minimum_required(VERSION 3.16)
project(HxTCode CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(HxTTui SHARED
    HxTTui/Clipboard.cpp
    HxTTui/AgentWidgets.cpp
    HxTTui/Components.cpp
    HxTTui/Effects.cpp
    HxTTui/Highlight.cpp
    HxTTui/HxTTui.cpp
    HxTTui/InputParser.cpp
    HxTTui/Markdown.cpp
    HxTTui/ScreenBuffer.cpp
    HxTTui/TerminalFactory.cpp
    HxTTui/TerminalPosix.cpp
    HxTTui/Ui.cpp
    HxTTui/Unicode.cpp
    HxTTui/Widgets.cpp
)
target_include_directories(HxTTui PUBLIC HxTTui)
# Only the C API (HXTTUI_API) is exported.
set_target_properties(HxTTui PROPERTIES CXX_VISIBILITY_PRESET hidden VISIBILITY_INLINES_HIDDEN ON)
find_package(Threads REQUIRED)
target_link_libraries(HxTTui PRIVATE Threads::Threads)

add_executable(HxTTui_TestConsole HxTTui_TestConsole/HxTTui_TestConsole.cpp)
target_link_libraries(HxTTui_TestConsole PRIVATE HxTTui Threads::Threads)
