#pragma once
#include "LiveNiteVault.h"
#include "FortGameModeAthena.h"
#include "FortPlayerControllerAthena.h"
#include "FortAthenaMutator_InventoryOverride.h"
#include <unordered_map>

// 11.30: Star Wars: Live at Risky Reels. Epic ran it from one main server ("root") that told every match
// server ("edge") which part to play, while a presenter moved the questions along. A private match has
// neither, so this server takes both parts in turn and moves the show along by itself. The game decides
// what to do from one stored role, so no game code is changed.
namespace LiveNite
{
    enum MeshRole : uint8_t { RootRole = 0, EdgeRole = 2, NoRole = 255 };

    inline UObject* meshNetwork = nullptr;
    inline AActor* galileoLoader = nullptr;
    inline AActor* galileo = nullptr;
    inline UWorld* galileoWorld = nullptr;
    inline ULONGLONG galileoSince = 0, galileoDue = 0, galileoGiveUp = 0;
    inline bool galileoRequested = false;
    inline int galileoStep = -1;
    inline std::unordered_map<UObject*, int> sabreColours;
    struct HoldSabre { AFortPlayerControllerAthena* player; UFortItemDefinition* sabre; ULONGLONG due; };
    inline std::vector<HoldSabre> sabresToHold;
    inline bool sabresGiven = false;

    inline void ResetGalileo()
    {
        sabreColours.clear();
        sabresToHold.clear();
        sabresGiven = false;
        meshNetwork = nullptr;
        galileoLoader = galileo = nullptr;
        galileoWorld = nullptr;
        galileoSince = galileoDue = galileoGiveUp = 0;
        galileoRequested = false;
        galileoStep = -1;
    }
    inline void PlayAs(MeshRole role)
    {
        static const int offset = meshNetwork->GetOffset("NodeType", false);
        if (offset >= 0) meshNetwork->Get<uint8_t>(offset) = role;
    }
    inline int& Number(UObject* object, const char* name)
    {
        static int missing = 0;
        const int offset = object->GetOffset(name, false);
        if (offset >= 0) return object->Get<int>(offset);
        LOG_INFO(LogDev, "LiveNite: Risky Reels has no {}", name);
        return missing = -100;
    }
    inline AActor* FirstActor(const std::string& type)
    {
        auto found = FindObject<UClass>(type);
        if (!found) return nullptr;
        auto actors = UGameplayStatics::GetAllActorsOfClass(GetWorld(), found);
        auto first = actors.Num() > 0 ? actors.at(0) : nullptr;
        actors.Free();
        return first;
    }
    inline void SendGalileo()
    {
        galileo->FlushNetDormancy();
        galileo->ForceNetUpdate();
    }

    // The chest asks the match rules to give every player the lightsaber they voted for. The rules list the four
    // lightsabers, but handing them out does nothing on this server. These two step in where the event asks: the
    // first remembers each player's colour, the second gives that lightsaber.
    using ScriptCall = void(*)(UObject* context, FFrame& stack, void* result);
    inline ScriptCall markColour = nullptr, applyLoadout = nullptr;

    // Reads a call's values, then puts the call back as it was, so that the game's own function can read them too.
    struct CallReader
    {
        FFrame& stack;
        uint8* code;
        void* chain;
        explicit CallReader(FFrame& frame) : stack(frame), code(frame.Code), chain(frame.GetPropertyChainForCompiledIn()) {}
        ~CallReader() { stack.Code = code; stack.GetPropertyChainForCompiledIn() = chain; }
    };
    inline void HoldItem(AFortPlayerControllerAthena* player, UFortItem* item)
    {
        const auto id = item->GetItemEntry()->GetItemGuid();
        player->ServerExecuteInventoryItemHook(player, id);
        player->ClientEquipItem(id, true);
    }
    inline void GiveSabre(UObject* rules, UObject* state)
    {
        auto player = state ? Cast<AFortPlayerControllerAthena>(((AActor*)state)->GetOwner()) : nullptr;
        auto inventory = player && player->GetMyFortPawn() ? player->GetWorldInventory() : nullptr;
        if (!inventory) { LOG_INFO(LogDev, "LiveNite: no lightsaber, player {} has no inventory", player != nullptr); return; }
        auto& kits = ((AFortAthenaMutator_InventoryOverride*)rules)->GetInventoryLoadouts();
        if (kits.Num() <= 0) { LOG_INFO(LogDev, "LiveNite: no lightsabers are listed"); return; }
        // Someone who did not vote gets the first one.
        const auto voted = sabreColours.find(state);
        const int colour = voted != sabreColours.end() && voted->second >= 0 && voted->second < kits.Num() ? voted->second : 0;
        auto& kit = kits.at(colour).Loadout;
        static auto melee = FindObject<UClass>(L"/Script/FortniteGame.FortWeaponMeleeItemDefinition");
        static auto weapon = FindObject<UClass>(L"/Script/FortniteGame.FortWeaponItemDefinition");
        UFortItemDefinition* sabre = nullptr;
        for (int i = 0; i < kit.Num(); ++i)
            if (auto item = kit.at(i, FItemAndCount::GetStructSize()).GetItem(); item && melee && item->IsA(melee)) { sabre = item; break; }
        if (!sabre) { LOG_INFO(LogDev, "LiveNite: lightsaber {} has no weapon among {} items", colour + 1, kit.Num()); return; }

        auto held = inventory->FindItemInstance(sabre);
        if (!held)
        {
            // Five places. A full player drops the last weapon to make room, as picking up another one would.
            auto pickaxe = inventory->GetPickaxeInstance();
            auto& items = inventory->GetItemList().GetItemInstances();
            UFortItem* last = nullptr;
            int used = 0;
            for (int i = 0; i < items.Num(); ++i)
            {
                auto item = items.at(i);
                auto type = item ? item->GetItemEntry()->GetItemDefinition() : nullptr;
                if (!type || item == pickaxe || !(IsPrimaryQuickbar(type) || (melee && type->IsA(melee)))) continue;
                ++used;
                if (weapon && type->IsA(weapon)) last = item;
            }
            if (used >= 5 && last)
            {
                LOG_INFO(LogDev, "LiveNite: {} places used, dropping {}", used, last->GetItemEntry()->GetItemDefinition()->GetName());
                AFortPlayerController::ServerAttemptInventoryDropHook(player, last->GetItemEntry()->GetItemGuid(), last->GetItemEntry()->GetCount());
            }
            inventory->AddItem(sabre, nullptr, 1, -1, true);
            inventory->Update();
            held = inventory->FindItemInstance(sabre);
        }
        LOG_INFO(LogDev, "LiveNite: lightsaber {} of {}, voted {}, {}, given {}", colour + 1, kits.Num(), voted != sabreColours.end(), sabre->GetName(), held != nullptr);
        if (!held) return;
        HoldItem(player, held);
        // The first request can reach the player before the lightsaber does.
        sabresToHold.push_back({ player, sabre, GetTickCount64() + 1500 });
    }
    inline void HoldSabres()
    {
        const auto now = GetTickCount64();
        for (size_t i = 0; i < sabresToHold.size();)
        {
            const auto next = sabresToHold[i];
            if (now < next.due) { ++i; continue; }
            sabresToHold.erase(sabresToHold.begin() + i);
            auto& connections = GetWorld()->GetNetDriver()->GetClientConnections();
            for (int c = 0; c < connections.Num(); ++c)
            {
                auto connection = connections.at(c);
                if (!connection || (UObject*)connection->GetPlayerController() != (UObject*)next.player) continue;
                auto pawn = next.player->GetMyFortPawn();
                auto inventory = next.player->GetWorldInventory();
                auto item = pawn && inventory ? inventory->FindItemInstance(next.sabre) : nullptr;
                auto holding = pawn ? pawn->GetCurrentWeapon() : nullptr;
                LOG_INFO(LogDev, "LiveNite: holding {}", holding ? holding->GetName() : "nothing");
                if (item) HoldItem(next.player, item);
            }
        }
    }
    inline void OnMarkColour(UObject* context, FFrame& stack, void* result)
    {
        UObject* state = nullptr;
        int colour = -1;
        {
            CallReader call(stack);
            stack.StepCompiledIn(&state);
            stack.StepCompiledIn(&colour);
        }
        if (state) sabreColours[state] = colour;
        LOG_INFO(LogDev, "LiveNite: lightsaber colour {}", colour + 1);
        markColour(context, stack, result);
    }
    inline void OnApplyLoadout(UObject* context, FFrame& stack, void* result)
    {
        UObject* state = nullptr;
        {
            CallReader call(stack);
            stack.StepCompiledIn(&state);
        }
        applyLoadout(context, stack, result);
        sabresGiven = true;
        GiveSabre(context, state);
    }
    inline void WatchLightsabers()
    {
        if (applyLoadout) return;
        auto mark = FindObject<UFunction>(L"/Script/FortniteGame.FortAthenaMutator_GalileoEquipment.MarkPlayerLoadoutChoice");
        auto apply = FindObject<UFunction>(L"/Script/FortniteGame.FortAthenaMutator_GalileoEquipment.ApplyPlayerLoadout");
        LOG_INFO(LogDev, "LiveNite: lightsaber rules found {} {}", mark != nullptr, apply != nullptr);
        if (!mark || !apply) return;
        markColour = reinterpret_cast<ScriptCall>(mark->GetFunc());
        applyLoadout = reinterpret_cast<ScriptCall>(apply->GetFunc());
        mark->GetFunc() = reinterpret_cast<void*>(OnMarkColour);
        apply->GetFunc() = reinterpret_cast<void*>(OnApplyLoadout);
    }

    // Tells every player's game that it is connected to the event. Their games then get ready by themselves.
    inline bool ShareMeshStatus(AFortGameStateAthena* state)
    {
        const std::string type = "/Script/FortniteGame.MeshNetworkStatus";
        const int status = state->GetOffset("MeshNetworkStatus", false);
        auto enabled = FindPropertyStruct(type, "bEnabled", false), connected = FindPropertyStruct(type, "bConnectedToRoot", false);
        const int role = FindOffsetStruct(type, "GameServerNodeType", false);
        if (status < 0 || !enabled || !connected || role <= 0) return false;
        auto data = reinterpret_cast<unsigned char*>(state) + status;
        SetBitfield(reinterpret_cast<PlaceholderBitfield*>(data + FindOffsetStruct(type, "bEnabled", false)), GetFieldMask(enabled), true);
        SetBitfield(reinterpret_cast<PlaceholderBitfield*>(data + FindOffsetStruct(type, "bConnectedToRoot", false)), GetFieldMask(connected), true);
        data[role] = EdgeRole;
        state->ForceNetUpdate();
        LOG_INFO(LogDev, "LiveNite: event status shared, {:02x} {:02x} {:02x}", data[0], data[1], data[2]);
        return true;
    }

    // The final stage, with the pads that players vote on. The other two are Risky Reels on earlier days.
    inline void ShowStage()
    {
        const std::string map = "/Game/Athena/Apollo/Maps/Apollo_POI_Foundations.Apollo_POI_Foundations.PersistentLevel.";
        for (const auto& [name, wanted] : { std::pair{ "LF_Athena_POI_25x25_Risky", false }, std::pair{ "LF_Athena_POI_25x25_Gal_004", false },
            std::pair{ "LF_Athena_POI_25x25_Risky_Gal_Fnl2", true } })
        {
            auto piece = FindObject<AActor>(map + name);
            if (!piece) { LOG_INFO(LogDev, "LiveNite: {} not found", name); continue; }
            auto shown = piece->GetProperty("bServerStreamedInLevel", false);
            const bool visible = shown && piece->ReadBitfieldValue(piece->GetOffset("bServerStreamedInLevel"), GetFieldMask(shown));
            LOG_INFO(LogDev, "LiveNite: {} shown {} wanted {}", name, visible, wanted);
            if (visible != wanted) ShowFoundation(piece, wanted);
        }
    }

    // Loads the event's map at the start of the match, as the game does when it belongs to Epic's network.
    inline void PrepareGalileo(AFortGameStateAthena* state)
    {
        const auto now = GetTickCount64();
        if (galileoWorld != GetWorld())
        {
            ResetGalileo();
            auto type = FindObject<UClass>(L"/Script/MeshNetwork.MeshNetworkSubsystem");
            for (auto found : GetAllObjectsOfClass(type))
                if (!found->GetName().starts_with("Default__")) meshNetwork = found;
            if (!meshNetwork || meshNetwork->GetOffset("NodeType", false) < 0) { LOG_INFO(LogDev, "LiveNite: event network not found"); meshNetwork = nullptr; }
            galileoWorld = GetWorld();
            galileoSince = now;
            if (!meshNetwork) return;
            LOG_INFO(LogDev, "LiveNite: preparing Risky Reels, role was {}", meshNetwork->Get<uint8_t>(meshNetwork->GetOffset("NodeType")));
            PlayAs(EdgeRole);
            if (!ShareMeshStatus(state)) LOG_INFO(LogDev, "LiveNite: event status has an unknown layout");
            ShowStage();
            WatchLightsabers();
            // Parts of the map that already asked for the role are still waiting for an answer.
            for (auto waiting : GetAllObjectsOfClass(FindObject<UClass>(L"/Script/FortniteGame.FortAsyncAction_MeshNetworkReady")))
            {
                if (waiting->GetName().starts_with("Default__")) continue;
                LOG_INFO(LogDev, "LiveNite: answering {}", waiting->GetFullName());
                Call(waiting, "HandleMeshNetworkTypeSet", static_cast<uint8_t>(EdgeRole));
            }
            return;
        }
        if (!meshNetwork || galileo) return;
        if (!galileoLoader) galileoLoader = FirstActor("/Game/Athena/Prototype/Blueprints/Galileo/BP_GalileoLoader.BP_GalileoLoader_C");
        if (galileoLoader && !galileoRequested && (Flag(galileoLoader, "LoadGalileoMap") || now - galileoSince > 5000))
        {
            galileoRequested = true;
            const bool itself = Flag(galileoLoader, "LoadGalileoMap");
            if (!itself)
            {
                const int load = galileoLoader->GetOffset("LoadGalileoMap", false);
                galileoLoader->FlushNetDormancy();
                if (load >= 0) galileoLoader->Get<bool>(load) = true;
                Call(galileoLoader, "OnRep_LoadGalileoMap", 0);
            }
            galileoLoader->FlushNetDormancy();
            galileoLoader->ForceNetUpdate();
            LOG_INFO(LogDev, "LiveNite: loading the Risky Reels map, by itself {}", itself);
        }
        auto script = FirstActor("/Game/Athena/Prototype/Blueprints/Galileo/BP_Galileo_Script.BP_Galileo_Script_C");
        if (!script)
        {
            static UWorld* reported = nullptr;
            if (now - galileoSince > 45000 && reported != GetWorld())
            {
                reported = GetWorld();
                LOG_INFO(LogDev, "LiveNite: Risky Reels map still missing, loader {} asked {}", galileoLoader != nullptr, galileoRequested);
            }
            return;
        }
        galileo = script;
        // The main server's half adds up the votes.
        PlayAs(RootRole);
        Call(galileo, "OnReady_02CEACA3414DFD7F29A0CFBD0722B996", static_cast<uint8_t>(RootRole));
        PlayAs(EdgeRole);
        SendGalileo();
        LOG_INFO(LogDev, "LiveNite: Risky Reels is ready, phase {}, vote pads found {}", Number(galileo, "EventPhase"),
            FirstActor("/Game/Athena/Prototype/Blueprints/Galileo/BP_Galileo_Prop.BP_Galileo_Prop_C") != nullptr);
    }

    // What a match server does once it hears about a new part of the show.
    inline void FollowPhase(int phase)
    {
        PlayAs(EdgeRole);
        const char* started = phase == 1 ? "OnRep_Sequence1StartTime" : phase == 5 ? "OnRep_Sequence2StartTime" : phase == 6 ? "OnRep_Sequence3StartTime" : nullptr;
        if (started) Call(galileo, started, 0);
        Call(galileo, "OnRep_EventPhase", 0);
        SendGalileo();
        LOG_INFO(LogDev, "LiveNite: Risky Reels part {}", phase);
    }
    inline void PlayPhase(int phase)
    {
        PlayAs(RootRole);
        Call(galileo, "RootSetPhase", phase);
        FollowPhase(phase);
    }
    // Loads the opening before it starts, so that nobody misses the first seconds of it.
    inline void LeadUp()
    {
        const int rules = galileo->GetOffset("MutatorRef", false);
        LOG_INFO(LogDev, "LiveNite: event match rules found {}", rules >= 0 && galileo->Get<UObject*>(rules) != nullptr);
        if (rules >= 0 && !galileo->Get<UObject*>(rules)) Call(galileo, "SetFinalLocationMutator", 0);
        Number(galileo, "EventPhase") = 0;
        FollowPhase(0);
    }
    // The arrival. The main server would also load the scene after the landing here, for its own use. This
    // server shares its maps with the players, who would see the parked ship and the Star Destroyers early.
    // The arrival itself loads that scene just before the landing.
    inline void Arrive()
    {
        FILETIME time{};
        GetSystemTimeAsFileTime(&time);
        const int start = galileo->GetOffset("Sequence1StartTime", false);
        // The game counts from the year 1, Windows from 1601.
        if (start >= 0) galileo->Get<__int64>(start) = ((static_cast<__int64>(time.dwHighDateTime) << 32) | time.dwLowDateTime) + 504911232000000000LL;
        Number(galileo, "EventPhase") = 1;
        FollowPhase(1);
    }
    inline void OpenVoting()
    {
        if (!Flag(galileo, "BindForVotes"))
        {
            const int bind = galileo->GetOffset("BindForVotes", false), mix = galileo->GetOffset("PushCineMix", false);
            if (bind >= 0) galileo->Get<bool>(bind) = true;
            if (mix >= 0) galileo->Get<bool>(mix) = false;
            Call(galileo, "OnRep_BindForVotes", 0);
            Call(galileo, "OnRep_PushCineMix", 0);
            PlayAs(RootRole);
            Call(galileo, "RepAllOn", 0);
            Call(galileo, "QuestionsIntro", 0);
            PlayAs(EdgeRole);
        }
        SendGalileo();
        LOG_INFO(LogDev, "LiveNite: voting opened");
    }
    inline void AskQuestion()
    {
        PlayAs(RootRole);
        Call(galileo, "RootCallProgressQuestion", 0);
        PlayAs(EdgeRole);
        Call(galileo, "OnRep_VoteState", 0);
        // Votes are only counted by the main server.
        PlayAs(RootRole);
        SendGalileo();
        LOG_INFO(LogDev, "LiveNite: question {}", Number(galileo, "VoteState") + 1);
    }
    // The last 10 seconds of a vote. The game shows the answer by itself after that.
    inline void CountDown()
    {
        Call(galileo, "StartQuestionCountdown", 0);
        SendGalileo();
        LOG_INFO(LogDev, "LiveNite: vote countdown");
    }
    inline void ShowAnswer()
    {
        const int votes = galileo->GetOffset("VotesArray", false);
        if (votes >= 0)
        {
            auto& counted = galileo->Get<TArray<int>>(votes);
            for (int i = 0; i < counted.Num(); ++i) LOG_INFO(LogDev, "LiveNite: answer {} has {} votes", i + 1, counted.at(i));
        }
        const bool itself = Number(galileo, "VoteState") == -1;
        PlayAs(RootRole);
        if (!itself) Call(galileo, "RootCallShowAnswer", 0);
        PlayAs(EdgeRole);
        Call(galileo, "OnRep_VoteState", 0);
        SendGalileo();
        LOG_INFO(LogDev, "LiveNite: answer shown by itself {}", itself);
        LOG_INFO(LogDev, "LiveNite: winning answer {}", Number(galileo, "WinningIndex") + 1);
    }
    // The lightsaber chest opens when the ship has gone. The show's own film normally unlocks it.
    inline void UnlockChest()
    {
        auto chest = FirstActor("/Game/Athena/Prototype/Blueprints/Galileo/BP_Galileo_Button.BP_Galileo_Button_C");
        const bool open = chest && Flag(chest, "CanInteract");
        // Once somebody has opened it, everyone has their lightsaber and it stays open.
        LOG_INFO(LogDev, "LiveNite: lightsaber chest found {} unlocked {} opened {}", chest != nullptr, open, sabresGiven);
        if (chest && !open && !sabresGiven) Call(galileo, "TurnOffForceFieldCollision", 0);
        // The take-off plays in slow motion. Make sure the match is back at full speed.
        static auto speed = FindObject<UFunction>(L"/Script/Engine.GameplayStatics.SetGlobalTimeDilation");
        static auto library = FindObject<UObject>(L"/Script/Engine.Default__GameplayStatics");
        struct { UObject* world; float speed; } params{ GetWorld(), 1.f };
        if (speed && library) library->ProcessEvent(speed, &params);
        SendGalileo();
    }

    // Every step waits this many seconds after the one before it. A step with a phase waits for the game's own
    // timer to reach that phase instead, and takes over if it has not by then.
    struct ShowStep { float wait; void (*run)(); int phase = 0; };
    inline const std::vector<ShowStep>& Show()
    {
        static const std::vector<ShowStep> steps{
            { 0, LeadUp },
            { 10, Arrive },                     // the Falcon arrives, 156 s
            { 158, [] { PlayPhase(2); } },      // the host and the questions
            { 5, OpenVoting },
            { 8, AskQuestion },                 // what the scene is about. The pads open after 5.5 s
            { 26, CountDown },
            { 12, ShowAnswer },
            { 9, [] { PlayPhase(3); } },        // the film clip, 70 s
            { 60, [] { PlayAs(RootRole); } },
            { 20, nullptr, 4 },
            { 6, AskQuestion },                 // the lightsaber colour, which also decides what the chest gives
            { 26, [] { PlayPhase(5); } },       // TIE fighters cut the countdown short, 27 s
            { 29, [] { PlayPhase(6); } },       // the Falcon takes off, 67 s
            { 85, UnlockChest },
            { 75, nullptr, 7 },                 // back to the normal match
        };
        return steps;
    }

    inline bool StartRiskyReels()
    {
        if (!config->Galileo() || !meshNetwork || !galileo || galileoWorld != GetWorld() || galileoStep >= 0)
        {
            LOG_INFO(LogDev, "LiveNite: Risky Reels cannot start, mode {} network {} map {} step {}", config->Galileo(), meshNetwork != nullptr, galileo != nullptr, galileoStep);
            return false;
        }
        galileoStep = 0;
        galileoDue = GetTickCount64();
        LOG_INFO(LogDev, "LiveNite: Risky Reels started");
        return true;
    }

    inline void TickGalileo(AFortGameStateAthena* state)
    {
        if (!config->Galileo() || !state) return;
        const auto now = GetTickCount64();
        if (galileoStep < 0)
        {
            static ULONGLONG next = 0;
            if (now < next) return;
            next = now + 500;
            PrepareGalileo(state);
            return;
        }
        if (galileoWorld != GetWorld()) { ResetGalileo(); return; }
        HoldSabres();
        const auto& steps = Show();
        if (galileoStep >= static_cast<int>(steps.size())) return;
        const auto& step = steps[galileoStep];
        if (step.phase)
        {
            const bool itself = Number(galileo, "EventPhase") == step.phase;
            if (!itself && now < galileoDue) return;
            LOG_INFO(LogDev, "LiveNite: part {} began by itself {}", step.phase, itself);
            // For the last part the game has already done everything a match server does.
            if (!itself) PlayPhase(step.phase);
            else if (step.phase == 7) SendGalileo();
            else FollowPhase(step.phase);
        }
        else
        {
            if (now < galileoDue) return;
            step.run();
        }
        if (++galileoStep < static_cast<int>(steps.size())) galileoDue = now + static_cast<ULONGLONG>(steps[galileoStep].wait * 1000);
        else LOG_INFO(LogDev, "LiveNite: Risky Reels is over");
    }
}
