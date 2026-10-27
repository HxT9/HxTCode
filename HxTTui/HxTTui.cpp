// HxTTui.cpp : Defines the exported functions for the DLL.
//
#include "HxTTui.h"
#include "TerminalFactory.h"

HxTTuiApp* HxTTui_create(void) {
	auto terminal = createTerminal();

	if (!terminal->initialize())
		return NULL;

	auto size = terminal->getSize();

	// Run UI event loop and render...

	terminal->shutdown();

	return nullptr;
}
