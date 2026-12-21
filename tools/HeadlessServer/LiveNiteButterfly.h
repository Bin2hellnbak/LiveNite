#pragma once
#include "LiveNiteRules.h"
#include "FortPlayerControllerAthena.h"
#include "BP_IslandScripting.h"
#include "FortGameModeAthena.h"
#include "FortLootPackage.h"
#include "FortPickup.h"
#include "BuildingContainer.h"
#include "LevelStreaming.h"
#include <algorithm>
#include <unordered_set>

// 6.21: the parts of Butterfly that Epic's calendar used to run.
// Before: the portal hangs over the Cube. Start: the Cube cracks for 8 seconds, then the event plays.
// While everyone is inside the butterfly, the portal, the Cube and the floating island go.
namespace LiveNite
{
    constexpr ULONGLONG CrackTime = 8000;
    inline UWorld* portalWorld = nullptr;
    inline UWorld* lakeWorld = nullptr;
    inline ULONGLONG butterflyDue = 0;

    inline bool ButterflyMatch() { return config->version == 621 && Globals::bGoingToPlayEvent; }
    inline std::vector<std::string> oldLake;
    inline std::unordered_set<AActor*> newLake, usedSpots;
    inline ULONGLONG lakeSince = 0;
    inline bool lakeEmptied = false;
    // The new lake only loads together with the rest of the map, so it loads at the start and waits.
    inline std::vector<ULevelStreaming*> hiddenLake;
    // Both lakes have the same six houses around them, under the same level names. Unreal keeps one level per
    // name, so the two lakes share them. Hiding or unloading one for the old lake takes it from the new one too,
    // and the server crashed soon after that. These are left alone.
    inline std::vector<ULevelStreaming*> sharedHouses;
    inline std::unordered_set<std::string> sharedNames;
    inline std::unordered_set<AActor*> waitingActors;
    inline UWorld* preparedWorld = nullptr;
    inline ULONGLONG prepareSince = 0, newLakeLoaded = 0;
    inline int loadTries = 0;
    inline void ResetButterfly()
    {
        portalWorld = lakeWorld = nullptr;
        butterflyDue = lakeSince = 0;
        lakeEmptied = false;
        oldLake.clear();
        newLake.clear();
        usedSpots.clear();
        hiddenLake.clear();
        sharedHouses.clear();
        sharedNames.clear();
        waitingActors.clear();
        waitingLevels.clear();
        preparedWorld = nullptr;
        prepareSince = newLakeLoaded = 0;
        loadTries = 0;
    }

    inline AActor* ButterflyActor()
    {
        return FindObject<AActor>(L"/Game/Athena/Maps/Athena_POI_Foundations.Athena_POI_Foundations.PersistentLevel.BP_Butterfly_4");
    }
    inline ABP_IslandScripting_C* IslandScript()
    {
        return FindObject<ABP_IslandScripting_C>(L"/Game/Athena/Maps/Athena_POI_Foundations.Athena_POI_Foundations.PersistentLevel.BP_IslandScripting3");
    }
    // The game sets this to 1 for the time everyone spends inside the butterfly.
    inline bool InsideButterfly()
    {
        auto actor = ButterflyActor();
        if (!actor) return false;
        static const int state = actor->GetOffset("SequenceState", false);
        return state >= 0 && actor->Get<int>(state) == 1;
    }

    inline void ShowPortal()
    {
        if (!ButterflyMatch() || portalWorld == GetWorld()) return;
        static ULONGLONG next = 0;
        if (GetTickCount64() < next) return;
        next = GetTickCount64() + 1000;
        auto script = IslandScript();
        if (!script) return;
        portalWorld = GetWorld();
        if (script->GetOffset("IsDeimosActive", false) < 0) { LOG_INFO(LogDev, "LiveNite: portal switch not found"); return; }
        // Players only hear about the switch if the script is sent to them at all.
        const int role = script->GetOffset("RemoteRole", false);
        const int before = role < 0 ? -1 : script->Get<uint8_t>(role);
        static auto replicate = FindObject<UFunction>(L"/Script/Engine.Actor.SetReplicates");
        if (before == 0 && replicate)
            for (bool on : { false, true }) script->ProcessEvent(replicate, &on);
        script->FlushNetDormancy();
        script->IsDeimosActive() = true;
        script->OnRep_IsDeimosActive();
        script->ForceNetUpdate();
        LOG_INFO(LogDev, "LiveNite: opened the sky portal, sent to players {} (was {})", role < 0 ? -1 : (int)script->Get<uint8_t>(role), before);
    }

    // The map is made of pieces, and every piece streams in a level of its own. A piece inside another piece's
    // level has to be switched on as well.
    inline AActor* LakePiece(const std::string& name)
    {
        return FindObject<AActor>("/Game/Athena/Maps/Athena_POI_Foundations.Athena_POI_Foundations.PersistentLevel." + name);
    }
    inline UObject* LevelOf(ULevelStreaming* stream)
    {
        static const int slot = stream->GetOffset("LoadedLevel", false);
        return slot < 0 ? nullptr : stream->Get<UObject*>(slot);
    }
    inline UObject* LevelOf(AActor* piece)
    {
        static const int slot = piece->GetOffset("LevelStreamInfo", false);
        auto stream = slot < 0 ? nullptr : piece->Get<ULevelStreaming*>(slot);
        return stream ? LevelOf(stream) : nullptr;
    }
    inline std::vector<AActor*> PiecesInside(const char* level)
    {
        static auto kind = FindObject<UClass>(L"/Script/FortniteGame.BuildingFoundation");
        std::vector<AActor*> found;
        auto pieces = UGameplayStatics::GetAllActorsOfClass(GetWorld(), kind);
        for (int i = 0; i < pieces.Num(); ++i)
            if (auto piece = pieces.at(i); piece && piece->GetPathName().find(level) != std::string::npos) found.push_back(piece);
        pieces.Free();
        return found;
    }

    inline bool PieceFlag(AActor* piece, const char* name)
    {
        auto flag = piece->GetProperty(name, false);
        return flag && piece->ReadBitfieldValue(piece->GetOffset(name), GetFieldMask(flag));
    }
    inline void SetPieceFlag(AActor* piece, const char* name, bool on)
    {
        if (auto flag = piece->GetProperty(name, false)) piece->SetBitfieldValue(piece->GetOffset(name), GetFieldMask(flag), on);
    }
    inline ULevelStreaming* StreamOf(AActor* piece)
    {
        static const int slot = piece->GetOffset("LevelStreamInfo", false);
        return slot < 0 ? nullptr : piece->Get<ULevelStreaming*>(slot);
    }
    inline std::string LevelName(AActor* piece)
    {
        static const int slot = piece->GetOffset("LevelToStream", false);
        return slot < 0 ? std::string() : piece->Get<FName>(slot).ToString();
    }
    inline void SetStream(ULevelStreaming* stream, bool load, bool show)
    {
        static auto visible = FindObject<UFunction>(L"/Script/Engine.LevelStreaming.SetShouldBeVisible");
        static auto loaded = FindObject<UFunction>(L"/Script/Engine.LevelStreaming.SetShouldBeLoaded");
        if (!stream || !visible || !loaded) return;
        stream->ProcessEvent(loaded, &load);
        stream->ProcessEvent(visible, &show);
    }
    inline bool IsShown(ULevelStreaming* stream)
    {
        static auto visible = FindObject<UFunction>(L"/Script/Engine.LevelStreaming.IsLevelVisible");
        bool shown = false;
        if (stream && visible) stream->ProcessEvent(visible, &shown);
        return shown;
    }
    inline void DescribePiece(const char* when, AActor* piece)
    {
        if (!piece) { LOG_INFO(LogDev, "LiveNite: {}: piece not found", when); return; }
        const int name = piece->GetOffset("LevelToStream", false), type = piece->GetOffset("DynamicFoundationType", false);
        auto stream = StreamOf(piece);
        LOG_INFO(LogDev, "LiveNite: {}: {} level name {} type {} enabled {} server ready {} has stream {} loaded {} visible {}", when, piece->GetName(),
            name < 0 ? std::string("?") : piece->Get<FName>(name).ToString(), type < 0 ? -1 : (int)piece->Get<uint8_t>(type),
            PieceFlag(piece, "bFoundationEnabled"), PieceFlag(piece, "bServerStreamedInLevel"), stream != nullptr, stream && LevelOf(stream), IsShown(stream));
    }

    inline std::unordered_set<const void*> NewLakeLevels()
    {
        std::unordered_set<const void*> levels;
        for (auto stream : hiddenLake) if (auto level = LevelOf(stream)) levels.insert(level);
        return levels;
    }
    // Until the event the new lake stays in the server's world, but nothing can touch it. Taking its levels out
    // of the world and putting them back left its chests and rocks hidden in the players' games.
    inline int SetLevelsSolid(const std::unordered_set<const void*>& levels, std::unordered_set<AActor*>& waiting, bool solid)
    {
        static auto get = FindObject<UFunction>(L"/Script/Engine.Actor.GetActorEnableCollision");
        static auto set = FindObject<UFunction>(L"/Script/Engine.Actor.SetActorEnableCollision");
        if (!get || !set) { LOG_INFO(LogDev, "LiveNite: collision switch not found"); return 0; }
        auto actors = UGameplayStatics::GetAllActorsOfClass(GetWorld(), AActor::StaticClass());
        int changed = 0;
        for (int i = 0; i < actors.Num(); ++i)
        {
            auto actor = actors.at(i);
            if (!actor || !levels.contains(actor->GetOuter())) continue;
            if (solid) { if (!waiting.contains(actor)) continue; }
            else
            {
                bool was = false;
                actor->ProcessEvent(get, &was);
                if (!was) continue;
                waiting.insert(actor);
            }
            actor->ProcessEvent(set, &solid);
            ++changed;
        }
        actors.Free();
        return changed;
    }
    inline void SetNewLakeSolid(bool solid)
    {
        const auto levels = NewLakeLevels();
        const int changed = SetLevelsSolid(levels, waitingActors, solid);
        if (solid) { waitingActors.clear(); waitingLevels.clear(); }
        else waitingLevels = levels;
        LOG_INFO(LogDev, "LiveNite: {} things in {} levels of the new lake are {} solid", changed, levels.size(), solid ? "now" : "not yet");
    }
    inline void ReportHidden(const char* when)
    {
        static auto kind = FindObject<UClass>(L"/Script/FortniteGame.BuildingSMActor");
        const auto levels = NewLakeLevels();
        auto actors = UGameplayStatics::GetAllActorsOfClass(GetWorld(), kind);
        int total = 0, hidden = 0;
        for (int i = 0; i < actors.Num(); ++i)
        {
            auto actor = actors.at(i);
            if (!actor || !levels.contains(actor->GetOuter())) continue;
            ++total;
            if (PieceFlag(actor, "bHidden")) ++hidden;
        }
        actors.Free();
        LOG_INFO(LogDev, "LiveNite: {}: {} of {} objects in the new lake are hidden on the server", when, hidden, total);
    }

    // Runs when the match opens, before anyone has joined. Once the new lake and the pieces inside it are
    // loaded, the server makes them not solid, and players are told the lake is switched off.
    inline void HideNewLake()
    {
        if (!ButterflyMatch() || preparedWorld == GetWorld()) return;
        static ULONGLONG next = 0;
        const auto now = GetTickCount64();
        if (now < next) return;
        next = now + 250;
        auto lake = LakePiece("LF_Lake2");
        if (!lake) return;
        constexpr uint8_t startsHidden = 3;
        static const int type = lake->GetOffset("DynamicFoundationType", false);
        if (!prepareSince)
        {
            prepareSince = now;
            DescribePiece("match start", LakePiece("LF_Lake1"));
            DescribePiece("match start", lake);
        }
        auto stream = StreamOf(lake);
        if (!IsShown(stream))
        {
            if (now - prepareSince < (loadTries + 1) * 6000ULL) return;
            if (loadTries == 3)
            {
                preparedWorld = GetWorld();
                DescribePiece("new lake did not load", lake);
                return;
            }
            // Ask again the way the event does, then directly.
            if (loadTries++ == 0)
            {
                static auto enable = FindObject<UFunction>(L"/Script/FortniteGame.BuildingFoundation.SetDynamicFoundationEnabled");
                if (type >= 0) lake->Get<uint8_t>(type) = startsHidden;
                SetPieceFlag(lake, "bServerStreamedInLevel", false);
                if (enable) for (bool on : { false, true }) lake->ProcessEvent(enable, &on);
            }
            else if (stream) SetStream(stream, true, true);
            else ShowFoundation(lake, true);
            DescribePiece("asked for the new lake again", lake);
            return;
        }
        if (!newLakeLoaded) newLakeLoaded = now;
        const auto pieces = PiecesInside("Athena_POI_Lake_003_");
        size_t ready = 0;
        for (auto piece : pieces)
        {
            if (newLake.insert(piece).second) ShowFoundation(piece, true);
            if (IsShown(StreamOf(piece))) ++ready;
        }
        if (ready < pieces.size() && now - newLakeLoaded < 10000) return;

        preparedWorld = GetWorld();
        std::unordered_set<std::string> oldNames;
        for (auto piece : PiecesInside("Athena_POI_Lake_002_")) oldNames.insert(LevelName(piece));
        for (auto piece : pieces)
        {
            DescribePiece("inside the new lake", piece);
            const auto name = LevelName(piece);
            const bool shared = !name.empty() && oldNames.contains(name);
            if (shared) sharedNames.insert(name);
            if (auto inner = StreamOf(piece)) (shared ? sharedHouses : hiddenLake).push_back(inner);
        }
        hiddenLake.push_back(stream);
        SetNewLakeSolid(false);
        ReportHidden("match start");
        if (type >= 0) lake->Get<uint8_t>(type) = startsHidden;
        SetPieceFlag(lake, "bFoundationEnabled", false);
        SetPieceFlag(lake, "bServerStreamedInLevel", false);
        lake->FlushNetDormancy();
        lake->ForceNetUpdate();
        newLake.clear();
        LOG_INFO(LogDev, "LiveNite: the new lake is ready and waiting, {} of {} pieces loaded, {} shared with the old lake", ready, pieces.size(), sharedHouses.size());
    }

    // The levels of the new lake that the game still has.
    inline void RevealNewLake()
    {
        auto& streams = GetWorld()->GetStreamingLevels();
        for (int i = 0; i < streams.Num(); ++i)
        {
            auto stream = streams.at(i);
            if (!stream || IsShown(stream)) continue;
            for (auto* list : { &hiddenLake, &sharedHouses })
                if (std::find(list->begin(), list->end(), stream) != list->end()) SetStream(stream, true, true);
        }
    }

    // The old lake and the island are marked as permanent when the match starts, so the game would ignore its
    // own request to take them away. Give them back the setting they have in the map, and note their levels.
    inline void PrepareLake()
    {
        oldLake.clear();
        auto pieces = PiecesInside("Athena_POI_Lake_002_");
        for (auto name : { "LF_Lake1", "LF_FloatingIsland" })
        {
            auto piece = LakePiece(name);
            if (!piece) continue;
            constexpr uint8_t startsHidden = 3;
            static const int type = piece->GetOffset("DynamicFoundationType", false);
            if (type >= 0) piece->Get<uint8_t>(type) = startsHidden;
            pieces.push_back(piece);
        }
        for (auto piece : pieces)
            if (auto level = LevelOf(piece); level && !sharedNames.contains(LevelName(piece))) oldLake.push_back(level->GetPathName());
        LOG_INFO(LogDev, "LiveNite: the old lake has {} pieces and {} levels of its own", pieces.size(), oldLake.size());
    }

    // Take away any level of the old lake and the island that is still there. The island's level also holds
    // the field that lifts players up.
    inline void UnloadOldLake()
    {
        static auto visible = FindObject<UFunction>(L"/Script/Engine.LevelStreaming.SetShouldBeVisible");
        static auto loaded = FindObject<UFunction>(L"/Script/Engine.LevelStreaming.SetShouldBeLoaded");
        if (!visible || !loaded) return;
        auto& streams = GetWorld()->GetStreamingLevels();
        for (int i = 0; i < streams.Num(); ++i)
        {
            auto stream = streams.at(i);
            auto level = stream ? LevelOf(stream) : nullptr;
            if (!level) continue;
            const auto path = level->GetPathName();
            auto left = std::find(oldLake.begin(), oldLake.end(), path);
            if (left == oldLake.end()) continue;
            oldLake.erase(left);
            bool no = false;
            stream->ProcessEvent(visible, &no);
            no = false;
            stream->ProcessEvent(loaded, &no);
            LOG_INFO(LogDev, "LiveNite: unloaded {}", path);
        }
    }

    inline bool NearLake(AActor* actor)
    {
        constexpr float reach = 9000.f, lakeX = 66048.f, lakeY = -43008.f;
        const auto at = actor->GetActorLocation();
        const float x = (float)at.X - lakeX, y = (float)at.Y - lakeY;
        return x * x + y * y <= reach * reach;
    }

    template <typename Where> inline int ClearItems(Where&& here)
    {
        auto pickups = UGameplayStatics::GetAllActorsOfClass(GetWorld(), AFortPickup::StaticClass());
        int cleared = 0;
        for (int i = 0; i < pickups.Num(); ++i)
        {
            auto pickup = pickups.at(i);
            if (!pickup || !here(pickup)) continue;
            pickup->K2_DestroyActor();
            ++cleared;
        }
        pickups.Free();
        return cleared;
    }
    inline void ClearOldLoot()
    {
        LOG_INFO(LogDev, "LiveNite: cleared {} items left by the old lake", ClearItems(NearLake));
    }

    // Fills every loot spot in a place once. The game keeps a spot after its loot is out, so this has to
    // remember which ones it used.
    template <typename Where> inline int FillSpots(AFortGameStateAthena* state, Where&& here)
    {
        auto kind = FindObject<UClass>(L"/Game/Athena/Environments/Blueprints/Tiered_Athena_FloorLoot_01.Tiered_Athena_FloorLoot_01_C");
        if (!kind) return 0;
        auto spots = UGameplayStatics::GetAllActorsOfClass(GetWorld(), kind);
        int used = 0;
        for (int i = 0; i < spots.Num(); ++i)
        {
            auto spot = static_cast<ABuildingContainer*>(spots.at(i));
            if (!spot || !here(spot) || !usedSpots.insert(spot).second) continue;
            const auto offset = spot->GetLootSpawnLocation_Athena();
            const auto at = spot->GetActorLocation() + spot->GetActorForwardVector() * offset.X + spot->GetActorRightVector() * offset.Y + spot->GetActorUpVector() * offset.Z;
            for (auto& drop : PickLootDrops(UKismetStringLibrary::Conv_StringToName(L"Loot_AthenaFloorLoot"), state->GetWorldLevel(), -1, false))
            {
                PickupCreateData data;
                data.bToss = true;
                data.ItemEntry = drop.ItemEntry;
                data.SpawnLocation = at;
                data.SourceType = EFortPickupSourceTypeFlag::GetContainerValue();
                data.bRandomRotation = true;
                data.bShouldFreeItemEntryWhenDeconstructed = true;
                AFortPickup::SpawnPickup(data);
            }
            ++used;
        }
        spots.Free();
        return used;
    }
    // The loot waits for the whole lake, or it would fall through.
    inline void SpawnNewLoot(AFortGameStateAthena* state)
    {
        if (hiddenLake.empty()) return;
        for (auto level : hiddenLake) if (!IsShown(level)) return;
        const int used = FillSpots(state, NearLake);
        if (used) LOG_INFO(LogDev, "LiveNite: put loot on {} spots of the new lake", used);
    }

    inline bool LakeCleared();
    inline void ChangeLake(AFortGameStateAthena* state)
    {
        if (state && LakeCleared()) lakeSince = GetTickCount64();
        if (!lakeSince || !state) return;
        static ULONGLONG next = 0;
        const auto now = GetTickCount64();
        // The game has just asked for the swap itself. Let it work first.
        if (now < next || now - lakeSince < 1500) return;
        next = now + 500;
        if (!lakeEmptied)
        {
            lakeEmptied = true;
            for (auto name : { "LF_Lake1", "LF_FloatingIsland" }) ShowFoundation(LakePiece(name), false);
            DescribePiece("at the swap", LakePiece("LF_Lake2"));
            RevealNewLake();
            SetNewLakeSolid(true);
            ReportHidden("at the swap");
            ShowFoundation(LakePiece("LF_Lake2"), true);
            ClearOldLoot();
        }
        UnloadOldLake();
        RevealNewLake();
        for (auto piece : PiecesInside("Athena_POI_Lake_003_"))
            if (newLake.insert(piece).second) ShowFoundation(piece, true);
        // The old lake takes a moment to go, and loot would land on it.
        if (now - lakeSince >= 4000) SpawnNewLoot(state);
        // Everyone is back soon after this.
        if (now - lakeSince < 60000) return;
        lakeSince = 0;
        auto& streams = GetWorld()->GetStreamingLevels();
        for (int i = 0; i < streams.Num(); ++i)
        {
            auto level = streams.at(i) && IsShown(streams.at(i)) ? LevelOf(streams.at(i)) : nullptr;
            if (!level) continue;
            const auto path = level->GetPathName();
            if (path.find("Athena_POI_Lake_002_") != std::string::npos || path.find("Athena_POI_LakeIsland_") != std::string::npos)
                LOG_INFO(LogDev, "LiveNite: still there: {}", path);
        }
        int ready = 0;
        for (auto piece : newLake)
            if (IsShown(StreamOf(piece))) ++ready;
            else DescribePiece("missing after the event", piece);
        auto lake = LakePiece("LF_Lake2");
        DescribePiece("after the event", lake);
        ReportHidden("after the event");
        LOG_INFO(LogDev, "LiveNite: new lake shown {}, {} of its {} pieces shown, {} old levels not found", lake && IsShown(StreamOf(lake)), ready, newLake.size(), oldLake.size());
    }

    inline bool CrackCube()
    {
        if (!ButterflyMatch() || butterflyDue) return false;
        auto script = IslandScript();
        const int slot = script ? script->GetOffset("CubeBP", false) : -1;
        auto cube = slot < 0 ? nullptr : script->Get<AActor*>(slot);
        auto crack = cube ? cube->FindFunction("CrackLeadup") : nullptr;
        if (!crack || !script->FindFunction("StartButterflyOnPlaylistLoaded")) return false;
        PrepareLake();
        cube->ProcessEvent(crack, nullptr);
        butterflyDue = GetTickCount64() + CrackTime;
        LOG_INFO(LogDev, "LiveNite: the Cube is cracking");
        return true;
    }

    // Epic's own start. Unlike ButterflySequence alone, it also clears the lake afterwards.
    inline void StartButterfly()
    {
        if (!butterflyDue || GetTickCount64() < butterflyDue) return;
        butterflyDue = 0;
        auto script = IslandScript();
        auto start = script ? script->FindFunction("StartButterflyOnPlaylistLoaded") : nullptr;
        unsigned char playlist[64]{};
        if (start) script->ProcessEvent(start, playlist);
        LOG_INFO(LogDev, "LiveNite: started Butterfly {}", start != nullptr);
    }

    // True once, when the game has taken the Cube and the portal away.
    inline bool LakeCleared()
    {
        if (!ButterflyMatch() || lakeWorld == GetWorld()) return false;
        static ULONGLONG next = 0;
        if (GetTickCount64() < next) return false;
        next = GetTickCount64() + 500;
        auto script = IslandScript();
        const int cleared = script ? script->GetOffset("LevelActorsDeletedInt", false) : -1;
        if (cleared < 0 || script->Get<int>(cleared) != 1) return false;
        lakeWorld = GetWorld();
        LOG_INFO(LogDev, "LiveNite: the Cube and the portal are gone");
        return true;
    }

    // Everyone should be flying inside the butterfly, with a speed to fly at.
    inline void KeepFlying(AFortPlayerPawn* pawn, bool report)
    {
        if (!InsideButterfly()) return;
        static const int slot = pawn->GetOffset("CharacterMovement", false);
        auto movement = slot < 0 ? nullptr : pawn->Get<UObject*>(slot);
        if (!movement) return;
        static const int mode = movement->GetOffset("MovementMode", false);
        static const int speed = movement->GetOffset("MaxFlySpeed", false);
        static const int velocity = movement->GetOffset("Velocity", false);
        if (mode < 0 || speed < 0 || velocity < 0) return;
        const int modeBefore = movement->Get<uint8_t>(mode);
        const float speedBefore = movement->Get<float>(speed);
        constexpr uint8_t flying = 5;
        static auto set = FindObject<UFunction>(L"/Script/Engine.CharacterMovementComponent.SetMovementMode");
        if (modeBefore != flying && set)
        {
            uint8_t params[2]{ flying, 0 };
            movement->ProcessEvent(set, params);
        }
        if (speedBefore < 1.f) movement->Get<float>(speed) = 600.f;
        if (!report) return;
        const auto moving = movement->Get<FVector>(velocity);
        const auto at = pawn->GetActorLocation();
        LOG_INFO(LogDev, "LiveNite: inside, mode {} speed {} velocity {} {} {} at {} {} {}", modeBefore, speedBefore,
            (float)moving.X, (float)moving.Y, (float)moving.Z, (float)at.X, (float)at.Y, (float)at.Z);
    }
}