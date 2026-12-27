// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "mainwindow.h"

#include <slint.h>

void editor_wire(MainWindow& win)
{
    win.set_editor_text("// Kodo, C++ rewrite.\n// Nothing here yet, have fun.\n");
    klog("editor", "opening text ready");
}
