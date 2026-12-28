// Licensed under GPL-v3.0

#include "Infrastructure/Log.h"
#include "Infrastructure/Paths.h"
#include "Files/Explorer.h"
#include "Services/Process.h"
#include "Services/Project.h"
#include "mainwindow.h"

#include <slint.h>
#include <atomic>
#include <filesystem>
#include <memory>
#include <mutex>
#include <string>
#include <thread>

namespace {

std::atomic<bool> g_running{false};

struct OutputQueue {
    std::mutex mutex;
    std::string pending;
    bool scheduled = false;
};

}

void compiler_refresh(MainWindow& win)
{
    std::filesystem::path workspace = explorer_root();
    std::filesystem::path current = path_from_utf8(std::string(win.get_current_path()));
    ProjectInfo info = find_project(workspace, current);
    if (!info.found) {
        win.set_project_badge("PRJ");
        win.set_project_label("No project found");
        return;
    }
    win.set_project_badge(slint::SharedString(info.badge.c_str()));
    std::string label = "Project: " + info.name + " (" + info.kind + ")";
    win.set_project_label(slint::SharedString(label.c_str()));
}

void compiler_run(const slint::ComponentWeakHandle<MainWindow>& weak, bool build)
{
    auto ui = weak.lock();
    if (!ui) {
        return;
    }

    if (g_running.exchange(true)) {
        (*ui)->set_status_message("A build or run is already in progress");
        return;
    }

    std::filesystem::path workspace = explorer_root();
    std::filesystem::path current = path_from_utf8(std::string((*ui)->get_current_path()));
    ProjectInfo info = find_project(workspace, current);
    if (!info.found) {
        g_running = false;
        (*ui)->set_status_message("No project file found in the open folder");
        klog("compiler", "no project file found (workspace=%s, current=%s)", workspace.string().c_str(), current.string().c_str());
        return;
    }

    const std::string command = build ? info.build_command : info.run_command;
    if (command.empty()) {
        g_running = false;
        std::string msg = std::string(build ? "No build" : "No run") + " command for " + info.name;
        (*ui)->set_status_message(msg.c_str());
        (*ui)->set_output_title(slint::SharedString((std::string(build ? "Build" : "Run") + " - " + info.name).c_str()));
        (*ui)->set_output_text(slint::SharedString((msg + "\n").c_str()));
        (*ui)->set_output_visible(true);
        klog("compiler", "%s", msg.c_str());
        return;
    }

    std::string title = std::string(build ? "Build" : "Run") + " - " + info.name;
    std::string verb = build ? "Building " : "Running ";
    std::string started = verb + info.name + "...";
    (*ui)->set_output_title(slint::SharedString(title.c_str()));
    (*ui)->set_output_text("");
    (*ui)->set_output_visible(true);
    (*ui)->set_status_message(slint::SharedString(started.c_str()));
    klog("compiler", "%s %s in %s: %s", build ? "building" : "running", info.name.c_str(), info.root.string().c_str(), command.c_str());

    std::filesystem::path cwd = info.root;
    std::string project_name = info.name;
    slint::ComponentWeakHandle<MainWindow> weak_copy = weak;
    auto queue = std::make_shared<OutputQueue>();
    std::thread([weak_copy, queue, command, cwd, project_name, build]() {
        auto append = [weak_copy, queue](const std::string& line) {
            {
                std::lock_guard<std::mutex> lock(queue->mutex);
                if (!queue->pending.empty()) {
                    queue->pending += '\n';
                }
                queue->pending += line;
                if (queue->scheduled) {
                    return;
                }
                queue->scheduled = true;
            }
            slint::invoke_from_event_loop([weak_copy, queue]() {
                std::string chunk;
                {
                    std::lock_guard<std::mutex> lock(queue->mutex);
                    chunk.swap(queue->pending);
                    queue->scheduled = false;
                }
                if (chunk.empty()) {
                    return;
                }
                auto handle = weak_copy.lock();
                if (!handle) {
                    return;
                }
                std::string next((*handle)->get_output_text());
                if (!next.empty()) {
                    next += '\n';
                }
                next += chunk;
                (*handle)->set_output_text(slint::SharedString(next.c_str()));
            });
        };

        append("> " + command);
        const int code = run_command_streaming(command, cwd, append);
        append("");
        append(code == 0 ? "Finished with exit code 0." : "Finished with exit code " + std::to_string(code) + ".");

        slint::invoke_from_event_loop([weak_copy, code, build, project_name]() {
            g_running = false;
            auto handle = weak_copy.lock();
            if (!handle) {
                return;
            }
            std::string msg = std::string(build ? "Build " : "Run ") + (code == 0 ? "finished" : "failed") +
                " for " + project_name + " (exit code " + std::to_string(code) + ")";
            (*handle)->set_status_message(slint::SharedString(msg.c_str()));
            klog("compiler", "%s", msg.c_str());
        });
    }).detach();
}

void compiler_wire(const slint::ComponentWeakHandle<MainWindow>& weak)
{
    auto ui = weak.lock();
    if (!ui) {
        return;
    }
    (*ui)->on_output_close([weak]() {
        if (auto handle = weak.lock()) {
            (*handle)->set_output_visible(false);
        }
    });
}
