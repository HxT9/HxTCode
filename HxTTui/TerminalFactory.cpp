#include "TerminalFactory.h"

#ifdef _WIN32
#include "TerminalWindows.h"
#else
#include "TerminalPosix.h"
#endif

std::unique_ptr<Terminal> createTerminal()
{
#ifdef _WIN32
    return std::make_unique<TerminalWindows>();
#else
    return std::make_unique<TerminalPosix>();
#endif
}