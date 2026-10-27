#pragma once
#include <memory>

#include "Terminal.h"

std::unique_ptr<Terminal> createTerminal();