// Copyright (C) 2026 EncidXVII
// SPDX-License-Identifier: GPL-3.0-only

#include "common.h"
#include <openxr/openxr_reflection.h>
#include <cstdarg>
#include <cstdio>
#include <share.h>
#include <deque>
#include <mutex>
#include <string>

namespace {
std::mutex g_mutex;
std::deque<std::string> g_lines;
}

// Render-thread and hook code cannot call into managed logging; lines are drained by the plugin each frame.
void prx_log(const char* fmt, ...) {
    char buf[1024];
    va_list args;
    va_start(args, fmt);
    vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);
    std::lock_guard lock(g_mutex);
    if (g_lines.size() < 256) g_lines.emplace_back(buf);
    // Tests: PORTXR_LOG_FILE gets every line at once, so the last one before a crash survives.
    static FILE* file = [] {
        char path[MAX_PATH];
        return GetEnvironmentVariableA("PORTXR_LOG_FILE", path, MAX_PATH) ? _fsopen(path, "a", _SH_DENYNO) : nullptr;
    }();
    if (file) fprintf(file, "%s\n", buf), fflush(file);
}

// The result's name from the headers: xrResultToString needs an instance, and the failures that matter most (no
// instance, no session) come before there is one. Logs said "xrCreateInstance failed: ? (-10)".
const char* result_name(XrResult r) {
    switch (r) {
#define PRX_RESULT_CASE(name, value) \
    case name: return #name;
        XR_LIST_ENUM_XrResult(PRX_RESULT_CASE)
#undef PRX_RESULT_CASE
    default: return "?";
    }
}

bool xr_ok(XrResult r, const char* what) {
    if (XR_SUCCEEDED(r)) return true;
    const char* name = result_name(r);
    prx_log("%s failed: %s (%d)", what, name, (int)r);
    // The runtime crashed or was closed: stop the frame loop so the plugin can tear down and retry.
    if (r == XR_ERROR_INSTANCE_LOST || r == XR_ERROR_SESSION_LOST || r == XR_ERROR_RUNTIME_FAILURE)
        g_xr.state = StateFailed;
    return false;
}

PRX_API int32_t prx_poll_log(char* out, int32_t capacity) {
    std::lock_guard lock(g_mutex);
    if (g_lines.empty()) return 0;
    snprintf(out, capacity, "%s", g_lines.front().c_str());
    g_lines.pop_front();
    return 1;
}
