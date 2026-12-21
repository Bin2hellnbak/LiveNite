#pragma once
#include <unordered_map>

// Ice Storm ends with frozen shards that send out monsters. Epic's director spawned and steered
// them from its own servers, so this does the same job for the actors that ship with 7.20.
namespace LiveNite
{
    inline constexpr int shardsPerWave = 3;
    inline constexpr int monstersPerShard = 5;
    inline constexpr int monsterLimit = 18;
    inline constexpr float monsterReach = 190.f;
    inline constexpr float monsterSight = 12000.f;

    inline UWorld* monsterWorld = nullptr;
    inline bool stormPlayed = false, monstersActive = false;
    inline ULONGLONG nextWave = 0, nextMonster = 0, nextAttack = 0;
    struct IceShard { FVector place; int left; };
    inline std::vector<IceShard> iceShards;
    inline std::unordered_map<AActor*, ULONGLONG> lastHit;

    inline void ResetMonsters()
    {
        monsterWorld = nullptr;
        stormPlayed = monstersActive = false;
        nextWave = nextMonster = nextAttack = 0;
        iceShards.clear();
        lastHit.clear();
    }

    // Blueprints nobody has used yet are not in memory.
    inline UClass* MonsterClass(const wchar_t* path)
    {
        static auto kind = FindObject<UClass>(L"/Script/Engine.BlueprintGeneratedClass");
        return LoadObject<UClass>(path, kind);
    }

    inline std::vector<AFortPawn*> PlayersToHunt(UNetDriver* driver)
    {
        std::vector<AFortPawn*> result;
        auto& connections = driver->GetClientConnections();
        for (int i = 0; i < connections.Num(); ++i)
        {
            auto connection = connections.at(i);
            auto player = connection ? Cast<AFortPlayerController>(connection->GetPlayerController()) : nullptr;
            auto pawn = player ? static_cast<AFortPawn*>(player->GetMyFortPawn()) : nullptr;
            if (pawn && !pawn->IsActorBeingDestroyed() && pawn->GetHealth() > 0) result.push_back(pawn);
        }
        return result;
    }

    inline bool FindGround(AActor* near_, float angle, float distance, FVector& place)
    {
        auto start = near_->GetActorLocation();
        start.X += std::cos(angle) * distance;
        start.Y += std::sin(angle) * distance;
        auto end = start;
        start.Z += 2500.f;
        end.Z -= 6000.f;
        FHitResult* hit = nullptr;
        TArray<AActor*> ignore;
        if (!UKismetSystemLibrary::LineTraceSingle(GetWorld(), start, end, static_cast<ETraceTypeQuery>(0), false,
            ignore, static_cast<EDrawDebugTrace>(0), true, FLinearColor(), FLinearColor(), 0, &hit) || !hit) return false;
        place = hit->GetLocation();
        return true;
    }

    inline TArray<AActor*> StandingShards()
    {
        static auto kind = FindObject<UClass>(L"/Script/FortniteGame.BuildingRift");
        return UGameplayStatics::GetAllActorsOfClass(GetWorld(), kind);
    }

    inline bool ShardStands(const IceShard& shard)
    {
        auto standing = StandingShards();
        bool found = false;
        for (int i = 0; i < standing.Num() && !found; ++i)
        {
            auto actor = standing.at(i);
            if (!actor || actor->IsActorBeingDestroyed()) continue;
            auto gap = actor->GetActorLocation() - shard.place;
            found = gap.SizeSquared() < 400.f * 400.f;
        }
        standing.Free();
        return found;
    }

    inline void SpawnShards(const std::vector<AFortPawn*>& players)
    {
        static auto shard = MonsterClass(L"/Game/Athena/Deimos/Spawners/RiftSpawners/BP_DeimosRift_Ice_Dynamic.BP_DeimosRift_Ice_Dynamic_C");
        iceShards.clear();
        lastHit.clear();
        auto old = StandingShards();
        for (int i = 0; i < old.Num(); ++i)
            if (old.at(i) && !old.at(i)->IsActorBeingDestroyed()) old.at(i)->K2_DestroyActor();
        old.Free();
        for (auto player : players)
            for (int i = 0; i < shardsPerWave; ++i)
            {
                FVector place;
                const float angle = (i * 120.f + rand() % 70) * 0.0174533f;
                if (!FindGround(player, angle, 2200.f + rand() % 1400, place)) continue;
                iceShards.push_back({ place, monstersPerShard });
                auto actor = shard ? GetWorld()->SpawnActor<AActor>(shard, place, FQuat(), FVector(1, 1, 1),
                    CreateSpawnParameters(ESpawnActorCollisionHandlingMethod::AlwaysSpawn)) : nullptr;
                if (actor)
                    for (auto name : { "RiftIsVisible", "RiftIsActive" })
                    {
                        auto property = actor->GetProperty(std::string("b") + name, false);
                        auto changed = actor->FindFunction(std::string("OnRep_") + name);
                        if (!property || !changed) continue;
                        actor->SetBitfieldValue(std::string("b") + name, GetFieldMask(property), true);
                        actor->ProcessEvent(changed);
                    }
                if (actor) actor->ForceNetUpdate();
                LOG_INFO(LogDev, "LiveNite: ice shard {} at {:.0f} {:.0f} {:.0f}", actor != nullptr, place.X, place.Y, place.Z);
            }
    }

    inline void SpawnMonster(IceShard& shard)
    {
        static auto fiend = MonsterClass(L"/Game/Athena/Deimos/Pawns/Deimos_Fiend_W.Deimos_Fiend_W_C");
        static auto brute = MonsterClass(L"/Game/Athena/Deimos/Pawns/Deimos_Brute_W.Deimos_Brute_W_C");
        const bool big = brute && shard.left == 1;
        auto kind = big ? brute : fiend;
        --shard.left;
        if (!kind) { LOG_INFO(LogDev, "LiveNite: ice monster class not found"); return; }
        auto place = shard.place;
        const float angle = (rand() % 360) * 0.0174533f;
        place.X += std::cos(angle) * 350.f;
        place.Y += std::sin(angle) * 350.f;
        place.Z += big ? 260.f : 160.f;
        auto pawn = GetWorld()->SpawnActor<AFortPawn>(kind, place, FQuat(), FVector(1, 1, 1),
            CreateSpawnParameters(ESpawnActorCollisionHandlingMethod::AlwaysSpawn));
        if (!pawn) { LOG_INFO(LogDev, "LiveNite: ice monster did not spawn"); return; }
        if (!pawn->GetController())
            if (auto possess = pawn->FindFunction("SpawnDefaultController")) pawn->ProcessEvent(possess);
        if (pawn->GetHealth() <= 1.f)
        {
            pawn->SetMaxHealth(big ? 500.f : 100.f);
            pawn->SetHealth(big ? 500.f : 100.f);
        }
        LOG_INFO(LogDev, "LiveNite: ice monster {} health {:.0f} controller {}", pawn->GetName(), pawn->GetHealth(), pawn->GetController() != nullptr);
    }

    // The attack plays its swing here, but the part that takes health away never runs on this server.
    inline void Hurt(AFortPawn* monster, AFortPawn* player, float damage)
    {
        if (!player->CanBeDamaged()) return;
        const float shield = player->GetShield(), health = player->GetHealth();
        const float absorbed = min(shield, damage);
        if (absorbed > 0) player->SetShield(shield - absorbed);
        const float left = health - (damage - absorbed);
        if (left > 0) { if (left < health) player->SetHealth(left); return; }
        static auto kill = FindObject<UFunction>(L"/Script/FortniteGame.FortPawn.ForceKill");
        if (!kill) return;
        struct { FGameplayTag reason; AController* controller; AActor* actor; } params{ FGameplayTag(), player->GetController(), player };
        player->ProcessEvent(kill, &params);
        LOG_INFO(LogDev, "LiveNite: ice monster eliminated a player");
    }

    inline void Attack(AFortPawn* monster, AFortPawn* player)
    {
        const auto now = GetTickCount64();
        auto& last = lastHit[monster];
        if (now - last < 1500) return;
        last = now;
        const bool big = monster->GetName().find("Brute") != std::string::npos;
        static auto fiendHit = MonsterClass(L"/Game/Athena/Deimos/Abilities/NPC/Fiend/Base/GAB_FiendMelee.GAB_FiendMelee_C");
        static auto bruteHit = MonsterClass(L"/Game/Athena/Deimos/Abilities/NPC/Brute/GAB_BruteMelee.GAB_BruteMelee_C");
        static auto activate = FindObject<UFunction>(L"/Script/GameplayAbilities.AbilitySystemComponent.TryActivateAbilityByClass");
        static const int slot = monster->GetOffset("AbilitySystemComponent", false);
        auto abilities = slot < 0 ? nullptr : monster->Get<UObject*>(slot);
        struct { UClass* ability; bool remote; bool result; } params{ big ? bruteHit : fiendHit, true, false };
        if (abilities && activate && params.ability) abilities->ProcessEvent(activate, &params);
        Hurt(monster, player, big ? 20.f : 5.f);
    }

    // Walking by input alone leaves the body pointing wherever it spawned, so turn it toward its target.
    inline void Face(AFortPawn* monster, AFortPawn* target)
    {
        static auto turn = FindObject<UFunction>(L"/Script/Engine.Actor.K2_SetActorRotation");
        static auto aim = FindObject<UFunction>(L"/Script/Engine.Controller.SetControlRotation");
        auto gap = target->GetActorLocation() - monster->GetActorLocation();
        if (gap.X * gap.X + gap.Y * gap.Y < 1.f) return;
        FRotator facing{};
        facing.Yaw = std::atan2(gap.Y, gap.X) * 57.29578f;
        if (auto controller = monster->GetController(); controller && aim) controller->ProcessEvent(aim, &facing);
        struct { FRotator rotation; bool teleport; bool result; } params{ facing, false, false };
        if (turn) monster->ProcessEvent(turn, &params);
    }

    inline int SteerMonsters(const std::vector<AFortPawn*>& players)
    {
        static auto kind = FindObject<UClass>(L"/Script/FortniteGame.FortAIPawn");
        static auto walk = FindObject<UFunction>(L"/Script/Engine.Pawn.AddMovementInput");
        static auto aim = FindObject<UFunction>(L"/Script/FortniteGame.FortAIController.SetGoalActor");
        if (!kind || !walk) return 0;
        const bool attacking = GetTickCount64() >= nextAttack;
        if (attacking) nextAttack = GetTickCount64() + 400;
        auto monsters = UGameplayStatics::GetAllActorsOfClass(GetWorld(), kind);
        int alive = 0;
        for (int i = 0; i < monsters.Num(); ++i)
        {
            auto monster = static_cast<AFortPawn*>(monsters.at(i));
            if (!monster || monster->IsActorBeingDestroyed() || monster->GetHealth() <= 0) continue;
            ++alive;
            AFortPawn* target = nullptr;
            float nearest = monsterSight;
            for (auto player : players)
            {
                const float distance = monster->GetDistanceTo(player);
                if (distance < nearest) { nearest = distance; target = player; }
            }
            if (!target) continue;
            Face(monster, target);
            if (attacking && aim && monster->GetController())
            {
                UObject* goal = target;
                monster->GetController()->ProcessEvent(aim, &goal);
            }
            if (nearest <= monsterReach)
            {
                if (attacking && target->GetHealth() > 0) Attack(monster, target);
                continue;
            }
            auto direction = target->GetActorLocation() - monster->GetActorLocation();
            direction.Z = 0;
            const float length = std::sqrt(direction.SizeSquared());
            if (length < 1.f) continue;
            struct { FVector direction; float scale; bool force; } params{ direction * (1.f / length), 1.f, true };
            monster->ProcessEvent(walk, &params);
        }
        monsters.Free();
        return alive;
    }

    // Epic's countdown moved the clock so the Ice King arrived at 10:30 pm. Without it, jump there when the sequence starts.
    inline void MakeNight()
    {
        static auto set = FindObject<UFunction>(L"/Script/FortniteGame.FortKismetLibrary.SetTimeOfDay");
        static auto library = FindObject<UObject>(L"/Script/FortniteGame.Default__FortKismetLibrary");
        constexpr float night = 22.5f;
        if (set && library)
        {
            struct { UObject* context; float time; } params{ GetWorld(), night };
            library->ProcessEvent(set, &params);
        }
        auto state = GetWorld()->GetGameState();
        const int slot = state ? state->GetOffset("FortTimeOfDayManager", false) : -1;
        auto manager = slot < 0 ? nullptr : state->Get<AActor*>(slot);
        const int shared = manager ? manager->GetOffset("TimeOfDayReplicated", false) : -1;
        if (shared >= 0)
        {
            manager->Get<float>(shared) = night;
            manager->ForceNetUpdate();
        }
        LOG_INFO(LogDev, "LiveNite: Ice Storm night, clock {} shared {}", set && library, shared >= 0);
    }

    // The sequence reports 1 while it plays. The monsters arrive once it has stopped.
    inline bool IceStormFinished()
    {
        static ULONGLONG next = 0;
        static auto kind = FindObject<UClass>("/Game/Athena/Prototype/Blueprints/Slab/Replicated_LevelSequence.Replicated_LevelSequence_C");
        if (GetTickCount64() < next) return false;
        next = GetTickCount64() + 1000;
        auto actor = FindObject<AActor>("/Game/Athena/Maps/Test/S7/MooneySequenceMap.MooneySequenceMap.PersistentLevel.MooneySequence");
        const int slot = actor ? actor->GetOffset("SequencePlayer", false) : -1;
        auto player = slot < 0 ? nullptr : actor->Get<UObject*>(slot);
        const int status = player ? player->GetOffset("Status", false) : -1;
        if (status < 0) return false;
        const bool playing = player->Get<uint8_t>(status) == 1;
        if (playing && !stormPlayed) MakeNight();
        if (playing) stormPlayed = true;
        return stormPlayed && !playing;
    }

    inline void TickMonsters(UNetDriver* driver)
    {
        if (!Globals::bGoingToPlayEvent) return;
        if (monsterWorld != GetWorld()) { ResetMonsters(); monsterWorld = GetWorld(); }
        if (!monstersActive)
        {
            if (!IceStormFinished()) return;
            monstersActive = true;
            nextWave = GetTickCount64() + 8000;
            LOG_INFO(LogDev, "LiveNite: the Ice Storm is over, sending monsters");
        }
        auto players = PlayersToHunt(driver);
        if (players.empty()) return;
        const int alive = SteerMonsters(players);
        const auto now = GetTickCount64();
        if (now >= nextWave)
        {
            SpawnShards(players);
            nextWave = now + (iceShards.empty() ? 5000 : 90000);
            nextMonster = now + 3000;
        }
        if (now < nextMonster || alive >= monsterLimit) return;
        nextMonster = now + 1200;
        for (auto& shard : iceShards)
            if (shard.left > 0 && ShardStands(shard)) { SpawnMonster(shard); std::rotate(iceShards.begin(), iceShards.begin() + 1, iceShards.end()); break; }
    }
}
