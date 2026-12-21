#pragma once
#include "LiveNiteChannel.h"
#include "BuildingContainer.h"
#include "FortPickup.h"
#include "GameplayStatics.h"
#include "reboot.h"
#include <vector>

// Chapter 2 added a setting in the middle of the game's toss function. Reboot's fixed list of settings then
// lands one place off, and the last one, where the item came from, is whatever was left in memory.
namespace LiveNite
{
    // False on versions without the extra setting, where the fixed list is right.
    inline bool TossByName(AFortPickup* pickup, UFunction* toss, FVector where, AFortPawn* owner, int most, bool fly, uint8 type, uint8 source)
    {
        static const auto at = [](const char* name) { return FindOffsetStruct("/Script/FortniteGame.FortPickup.TossPickup", name, false); };
        static const int combine = at("bShouldCombinePickupsWhenTossCompletes");
        if (combine <= 0) return false;
        static const int places[]{ at("FinalLocation"), at("ItemOwner"), at("OverrideMaxStackCount"), at("bToss"), at("InPickupSourceTypeFlags"), at("InPickupSpawnSource") };
        static const bool known = [] { for (int place : places) if (place < 0 || place > 100) return false; return true; }();
        if (!known || !toss) return false;
        alignas(16) unsigned char params[128]{};
        *reinterpret_cast<FVector*>(params + places[0]) = where;
        *reinterpret_cast<AFortPawn**>(params + places[1]) = owner;
        *reinterpret_cast<int*>(params + places[2]) = most;
        params[places[3]] = fly;
        params[places[4]] = type;
        params[places[5]] = source;
        pickup->ProcessEvent(toss, params);
        return true;
    }

    // Notes what becomes of items dropped or found in chests during a match, so a report of missing loot can be traced.
    struct Tossed { AFortPickup* pickup; std::string name; FVector from; ULONGLONG at; int looks; };
    inline std::vector<Tossed> tossed;

    inline void NoteToss(AFortPickup* pickup, FVector from)
    {
        if (!config || config->players <= 0 || tossed.size() >= 24) return;
        auto item = pickup->GetPrimaryPickupItemEntry()->GetItemDefinition();
        tossed.push_back({ pickup, item ? item->GetName() : "nothing", from, GetTickCount64(), 0 });
    }
    inline float LootNumber(UObject* object, const char* name)
    {
        const int offset = object->GetOffset(name, false);
        return offset < 0 ? -1.f : object->Get<float>(offset);
    }
    inline void TickLoot()
    {
        if (tossed.empty()) return;
        static ULONGLONG next = 0;
        const auto now = GetTickCount64();
        if (now < next) return;
        next = now + 200;
        const auto due = [&](const Tossed& item) { return now - item.at >= (item.looks ? 3000u : 300u); };
        if (std::none_of(tossed.begin(), tossed.end(), due)) return;
        auto all = UGameplayStatics::GetAllActorsOfClass(GetWorld(), AFortPickup::StaticClass());
        for (auto& item : tossed)
        {
            if (!due(item)) continue;
            bool there = false;
            for (int i = 0; i < all.Num() && !there; ++i) there = all.at(i) == item.pickup;
            const auto age = now - item.at;
            if (!there)
            {
                LOG_INFO(LogDev, "LiveNite loot: {} is gone after {} ms", item.name, age);
                item.looks = 2;
                continue;
            }
            const auto where = item.pickup->GetActorLocation();
            LOG_INFO(LogDev, "LiveNite loot: {} after {} ms, from {:.0f} {:.0f} {:.0f} now {:.0f} {:.0f} {:.0f}, toss {} dormancy {} replicates {} despawn {} storm {}",
                item.name, age, item.from.X, item.from.Y, item.from.Z, where.X, where.Y, where.Z,
                static_cast<int>(item.pickup->GetPickupLocationData()->GetTossState()), static_cast<int>(item.pickup->GetNetDormancy()),
                item.pickup->DoesReplicate(), LootNumber(item.pickup, "DespawnTime"), LootNumber(item.pickup, "StormDespawnTime"));
            ++item.looks;
        }
        all.Free();
        std::erase_if(tossed, [](const Tossed& item) { return item.looks >= 2; });
    }

    // From 10.10, Epic's servers opened a chest or ammo box that was destroyed before anyone searched it, and from
    // 10.20 also one that fell because what it stood on was destroyed. The game's files are the same before and
    // after (that code ran only on Epic's servers), so LiveNite's server does it for any way a container breaks.
    // Earlier versions lose the loot, as they did then.
    constexpr int ContainersOpenWhenBroken = 1010;
    struct Container { ABuildingContainer* container; int index; };
    inline std::vector<Container> containers;
    inline ULONGLONG containersListed = 0;
    inline int brokenOpened = 0;
    inline void ResetContainers() { containers.clear(); containersListed = 0; brokenOpened = 0; }
    inline bool IsChestOrAmmo(UObject* object)
    {
        const auto name = object->ClassPrivate->GetName();
        return name.find("Tiered_Chest") != std::string::npos || name.find("Tiered_Ammo") != std::string::npos;
    }
    inline void OpenBrokenContainers()
    {
        if (!config || config->version < ContainersOpenWhenBroken) return;
        static ULONGLONG next = 0;
        const auto now = GetTickCount64();
        if (now < next) return;
        next = now + 200;
        // New containers appear during a match (the event's, or a level loaded late), so the list is refreshed.
        if (now - containersListed > 10000)
        {
            containersListed = now;
            containers.clear();
            auto all = UGameplayStatics::GetAllActorsOfClass(GetWorld(), ABuildingContainer::StaticClass());
            for (int i = 0; i < all.Num(); ++i)
            {
                auto container = static_cast<ABuildingContainer*>(all.at(i));
                if (container && IsChestOrAmmo(container) && !container->IsAlreadySearched())
                    containers.push_back({ container, container->InternalIndex });
            }
            all.Free();
        }
        std::erase_if(containers, [](const Container& item)
        {
            // Gone from the game's list of objects: forget it without reading it.
            if (GetObjectByIndex(item.index) != item.container) return true;
            if (item.container->IsAlreadySearched()) return true;
            if (!item.container->IsDestroyed()) return false;
            item.container->SpawnLoot(nullptr);
            item.container->SetAlreadySearched(true, false);
            if (++brokenOpened <= 5)
                LOG_INFO(LogDev, "LiveNite: a broken {} dropped its loot", item.container->ClassPrivate->GetName());
            return true;
        });
    }
}