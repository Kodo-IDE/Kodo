// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "mainwindow.h"

#include <slint.h>

void status_wire(MainWindow& win)
{
    win.set_status_message("Welcome to Kodo!");
    klog("status", "status bar ready");
}
