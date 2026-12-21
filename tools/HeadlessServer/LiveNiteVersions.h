#pragma once
// The one place for what each version needs from the game server: how its event starts, what has to be kept
// going during the match, and what to forget when the match restarts. Included by LiveNiteMatch.h, after the
// functions it lists. Playlists are in LiveNiteRules.h. The app's half is src/LiveNite.Core/Versions.cs.
namespace LiveNite
{
    enum class Storm { Normal, LeavesWithEvent, AlwaysAway };
    struct VersionRules
    {
        int version; // Hundredths, so 8.51 is 851.
        bool (*start)() = StartListed;
        void (*tick)(UNetDriver*, AFortGameStateAthena*) = nullptr;
        void (*reset)() = nullptr;
        Storm storm = Storm::Normal;
    };

    inline const VersionRules versions[]{
        { .version = 450, .start = StartRocket },
        { .version = 1040, .start = StartTheEnd,
            .tick = [](UNetDriver*, AFortGameStateAthena* state) { TickTheEnd(state); },
            .reset = ResetTheEnd },
        { .version = 530 },
        { .version = 541, .start = RefreshCalendar },
        { .version = 621, .start = CrackCube,
            .tick = [](UNetDriver* driver, AFortGameStateAthena* state)
            {
                KeepFloating(driver);
                HideNewLake();
                ShowPortal();
                StartButterfly();
                ChangeLake(state);
            },
            .reset = [] { ResetButterfly(); floating.clear(); } },
        { .version = 710,
            .start = [] { return StartNewYear("/Game/Athena/Maps/Streaming/Athena_NYE_Celebration.Athena_NYE_Celebration.PersistentLevel.BP_NewYearTimer_2"); } },
        { .version = 720,
            .start = [] { return IceStormReady() && StartListed(); },
            .tick = [](UNetDriver* driver, AFortGameStateAthena*) { PrepareIceStorm(); TickMonsters(driver); },
            .reset = [] { iceStormWorld = nullptr; ResetMonsters(); } },
        { .version = 730,
            .start = []
            {
                if (!config->Showtime() || !StartListed()) return false;
                showCheck = GetTickCount64() + 2000;
                return true;
            },
            .tick = [](UNetDriver*, AFortGameStateAthena*) { CheckShow(); },
            .reset = [] { showCheck = 0; } },
        { .version = 851,
            .start = []
            {
                if (!StartListed()) return false;
                OpenVault(GetEventScripting());
                return true;
            },
            .tick = [](UNetDriver*, AFortGameStateAthena* state) { TickVault(); TickRuins(state); },
            // The ruins share their hidden levels and loot spots with Butterfly's lake.
            .reset = [] { ResetButterfly(); ResetVault(); ResetRuins(); } },
        { .version = 940, .start = StartShowdown,
            .tick = [](UNetDriver*, AFortGameStateAthena* state) { SwapFoundations(state); },
            .reset = [] { foundationSwaps.clear(); }, .storm = Storm::LeavesWithEvent },
        { .version = 941, .start = StartShowdown,
            .tick = [](UNetDriver*, AFortGameStateAthena* state) { SwapFoundations(state); },
            .reset = [] { foundationSwaps.clear(); }, .storm = Storm::LeavesWithEvent },
        { .version = 1130, .start = StartRiskyReels,
            .tick = [](UNetDriver*, AFortGameStateAthena* state) { TickGalileo(state); },
            .reset = ResetGalileo },
        { .version = 1131,
            .start = [] { return StartNewYear("/NewYears/Content/Levels/Apollo_NYE_Celebration.Apollo_NYE_Celebration.PersistentLevel.BP_NewYearTimer_2"); } },
        { .version = 1241,
            .tick = [](UNetDriver* driver, AFortGameStateAthena* state) { KeepHandsEmpty(driver, state); },
            .reset = [] { handsLockedIn = nullptr; }, .storm = Storm::AlwaysAway },
        // The Device's script uses the same "empty hands" effect as Astronomical.
        { .version = 1261,
            .tick = [](UNetDriver* driver, AFortGameStateAthena* state) { TickDeviceClock(); KeepHandsEmpty(driver, state); },
            .reset = [] { handsLockedIn = nullptr; ResetDeviceClock(); } },
        { .version = 1460 }
    };

    // Any other version plays as a normal match.
    inline const VersionRules& Version()
    {
        static const VersionRules* mine = nullptr;
        static const VersionRules other{ .version = 0 };
        if (!mine)
        {
            mine = &other;
            for (const auto& item : versions) if (item.version == config->version) mine = &item;
        }
        return *mine;
    }
}