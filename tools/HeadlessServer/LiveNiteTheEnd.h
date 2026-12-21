#pragma once
// 10.40: The End. Epic's calendar chose which warehouse stood in Dusty Depot and told the game's own clock,
// alarm and event script how long was left. LiveNite's timer does that here.
#include "LiveNiteCalendar.h"

namespace LiveNite
{
    inline float meteorDue = 0, rocketDue = 0, lobbyDue = 0, lobbyCheck = 0;
    inline bool clockSet = false, leadUpSet = false, beamSet = false;
    inline void ResetTheEnd() { meteorDue = rocketDue = lobbyDue = lobbyCheck = 0; clockSet = leadUpSet = beamSet = false; }
    // The film lasts 285 seconds from lift-off, and the event ends 5 seconds before it does.
    constexpr float FilmEnd = 285.f, EventEndsEarly = 5.f, LobbyCheckAfter = 5.f;

    inline AActor* DustyPiece(const std::string& name)
    {
        return FindObject<AActor>("/Game/Athena/Maps/Athena_POI_Foundations.Athena_POI_Foundations.PersistentLevel." + name);
    }

    // The calendar's RKT_Final and RKT_WRHS_Final: the finished rocket, and the warehouse built around it.
    // Called during map setup, before loot is put out.
    inline void ShowRocket()
    {
        auto rocket = DustyPiece("LF_Athena_POI_5x9_VLB_Rkt");
        auto finished = DustyPiece("LF_Athena_POI_5x9_VLB_Ext_fnl"), earlier = DustyPiece("LF_Athena_POI_5x9_VLB_Ext_d");
        if (!rocket || !finished || !earlier) { LOG_INFO(LogDev, "LiveNite: the rocket's warehouse was not found"); return; }
        // Without a calendar the game's own switch goes back to its default, so make the finished one the default.
        if (auto chooser = DustyPiece("BP_CalendarDynamicPOI_VLB_Rkt_Wrhs"))
            if (const int offset = chooser->GetOffset("DefaultFoundation", false); offset >= 0) chooser->Get<AActor*>(offset) = finished;
        ShowFoundation(earlier, false);
        ShowFoundation(finished);
        ShowFoundation(rocket);
        LOG_INFO(LogDev, "LiveNite: the rocket is standing in Dusty Depot");
    }

    // Calls one of the functions the game's calendar calls, with the time left.
    inline bool TellCalendar(UObject* listener, const char* name, float secondsLeft)
    {
        auto function = listener ? listener->FindFunction(name) : nullptr;
        if (!function) { LOG_INFO(LogDev, "LiveNite: {} not found", name); return false; }
        struct { void* name = nullptr; int length = 0, room = 0; __int64 untilEnd = 0, sinceBegin = 0; float ratio = 0; } params;
        params.untilEnd = static_cast<__int64>(secondsLeft * 10000000.0); // Counted in tenths of a microsecond.
        listener->ProcessEvent(function, &params);
        return true;
    }
    inline AActor* LaunchClock() { return DustyPiece("BP_Generic_TimerManager_2"); }
    inline AActor* LaunchAlarm() { return DustyPiece("BP_NightNight_Klaxon_Audio_2"); }
    inline bool SetClock(float secondsLeft)
    {
        return TellCalendar(LaunchClock(), "OnEventActive_60E8057840996C096DE192A0F298D20C", secondsLeft);
    }
    // The gold beam of light that rose from the warehouse until lift-off. It watches calendar entry NNLP on the
    // server, which then shows it in every player's game, and it fades out 20 seconds after the entry ends.
    // How long after the event starts the rocket lifts off.
    inline float LiftOffDelay()
    {
        auto script = GetEventScripting();
        const int delay = script ? script->GetOffset("DelaySequenceStart", false) : -1;
        return delay < 0 ? 30.f : script->Get<float>(delay);
    }
    inline bool TurnOnBeam(float secondsLeft)
    {
        if (beamSet) return true;
        beamSet = TellCalendar(DustyPiece("BP_GeodeObjectMarkerBeam_2"), "OnEventActive_9795C21A4148EFD76D30F9AC29CE3BCD", secondsLeft);
        LOG_INFO(LogDev, "LiveNite: the light beam over the rocket is on {}", beamSet);
        return beamSet;
    }

    // With a timer set: the clock over the rocket, and an alarm on every full minute. In the last half hour the
    // event script times nightfall and the storm, and two minutes before the end it puts weapons away.
    inline void TickLeadUp()
    {
        if (config->timerState != 1 || !Globals::bGoingToPlayEvent) return;
        const auto now = GetTickCount64();
        if (eventDue <= now) return;
        const float left = (eventDue - now) / 1000.f;
        if (!clockSet)
        {
            clockSet = true;
            const bool clock = SetClock(left);
            const bool alarm = TellCalendar(LaunchAlarm(), "OnEventActive_B987AC194A9AB35AA9D21589EE0DB1E3", left);
            LOG_INFO(LogDev, "LiveNite: launch clock set to {} seconds, clock {} alarm {}", (int)left, clock, alarm);
            TurnOnBeam(left + LiftOffDelay());
        }
        if (!leadUpSet && left <= 1800)
        {
            leadUpSet = true;
            if (TellCalendar(GetEventScripting(), "OnEventActive_95FC231C4948B85360054F893FC82D30", left))
                LOG_INFO(LogDev, "LiveNite: the event script began its last {} seconds", (int)left);
        }
    }

    // The event swaps the rocket and the meteor for moving copies and then asks for the originals to be
    // removed. Those requests have no effect on this server, so carry them out here.
    inline void RemoveOriginals(AFortGameStateAthena* state)
    {
        if (!state) return;
        const float now = state->GetServerWorldTimeSeconds();
        if (rocketDue && now >= rocketDue)
        {
            rocketDue = 0;
            if (auto rocket = DustyPiece("LF_Athena_POI_5x9_VLB_Rkt")) ShowFoundation(rocket, false);
            LOG_INFO(LogDev, "LiveNite: the rocket lifted off");
        }
        if (!meteorDue || now < meteorDue) return;
        meteorDue = 0;
        auto meteor = DustyPiece("LF_Athena_POI_15x23");
        if (!meteor) { LOG_INFO(LogDev, "LiveNite: original meteor not found"); return; }
        // Its loot lies in the air once it is gone. Loot on the ground far below stays.
        constexpr float reach = 12800.f, below = 200.f;
        const auto middle = meteor->GetActorLocation();
        ShowFoundation(meteor, false);
        const int cleared = ClearItems([&](AActor* item) {
            const auto at = item->GetActorLocation();
            return std::abs((float)(at.X - middle.X)) <= reach && std::abs((float)(at.Y - middle.Y)) <= reach && at.Z >= middle.Z - below; });
        LOG_INFO(LogDev, "LiveNite: removed the original meteor and {} items on it", cleared);
    }
    // When the event ended, Epic's servers sent every player back to the lobby, which then showed only the black
    // hole. The event script asks for that with ReturnToNight, which does nothing in this game: it ran only on Epic's
    // servers. The script's own ReturnAllPlayersToMenu does the same, so it is used here at the same moment. Each
    // player's LiveNite.Client.dll has by then told their lobby to show the black hole.
    inline void SendEveryoneToTheLobby(AFortGameStateAthena* state)
    {
        if (!state) return;
        const float now = state->GetServerWorldTimeSeconds();
        if (lobbyDue && now >= lobbyDue)
        {
            lobbyDue = 0;
            lobbyCheck = now + LobbyCheckAfter;
            auto script = GetEventScripting();
            auto send = script ? script->FindFunction("ReturnAllPlayersToMenu") : nullptr;
            if (send) script->ProcessEvent(send, nullptr);
            LOG_INFO(LogDev, "LiveNite: sent every player back to the lobby {}", send != nullptr);
        }
        if (!lobbyCheck || now < lobbyCheck) return;
        lobbyCheck = 0;
        // Anyone still here is asked by the engine directly.
        auto& connections = GetWorld()->GetNetDriver()->GetClientConnections();
        int left = 0;
        for (int i = 0; i < connections.Num(); ++i)
        {
            auto connection = connections.at(i);
            auto player = connection ? connection->GetPlayerController() : nullptr;
            auto leave = player ? player->FindFunction("ClientReturnToMainMenu") : nullptr;
            if (!leave) continue;
            ++left;
            struct { void* text = nullptr; int length = 0, room = 0; } reason;
            player->ProcessEvent(leave, &reason);
        }
        LOG_INFO(LogDev, "LiveNite: {} players were still in the match and were asked again", left);
    }
    inline void TickTheEnd(AFortGameStateAthena* state)
    {
        TickLeadUp();
        RemoveOriginals(state);
        SendEveryoneToTheLobby(state);
    }

    inline bool StartTheEnd()
    {
        auto script = GetEventScripting();
        if (!script || !Globals::bGoingToPlayEvent) return false;
        auto sequence = script->FindFunction("startevent");
        if (!sequence) sequence = script->FindFunction("StartEvent");
        if (!sequence) return false;
        __int64 parameters = 0;
        script->ProcessEvent(sequence, &parameters);
        // The lead-up may still be counting when the event is started by hand. This keeps it from doing its part twice.
        SetPieceFlag(static_cast<AActor*>(script), "WasAtLeadup", true);
        // The clock reaches zero, and the alarm sounds for the 30 seconds before lift-off.
        SetClock(0);
        if (auto alarm = LaunchAlarm())
        {
            if (const int minutes = alarm->GetOffset("CurrentSeconds", false); minutes >= 0) alarm->Get<float>(minutes) = 0;
            if (TellCalendar(alarm, "OnEventEnded_B987AC194A9AB35AA9D21589EE0DB1E3", 0)) LOG_INFO(LogDev, "LiveNite: sounded the launch alarm");
        }
        const int unload = script->GetOffset("LevelUnloadTimer", false);
        const float liftOff = Cast<AFortGameStateAthena>(GetWorld()->GetGameState())->GetServerWorldTimeSeconds()
            + LiftOffDelay();
        // The sequence hides the standing rocket itself. Half a second lets every player's game get there first.
        rocketDue = liftOff + 0.5f;
        // Started by hand without the timer, the beam still shines until lift-off.
        TurnOnBeam(liftOff - Cast<AFortGameStateAthena>(GetWorld()->GetGameState())->GetServerWorldTimeSeconds());
        meteorDue = liftOff + (unload < 0 ? 129.f : script->Get<float>(unload));
        lobbyDue = liftOff + FilmEnd - EventEndsEarly;
        LOG_INFO(LogDev, "LiveNite: dispatched NightNight startevent");
        // The lobby showed the black hole from the moment everyone was sent back: Epic's calendar turned on
        // EventFlag.LobbySeason10_1, whose lobby level (Frontend_Lobby_Background_1) holds the black hole, its camera
        // and the film that carries on from the match. Every game learns the time now, so the lobby is ready.
        const float now = Cast<AFortGameStateAthena>(GetWorld()->GetGameState())->GetServerWorldTimeSeconds();
        LOG_INFO(LogDev, "LiveNite: black hole lobby set for the end of the event, sent to every game {}", WriteCalendar(CalendarTime(lobbyDue - now)));
        return true;
    }
}
