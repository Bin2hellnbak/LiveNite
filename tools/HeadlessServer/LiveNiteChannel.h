#pragma once
#include <unordered_set>
#include <Windows.h>
#include <string>
#include <string_view>

namespace LiveNite
{
// Levels that are loaded but only come into play later. No loot is put out in them until then.
inline std::unordered_set<const void*> waitingLevels;

    // Keep the values and offsets in sync with MatchControls.cs. The host owns
    // the mapping and writes only while no extended request is outstanding.
    enum Signal { Attached, Ready, Bus, BusDone, BusDenied, Event, EventDone, EventDenied,
                  Request, Accepted, Denied, Count };
    enum Command { StartZone = 2, PauseZone, SkipZone, StartShrink, SkipShrink,
                   ClearBuilds, RestartRound, ApplyRules, ToggleGlider, ToggleRespawn };
    struct Settings
    {
        int version, playlist, minimumPlayers, seconds, shield, siphon, flags, command;
        volatile int players, phase, capabilities, protocol;
        int delaySeconds;
        volatile int timerState; // 0 waiting, 1 running, 2 launched, 3 missed
        // Only the original 10.40 red vs blue mode needs the event playlist for team assignment.
        bool UseEventTeams() const { return version == 1040 && playlist == 3; }
        // Marshmello only plays in the concert's own playlist, which has its own two big teams.
        bool Showtime() const { return version == 730 && playlist == 3; }
        // So does Star Wars: Live at Risky Reels.
        bool Galileo() const { return version == 1130 && playlist == 3; }
        // The Device played in its own mode: two teams of up to 32, with respawning.
        bool Fritter() const { return version == 1261 && playlist == 3; }
        bool Valid() const
        {
            return version >= 100 && version <= 9999 && delaySeconds >= 0 && delaySeconds <= 86400
                && playlist >= 0 && playlist <= (version == 1040 || version == 730 || version == 1130 || version == 1261 ? 3 : 2) && minimumPlayers >= 1 && minimumPlayers <= 100
                && seconds >= 1 && seconds <= 120 && shield >= 0 && shield <= 100
                && siphon >= 0 && siphon <= 200 && flags >= 0 && flags <= 7;
        }
    };
    static_assert(sizeof(Settings) == 56);
    inline Settings* config = nullptr;
    inline HANDLE signals[Count]{};
    inline ULONGLONG eventDue = 0; // When the timer starts the event, while timerState is 1.

    inline bool Connect(double version)
    {
        wchar_t name[96]{};
        auto size = GetEnvironmentVariableW(L"LIVENITE_MATCH_CHANNEL", name, 96);
        if (!size || size >= 96 || !std::wstring_view(name).starts_with(L"Local\\LiveNite.Match."))
            return false;
        auto mapping = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, (std::wstring(name) + L".settings").c_str());
        if (!mapping) return false;
        config = static_cast<Settings*>(MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Settings)));
        CloseHandle(mapping);
        if (!config || !config->Valid()) return false;
        // The app sends the version in hundredths, so 8.51 is 851.
        if (version != config->version / 100.0) return false;
        for (int i = 0; i < Count; ++i)
        {
            auto key = std::wstring(name) + L"." + std::to_wstring(i);
            signals[i] = OpenEventW(SYNCHRONIZE | EVENT_MODIFY_STATE, FALSE, key.c_str());
            if (!signals[i]) return false;
        }
        config->protocol = config->version;
        return SetEvent(signals[Attached]) != FALSE;
    }

    template<class BusAction, class EventAction, class MatchAction>
    void Poll(bool playable, BusAction startBus, EventAction startEvent, MatchAction execute)
    {
        if (!signals[Attached] || !config) return;
        static bool lastReady = false;
        if (playable != lastReady)
        {
            if (playable) SetEvent(signals[Ready]);
            else ResetEvent(signals[Ready]);
            lastReady = playable;
        }
        auto handle = [playable](Signal request, Signal accepted, Signal denied, auto action)
        {
            if (WaitForSingleObject(signals[request], 0) != WAIT_OBJECT_0) return;
            if (WaitForSingleObject(signals[accepted], 0) == WAIT_OBJECT_0) return;
            SetEvent(signals[playable && action() ? accepted : denied]);
        };
        handle(Bus, BusDone, BusDenied, startBus);
        handle(Event, EventDone, EventDenied, startEvent);
        // Count from the first connected player. Starting the event by hand uses up the timer for this round.
        // 4.5 and 5.41 use Fortnite's calendar instead, so the app sends them no delay.
        if (playable && config->delaySeconds > 0)
        {
            if (WaitForSingleObject(signals[EventDone], 0) == WAIT_OBJECT_0)
                config->timerState = 2;
            else if (config->timerState == 0)
            {
                eventDue = GetTickCount64() + config->delaySeconds * 1000ULL;
                config->timerState = 1;
            }
            else if (config->timerState == 1 && GetTickCount64() >= eventDue)
            {
                bool started = startEvent();
                config->timerState = started ? 2 : 3;
                SetEvent(signals[started ? EventDone : EventDenied]);
            }
        }
        if (WaitForSingleObject(signals[Request], 0) != WAIT_OBJECT_0) return;
        const int command = config->command;
        const bool ok = playable && config->Valid() && command >= StartZone && command <= ToggleRespawn
            && execute(command);
        if (ok && command == RestartRound)
        {
            for (auto signal : { Ready, BusDone, BusDenied, EventDone, EventDenied }) ResetEvent(signals[signal]);
            config->players = config->phase = config->capabilities = 0;
            config->timerState = 0;
            lastReady = false;
        }
        SetEvent(signals[ok ? Accepted : Denied]);
    }
}
