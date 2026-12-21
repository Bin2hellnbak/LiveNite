#pragma once
// Fortnite's calendar, as LiveNite's login server sends it (timeline.js). Times that change while the match runs
// go into the file LIVENITE_CALENDAR names; the server then has every game read the calendar again, as Epic's
// servers did.
#include "LiveNiteButterfly.h"
#include <cstdio>
#include <cstdlib>

namespace LiveNite
{
    // The server and every player read the calendar again.
    inline bool RefreshCalendar()
    {
        auto state = GetWorld() ? GetWorld()->GetGameState() : nullptr;
        auto refresh = state ? state->FindFunction("Client_RefreshEventCalendar") : nullptr;
        if (!refresh) { LOG_INFO(LogDev, "LiveNite: calendar refresh not found"); return false; }
        unsigned char params[64]{};
        state->ProcessEvent(refresh, params);
        LOG_INFO(LogDev, "LiveNite: asked every game to read the calendar again");
        return true;
    }

    // A time this many seconds from now, as the calendar writes it.
    inline std::string CalendarTime(double fromNow)
    {
        FILETIME now; GetSystemTimeAsFileTime(&now);
        ULARGE_INTEGER ticks{ { now.dwLowDateTime, now.dwHighDateTime } };
        ticks.QuadPart += (ULONGLONG)(fromNow * 10000000.0);
        FILETIME then{ ticks.LowPart, ticks.HighPart };
        SYSTEMTIME t; FileTimeToSystemTime(&then, &t);
        char text[32];
        snprintf(text, sizeof text, "%04d-%02d-%02dT%02d:%02d:%02d.%03dZ", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
        return text;
    }

    // Writes the times, separated by spaces, then has every game read the calendar again.
    inline bool WriteCalendar(const std::string& times)
    {
        const char* path = getenv("LIVENITE_CALENDAR");
        if (!path || !*path) return false;
        FILE* file = nullptr;
        if (fopen_s(&file, path, "wb") || !file) return false;
        fprintf(file, "%s", times.c_str());
        fclose(file);
        return RefreshCalendar();
    }
}