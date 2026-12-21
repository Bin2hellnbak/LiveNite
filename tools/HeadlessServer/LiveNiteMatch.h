#pragma once
#include "LiveNiteRules.h"
#include "LiveNiteLocker.h"
#include "LiveNiteMonsters.h"
#include "LiveNiteButterfly.h"
#include "LiveNiteVault.h"
#include "LiveNiteRuins.h"
#include "LiveNiteGalileo.h"
#include "LiveNiteTheEnd.h"
#include "LiveNiteDevice.h"
#include "LiveNiteLoot.h"
#include "FortPlayerControllerAthena.h"
#include "SoftObjectPtr.h"

// Called on the existing server tick, never on a GUI or IPC worker thread.
namespace LiveNite
{
    inline AFortGameStateAthena* pendingBus = nullptr;
    inline float busDue = 0;
    inline bool Countdown()
    {
        auto world = GetWorld();
        auto mode = world ? static_cast<AFortGameMode*>(world->GetGameMode()) : nullptr;
        auto state = mode ? Cast<AFortGameStateAthena>(mode->GetGameState()) : nullptr;
        if (!state || bStartedBus || state->GetPlayersLeft() <= 0) return false;
        const int phase = state->GetOffset("GamePhase", false);
        if (phase < 0 || state->Get<EAthenaGamePhase>(phase) != EAthenaGamePhase::Warmup)
            return false;
        const int start = state->GetOffset("WarmupCountdownStartTime", false);
        const int end = state->GetOffset("WarmupCountdownEndTime", false);
        const int duration = mode->GetOffset("WarmupCountdownDuration", false);
        const int early = mode->GetOffset("WarmupEarlyCountdownDuration", false);
        if (start < 0 || end < 0 || duration < 0 || early < 0) return false;
        const float now = state->GetServerWorldTimeSeconds();
        AmountOfPlayersWhenBusStart = state->GetPlayersLeft();
        mode->Get<float>(duration) = static_cast<float>(countdownSeconds);
        mode->Get<float>(early) = static_cast<float>(countdownSeconds);
        state->Get<float>(start) = now;
        state->Get<float>(end) = now + static_cast<float>(countdownSeconds);
        bStartedBus = true;
        if (config->version >= 1100)
        {
            pendingBus = state;
            busDue = now + countdownSeconds;
        }
        state->ForceNetUpdate();
        LOG_INFO(LogDev, "LiveNite: started bus countdown");
        return true;
    }

    inline void KeepOutfits(UNetDriver* driver)
    {
        static ULONGLONG next = 0;
        if (GetTickCount64() < next) return;
        next = GetTickCount64() + 100;
        auto& connections = driver->GetClientConnections();
        for (int i = 0; i < connections.Num(); ++i)
        {
            auto connection = connections.at(i);
            auto player = connection ? Cast<AFortPlayerController>(connection->GetPlayerController()) : nullptr;
            if (player) KeepOutfit(Cast<AFortPlayerPawn>(player->GetMyFortPawn()), Cast<AFortPlayerState>(player->GetPlayerState()));
        }
    }

    // Inside Butterfly the game gives everyone a hidden item that empties their hands, makes them float
    // and turns them towards the butterfly. Make sure all of it reached the player, and that nothing
    // of it stays behind afterwards.
    struct Floating { UFortWorldItemDefinition* item = nullptr; UClass* animation = nullptr; int fixes = 0; ULONGLONG checked = 0, since = 0; int asked = 0, reports = 0; };
    inline std::unordered_map<AFortPlayerControllerAthena*, Floating> floating;
    inline UClass*& AnimationOf(AFortPlayerPawn* pawn)
    {
        static const int offset = pawn->GetOffset("AnimBPOverride");
        return pawn->Get<UClass*>(offset);
    }
    inline void SwitchAnimation(AFortPlayerPawn* pawn, UClass* animation, bool on)
    {
        auto change = FindObject<UFunction>(on ? L"/Script/FortniteGame.FortPlayerPawn.PushAnimBPOverride" : L"/Script/FortniteGame.FortPlayerPawn.PopAnimBPOverride");
        struct { int priority; UClass* animation; } params{ 0, animation };
        if (change) pawn->ProcessEvent(change, &params);
        // The setting itself is what reaches the players' games.
        if ((AnimationOf(pawn) == animation) != on)
        {
            AnimationOf(pawn) = on ? animation : nullptr;
            auto changed = FindObject<UFunction>(L"/Script/FortniteGame.FortPlayerPawn.OnRep_AnimBPOverride");
            if (changed) pawn->ProcessEvent(changed, nullptr);
            LOG_INFO(LogDev, "LiveNite: set the animation directly");
        }
        pawn->ForceNetUpdate();
    }
    inline void Equip(AFortPlayerControllerAthena* player, UFortItem* item)
    {
        if (!item) return;
        const auto id = item->GetItemEntry()->GetItemGuid();
        player->ServerExecuteInventoryItemHook(player, id);
        player->ClientEquipItem(id, true);
    }
    inline void KeepFloating(UNetDriver* driver)
    {
        static ULONGLONG next = 0;
        const auto now = GetTickCount64();
        if (now < next) return;
        next = now + 100;
        auto& connections = driver->GetClientConnections();
        for (int i = 0; i < connections.Num(); ++i)
        {
            auto connection = connections.at(i);
            auto player = connection ? Cast<AFortPlayerControllerAthena>(connection->GetPlayerController()) : nullptr;
            auto pawn = player ? Cast<AFortPlayerPawn>(player->GetMyFortPawn()) : nullptr;
            auto inventory = pawn ? player->GetWorldInventory() : nullptr;
            if (!inventory) continue;
            if (lakeEmptied)
            {
                // Shows whether an item a player picked up after the event reached their inventory.
                static std::unordered_map<AFortPlayerControllerAthena*, int> held;
                const int items = inventory->GetItemList().GetItemInstances().Num();
                if (auto& before = held[player]; before != items)
                {
                    LOG_INFO(LogDev, "LiveNite: inventory went from {} to {} items", before, items);
                    before = items;
                }
                // The player's game writes the same. Where the two differ, one of them is missing something.
                static const int baseAt = pawn->GetOffset("BasedMovement", false);
                static UObject* lastBase = nullptr;
                static int lines = 0;
                if (auto base = baseAt < 0 || player->IsInGhostMode() ? nullptr : pawn->Get<UObject*>(baseAt); base && base != lastBase && lines < 300)
                {
                    lastBase = base;
                    ++lines;
                    const auto at = pawn->GetActorLocation();
                    LOG_INFO(LogDev, "LiveNite: standing on {} at {} {} {}", base->GetPathName(), (int)at.X, (int)at.Y, (int)at.Z);
                }
            }
            auto found = floating.find(player);
            if (player->IsInGhostMode())
            {
                if (found == floating.end())
                {
                    auto item = player->GetGhostModeRepData()->GetGhostModeItemDef();
                    if (!item || item->GetName() != "AGID_Butterfly") continue;
                    static auto blueprint = FindObject<UClass>(L"/Script/Engine.BlueprintGeneratedClass");
                    const int offset = item->GetOffset("AnimBPOverride", false);
                    auto animation = offset < 0 ? nullptr : item->Get<TSoftObjectPtr<UClass>>(offset).Get(blueprint, true);
                    found = floating.emplace(player, Floating{ item, animation, 0, now, now }).first;
                    auto weapon = pawn->GetCurrentWeapon();
                    LOG_INFO(LogDev, "LiveNite: floating, animation {} (wanted {}), holding {}", AnimationOf(pawn) ? AnimationOf(pawn)->GetName() : "none",
                        animation ? animation->GetName() : "none", weapon ? weapon->GetName() : "nothing");
                }
                auto& entry = found->second;
                const bool report = entry.reports < 20 && now - entry.since >= 2000ull * entry.reports;
                if (report) ++entry.reports;
                KeepFlying(pawn, report);
                // The first request to empty the hands can reach a player before the item does, which
                // leaves the old weapon in view. Ask their game again once it must have arrived.
                constexpr ULONGLONG again[] = { 1000, 3000 };
                if (entry.asked < 2 && now - entry.since >= again[entry.asked])
                {
                    ++entry.asked;
                    if (auto empty = inventory->FindItemInstance(entry.item)) player->ClientEquipItem(empty->GetItemEntry()->GetItemGuid(), true);
                }
                // Give the game a moment between fixes, and stop if it keeps undoing them.
                if (entry.fixes >= 10 || now - entry.checked < 500) continue;
                entry.checked = now;
                if (entry.animation && AnimationOf(pawn) != entry.animation)
                {
                    ++entry.fixes;
                    SwitchAnimation(pawn, entry.animation, true);
                    LOG_INFO(LogDev, "LiveNite: put the floating animation back, now {}", AnimationOf(pawn) ? AnimationOf(pawn)->GetName() : "none");
                }
                auto instance = inventory->FindItemInstance(entry.item);
                auto weapon = pawn->GetCurrentWeapon();
                if (instance && (!weapon || !(weapon->GetItemEntryGuid() == instance->GetItemEntry()->GetItemGuid())))
                {
                    ++entry.fixes;
                    LOG_INFO(LogDev, "LiveNite: emptied hands holding {}", weapon ? weapon->GetName() : "nothing");
                    Equip(player, instance);
                }
            }
            else if (found != floating.end())
            {
                const auto entry = found->second;
                floating.erase(found);
                auto left = inventory->FindItemInstance(entry.item);
                if (left)
                {
                    inventory->RemoveItem(left->GetItemEntry()->GetItemGuid(), nullptr, left->GetItemEntry()->GetCount(), true);
                    inventory->Update();
                }
                const bool stillFloating = entry.animation && AnimationOf(pawn) == entry.animation;
                if (stillFloating) SwitchAnimation(pawn, entry.animation, false);
                Equip(player, inventory->GetPickaxeInstance());
                LOG_INFO(LogDev, "LiveNite: back from floating, item left {} animation left {}", left != nullptr, stillFloating);
            }
        }
    }
    // Ice Storm keeps its sequence in a second map. Epic's calendar used to load that map and
    // show the Ice King and his countdown, so do the same once the event's first map is ready.
    inline UWorld* iceStormWorld = nullptr;
    inline void PrepareIceStorm()
    {
        if (!Globals::bGoingToPlayEvent || iceStormWorld == GetWorld()) return;
        static ULONGLONG next = 0;
        if (GetTickCount64() < next) return;
        next = GetTickCount64() + 1000;
        auto loader = static_cast<AActor*>(GetEventLoader());
        auto script = loader ? static_cast<AActor*>(GetEventScripting()) : nullptr;
        if (!script) return;
        iceStormWorld = GetWorld();
        const int sequence = loader->GetOffset("LoadMooneySequence", false);
        auto load = loader->FindFunction("OnRep_LoadMooneySequence");
        auto show = script->FindFunction("MakeIceKingVisible");
        auto hour = script->FindFunction("SetHour");
        if (sequence < 0 || !load) { LOG_INFO(LogDev, "LiveNite: Ice Storm sequence loader not found"); return; }
        // The loader is asleep on the network. Wake it so players load both maps too.
        loader->FlushNetDormancy();
        loader->Get<bool>(sequence) = true;
        loader->ProcessEvent(load);
        loader->ForceNetUpdate();
        float visible = 1.f;
        int hoursLeft = 1;
        if (show) script->ProcessEvent(show, &visible);
        if (hour) script->ProcessEvent(hour, &hoursLeft);
        LOG_INFO(LogDev, "LiveNite: loading the Ice Storm sequence");
    }
    inline bool IceStormReady()
    {
        auto sequence = FindObject<UClass>("/Game/Athena/Prototype/Blueprints/Slab/Replicated_LevelSequence.Replicated_LevelSequence_C");
        return sequence && UGameplayStatics::GetAllActorsOfClass(GetWorld(), sequence).size() > 0;
    }

    // The concert sets its start time once the match is ready. Check that it did, and if the game
    // never reported the match as ready, take that step for it.
    inline ULONGLONG showCheck = 0;
    inline void CheckShow()
    {
        if (!showCheck || GetTickCount64() < showCheck) return;
        showCheck = 0;
        auto show = GetEventScripting();
        const int started = show ? show->GetOffset("HasStarted", false) : -1;
        const int time = show ? show->GetOffset("FestivusPlayTime", false) : -1;
        if (started < 0 || time < 0) { LOG_INFO(LogDev, "LiveNite: concert not found"); return; }
        if (show->Get<float>(time) < 0)
        {
            auto ready = show->FindFunction("OnReady_BF08320243FE76C480E22BB6BF6BA40D");
            LOG_INFO(LogDev, "LiveNite: concert still waiting, starting it now, found {}", ready != nullptr);
            if (ready) show->ProcessEvent(ready);
        }
        LOG_INFO(LogDev, "LiveNite: concert start time {} now {}", show->Get<float>(time),
            Cast<AFortGameStateAthena>(GetWorld()->GetGameState())->GetServerWorldTimeSeconds());
    }

    // New Year's has a timer of its own.
    inline bool StartNewYear(const char* path)
    {
        auto timer = FindObject<UObject>(path);
        auto start = timer ? timer->FindFunction("startNYE") : nullptr;
        if (!start) return false;
        timer->ProcessEvent(start, nullptr);
        return true;
    }

    // Runs the event's own list of start functions, from events.h.
    inline bool StartListed()
    {
        if (!Globals::bGoingToPlayEvent || !HasEvent()) return false;
        auto event = GetOurEvent();
        if (event.StartEventFunctions.empty()) return false;
        // Resolve the entire sequence before dispatching any part of it.
        std::vector<std::pair<UObject*, UFunction*>> calls;
        for (const auto& step : event.StartEventFunctions)
        {
            auto target = step.first.first ? GetEventLoader() : GetEventScripting();
            auto function = FindObject<UFunction>(step.first.second);
            if (!target || !function) return false;
            calls.emplace_back(target, function);
        }
        for (size_t i = 0; i < calls.size(); ++i)
            calls[i].first->ProcessEvent(calls[i].second, &event.StartEventFunctions[i].second);
        return true;
    }

    // 4.5's rocket. The server loads the level and reports ready during map setup.
    inline bool StartRocket()
    {
        auto script = GetEventScripting();
        auto sequence = script ? script->FindFunction("LaunchSequence") : nullptr;
        if (!sequence) return false;
        __int64 parameters = 0;
        script->ProcessEvent(sequence, &parameters);
        LOG_INFO(LogDev, "LiveNite: dispatched Geode LaunchSequence");
        return true;
    }

    inline int Capabilities(AFortGameStateAthena* state)
    {
        int result = 0;
        if (!state) return result;
        static const auto glide = state->GetOffset("DefaultGliderRedeployCanRedeploy", false);
        if (glide >= 0) result |= state->Get<float>(glide) != 0 ? 3 : 1;
        GET_PLAYLIST(state);
        if (CurrentPlaylist && CurrentPlaylist->GetOffset("RespawnType", false) >= 0)
            result |= CurrentPlaylist->GetRespawnType() != EAthenaRespawnType::None ? 12 : 4;
        return result;
    }

    // The volcano holds a half-built mech until the event swaps it for the empty crater. Epic's
    // foundation manager lists each volcano piece, whether it turns on or off and how many seconds
    // into the event. Its own swap has no effect on this server, so carry the list out here.
    struct FoundationSwap { AActor* foundation; bool enable; float due; };
    inline std::vector<FoundationSwap> foundationSwaps;
    inline void ScheduleVolcano()
    {
        foundationSwaps.clear();
        auto world = GetWorld();
        auto state = world ? Cast<AFortGameStateAthena>(world->GetGameState()) : nullptr;
        const std::string rowPath = "/Game/Athena/Prototype/Blueprints/Cattus/CatFoundationStateData.CatFoundationStateData";
        auto manager = FindObject<UClass>(L"/Game/Athena/Prototype/Blueprints/Cattus/BP_CatFoundationManager.BP_CatFoundationManager_C");
        auto row = FindObject<UStruct>(L"/Game/Athena/Prototype/Blueprints/Cattus/CatFoundationStateData.CatFoundationStateData");
        if (!state || !manager || !row) { LOG_INFO(LogDev, "LiveNite: volcano foundation list not found"); return; }
        const int item = FindOffsetStruct(rowPath, "Foundation_2_B0CFB7E045F01A33F797DBB7AADEAEE4", false);
        const int enable = FindOffsetStruct(rowPath, "EnableFoundation_10_100BE4CB4682C7F06104FDA4A069B50B", false);
        const int time = FindOffsetStruct(rowPath, "StateChangeTime_9_D58B5F59492F4CB3C25B0983AB6A1185", false);
        const int size = row->GetPropertiesSize();
        if (item < 0 || enable < 0 || time < 0 || size <= time) { LOG_INFO(LogDev, "LiveNite: volcano foundation list has an unknown layout"); return; }
        const float now = state->GetServerWorldTimeSeconds();
        auto managers = UGameplayStatics::GetAllActorsOfClass(world, manager);
        for (int m = 0; m < managers.size(); ++m)
        {
            auto actor = managers.at(m);
            const int list = actor ? actor->GetOffset("Foundations", false) : -1;
            if (list < 0) continue;
            auto& rows = actor->Get<TArray<unsigned char>>(list);
            for (int i = 0; i < rows.Num(); ++i)
            {
                auto entry = reinterpret_cast<unsigned char*>(rows.AtPtr(i, size));
                auto foundation = *reinterpret_cast<AActor**>(entry + item);
                if (foundation) foundationSwaps.push_back({ foundation, entry[enable] != 0, now + *reinterpret_cast<float*>(entry + time) });
            }
        }
        LOG_INFO(LogDev, "LiveNite: scheduled {} volcano changes", foundationSwaps.size());
    }
    inline bool StartShowdown()
    {
        if (!StartListed()) return false;
        ScheduleVolcano();
        return true;
    }
    inline void SwapFoundations(AFortGameStateAthena* state)
    {
        if (foundationSwaps.empty() || !state) return;
        const float now = state->GetServerWorldTimeSeconds();
        for (auto swap = foundationSwaps.begin(); swap != foundationSwaps.end();)
        {
            if (now < swap->due) { ++swap; continue; }
            // Use the game's own switch, as the event does, so players load the full-detail piece.
            // Check the piece really changed, and fall back to the server's own switch if it did not.
            static auto native = FindObject<UFunction>(L"/Script/FortniteGame.BuildingFoundation.SetDynamicFoundationEnabled");
            static auto repOffset = swap->foundation->GetOffset("DynamicFoundationRepData", false);
            static auto stateOffset = FindOffsetStruct("/Script/FortniteGame.DynamicBuildingFoundationRepData", "EnabledState", false);
            const uint8_t wanted = swap->enable ? 1 : 2;
            bool done = false;
            if (native && repOffset >= 0 && stateOffset >= 0)
            {
                struct { bool enabled; } params{ swap->enable };
                swap->foundation->ProcessEvent(native, &params);
                done = *reinterpret_cast<uint8_t*>(reinterpret_cast<unsigned char*>(swap->foundation) + repOffset + stateOffset) == wanted;
                swap->foundation->FlushNetDormancy();
                swap->foundation->ForceNetUpdate();
            }
            if (!done) ShowFoundation(swap->foundation, swap->enable);
            LOG_INFO(LogDev, "LiveNite: volcano {} {} ({})", swap->foundation->GetName(), swap->enable ? "shown" : "hidden", done ? "game" : "server");
            swap = foundationSwaps.erase(swap);
        }
    }

    // Astronomical and The Device give everyone an "empty hands" effect, but that only hides the pickaxe and a
    // click still swings it. Lock firing with the game's own switch, which also reaches every
    // player's game, for as long as anyone has the effect. Emotes are not affected.
    inline AFortGameStateAthena* handsLockedIn = nullptr;
    inline void KeepHandsEmpty(UNetDriver* driver, AFortGameStateAthena* state)
    {
        if (!state) return;
        static ULONGLONG next = 0;
        if (GetTickCount64() < next) return;
        next = GetTickCount64() + 100;
        static UClass* effect = nullptr;
        if (!effect) effect = FindObject<UClass>(L"/Game/Athena/Playlists/Music/GE_Music_EmptyHandsTag.GE_Music_EmptyHandsTag_C");
        if (!effect) return;
        static auto count = FindObject<UFunction>(L"/Script/GameplayAbilities.AbilitySystemComponent.GetGameplayEffectCount");
        static auto lock = FindObject<UFunction>(L"/Script/FortniteGame.FortGameStateZone.GloballyBlockAbilitiesWithTags");
        static auto unlock = FindObject<UFunction>(L"/Script/FortniteGame.FortGameStateZone.GloballyUnblockAbilitiesWithTags");
        if (!count || !lock || !unlock) return;
        bool empty = false;
        auto& connections = driver->GetClientConnections();
        for (int i = 0; i < connections.Num() && !empty; ++i)
        {
            auto connection = connections.at(i);
            auto player = connection ? Cast<AFortPlayerController>(connection->GetPlayerController()) : nullptr;
            auto playerState = player ? Cast<AFortPlayerState>(player->GetPlayerState()) : nullptr;
            auto abilities = playerState ? playerState->GetAbilitySystemComponent() : nullptr;
            if (!abilities) continue;
            struct { UClass* effect; UObject* instigator; bool ongoing; int result; } params{ effect, nullptr, false, 0 };
            abilities->ProcessEvent(count, &params);
            empty = params.result > 0;
        }
        if (empty == (handsLockedIn == state)) return;
        static FGameplayTag fire{ UKismetStringLibrary::Conv_StringToName(L"Gameplay.Action.Player.Light") };
        FGameplayTagContainer tags{};
        tags.GameplayTags.Add(fire);
        state->ProcessEvent(empty ? lock : unlock, &tags);
        tags.Reset();
        state->ForceNetUpdate();
        handsLockedIn = empty ? state : nullptr;
        LOG_INFO(LogDev, "LiveNite: {} weapons for the show", empty ? "locked" : "unlocked");
    }
}

#include "LiveNiteVersions.h"

namespace LiveNite
{
    // Some events play across the whole island, so the storm leaves once they start.
    inline bool eventClearedStorm = false;
    inline bool StormAway() { return Version().storm == Storm::AlwaysAway || noStorm || eventClearedStorm; }
    inline bool LaunchEvent()
    {
        const bool started = Version().start();
        if (started && Version().storm == Storm::LeavesWithEvent) eventClearedStorm = true;
        LOG_INFO(LogDev, "LiveNite: the event {}", started ? "has started" : "could not start");
        return started;
    }

    inline AFortGameStateAthena* concertState = nullptr;
    inline void KeepStormAway(AFortGameModeAthena* mode, AFortGameStateAthena* state)
    {
        if (!StormAway() || !mode || !state) return;
        if (Version().storm == Storm::AlwaysAway && concertState != state)
        {
            concertState = state;
            UKismetSystemLibrary::ExecuteConsoleCommand(GetWorld(), L"SkipSafeZones 1", nullptr);
            LOG_INFO(LogDev, "LiveNite: requested storm-free Astronomical match");
        }
        // Some dedicated servers ignore console commands. Cover the whole island
        // throughout interpolation, including a circle already in progress.
        static const int indicator = mode->GetOffset("SafeZoneIndicator", false);
        if (indicator < 0) return;
        auto zone = mode->GetSafeZoneIndicator();
        if (!zone) return;
        static const int last = zone->GetOffset("LastRadius", false);
        static const int next = zone->GetOffset("NextRadius", false);
        static const int future = zone->GetOffset("NextNextRadius", false);
        static const int current = zone->GetOffset("Radius", false);
        if (last < 0 || next < 0 || future < 0) return;
        constexpr float wholeMap = 1000000.f;
        bool changed = false;
        for (int field : {last, next, future, current})
        {
            if (field < 0 || zone->Get<float>(field) >= wholeMap) continue;
            zone->Get<float>(field) = wholeMap;
            changed = true;
        }
        if (changed) zone->ForceNetUpdate();
    }

    inline bool Execute(int command, AFortGameStateAthena* state)
    {
        if (!state) return false;
        if (StormAway() && command >= StartZone && command <= SkipShrink) return false;
        switch (command)
        {
        case StartZone: UKismetSystemLibrary::ExecuteConsoleCommand(GetWorld(), L"startsafezone", nullptr); return true;
        case PauseZone: UKismetSystemLibrary::ExecuteConsoleCommand(GetWorld(), L"pausesafezone", nullptr); return true;
        case SkipZone: UKismetSystemLibrary::ExecuteConsoleCommand(GetWorld(), L"skipsafezone", nullptr); return true;
        case StartShrink: UKismetSystemLibrary::ExecuteConsoleCommand(GetWorld(), L"startshrinksafezone", nullptr); return true;
        case SkipShrink:
        {
            auto mode = Cast<AFortGameModeAthena>(GetWorld()->GetGameMode());
            if (!mode || mode->GetOffset("SafeZoneIndicator", false) < 0) return false;
            auto zone = mode->GetSafeZoneIndicator();
            if (!zone || zone->GetOffset("SafeZoneStartShrinkTime", false) < 0
                || zone->GetOffset("SafeZoneFinishShrinkTime", false) < 0) return false;
            zone->SkipShrinkSafeZone();
            return true;
        }
        case ClearBuilds:
            bShouldDestroyAllPlayerBuilds = true;
            return true;
        case RestartRound:
            if (bIsInAutoRestart || Engine_Version >= 424) return false;
            Restart();
            return true;
        case ApplyRules:
            ApplySettings();
            return true;
        case ToggleGlider:
        {
            const auto offset = state->GetOffset("DefaultGliderRedeployCanRedeploy", false);
            if (offset < 0) return false;
            auto& enabled = state->Get<float>(offset);
            enabled = enabled == 0 ? 1.f : 0.f;
            state->ForceNetUpdate();
            return true;
        }
        case ToggleRespawn:
        {
            GET_PLAYLIST(state);
            if (!CurrentPlaylist || CurrentPlaylist->GetOffset("RespawnType", false) < 0) return false;
            auto& type = CurrentPlaylist->GetRespawnType();
            type = type == EAthenaRespawnType::None ? EAthenaRespawnType::InfiniteRespawn : EAthenaRespawnType::None;
            state->ForceNetUpdate();
            return true;
        }
        default: return false;
        }
    }

    inline void Tick(UNetDriver* driver)
    {
        if (!Globals::bStartedListening || !Globals::bInitializedPlaylist) return;
        auto world = GetWorld();
        if (!world || driver != world->GetNetDriver()) return;
        auto mode = static_cast<AFortGameMode*>(world->GetGameMode());
        auto state = mode ? Cast<AFortGameStateAthena>(mode->GetGameState()) : nullptr;
        const int players = driver->GetClientConnections().Num();
        config->players = players;
        static int phaseOffset = -1;
        if (state && phaseOffset < 0) phaseOffset = state->GetOffset("GamePhase", false);
        config->phase = state && phaseOffset >= 0 ? static_cast<int>(state->Get<EAthenaGamePhase>(phaseOffset)) : 0;
        // Chapter 2 can remain in warmup after the timer expires.
        if (pendingBus)
        {
            if (state != pendingBus || !bStartedBus || config->phase != static_cast<int>(EAthenaGamePhase::Warmup))
                pendingBus = nullptr;
            else if (players > 0 && state->GetPlayersLeft() > 0 && state->GetServerWorldTimeSeconds() >= busDue)
            {
                pendingBus = nullptr;
                LOG_INFO(LogDev, "LiveNite: countdown expired in warmup, starting aircraft phase");
                static_cast<AFortGameModeAthena*>(mode)->StartAircraftPhase();
                return;
            }
        }
        KeepStormAway(static_cast<AFortGameModeAthena*>(mode), state);
        KeepOutfits(driver);
        TickLoot();
        OpenBrokenContainers();
        if (Version().tick) Version().tick(driver, state);
        static ULONGLONG nextCheck = 0;
        if (state && GetTickCount64() >= nextCheck)
        {
            config->capabilities = Capabilities(state);
            nextCheck = GetTickCount64() + 1000;
        }
        Poll(players > 0 && state, Countdown, LaunchEvent, [state](int command) {
            bool ok = Execute(command, state);
            if (ok && command == RestartRound)
            {
                concertState = nullptr;
                eventClearedStorm = false;
                tossed.clear();
                outfits.clear();
                ResetContainers();
                if (Version().reset) Version().reset();
            }
            if (ok && (command == ToggleGlider || command == ToggleRespawn))
                config->capabilities = Capabilities(state);
            return ok;
        });
    }
}
