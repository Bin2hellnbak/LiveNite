#pragma once
// 12.61: The Device. Epic's calendar entry FCD01 counted down to the event. Every player's game watched it:
// the timer manager in the Agency's map drew the digits, and the hologram clock over the Agency appeared,
// with its music for the last two minutes. LiveNite's timer writes that entry into the calendar the login
// server sends (timeline.js), then has every game read the calendar again, as Epic's servers did.
#include "LiveNiteTheEnd.h"

namespace LiveNite
{
    // Writes when FCD01 began and ends.
    inline bool WriteDeviceClock(const std::string& since, const std::string& until) { return WriteCalendar(since + " " + until); }

    inline bool deviceClockSet = false, deviceClockZero = false;
    inline std::string deviceClockSince;
    inline void ResetDeviceClock() { deviceClockSet = deviceClockZero = false; }

    inline void TickDeviceClock()
    {
        if (!Globals::bGoingToPlayEvent) return;
        if (config->timerState == 1 && !deviceClockSet && eventDue > GetTickCount64())
        {
            const double left = (eventDue - GetTickCount64()) / 1000.0;
            deviceClockSet = true;
            deviceClockSince = CalendarTime(0);
            const bool sent = WriteDeviceClock(deviceClockSince, CalendarTime(left));
            LOG_INFO(LogDev, "LiveNite: Device clock set to {} seconds, sent to every game {}", (int)left, sent);
        }
        // The clock reaches zero as the event starts, also when the host starts it early. The event script
        // then fades the hologram out itself.
        if (config->timerState == 2 && deviceClockSet && !deviceClockZero)
        {
            deviceClockZero = true;
            WriteDeviceClock(deviceClockSince, CalendarTime(0));
            LOG_INFO(LogDev, "LiveNite: Device clock reached zero");
        }
    }
}