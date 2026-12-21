#pragma once
#include "LiveNiteChannel.h"
#include "reboot.h"
#include "LiveNiteHits.h"
#include "Actor.h"
#include "GameplayStatics.h"
#include "KismetStringLibrary.h"
#include <array>

// 8.51: the vote in the vault. Epic's main server added up the hits from every match and told them all which
// item had won. Nothing does that for a private match, so this server counts its own players' hits and
// announces the winner. The event's own blueprints do the rest: the other pillars sink, everyone is sent back
// up over the island 15 seconds later, and the volcano erupts 35 seconds after the vote.
namespace LiveNite
{
    // The health each pillar has in the event's level.
    constexpr float PillarHealth = 1000.f;
    // How much of a hit counts, shared between the players so that a full match does not end the vote at once.
    constexpr float HitShare = .5f;
    // Everyone still on the island is brought to the vault a minute in. The vote stays open until they are there.
    constexpr ULONGLONG VoteOpensFor = 75000;

    inline UObject* vaultScript = nullptr;
    inline AActor* vault = nullptr;
    inline ULONGLONG vaultSince = 0, vaultDecided = 0;
    inline std::array<float, 6> pillars{};
    inline bool anyHit = false;
    inline int firstBroken = -1;

    inline void ResetVault()
    {
        onBuildingHit = nullptr;
        vaultScript = nullptr;
        vault = nullptr;
        vaultSince = vaultDecided = 0;
        anyHit = false;
        firstBroken = -1;
    }
    inline TArray<AActor*>* Pillars()
    {
        static const int offset = vault->GetOffset("DirtShellProps", false);
        return offset < 0 ? nullptr : &vault->Get<TArray<AActor*>>(offset);
    }
    template <typename T> inline bool Call(UObject* object, const char* name, T value)
    {
        auto function = object->FindFunction(name);
        // Room for anything the function adds after the value it is given.
        alignas(16) unsigned char params[64]{};
        *reinterpret_cast<T*>(params) = value;
        if (function) object->ProcessEvent(function, params);
        else LOG_INFO(LogDev, "LiveNite: {} has no {}", object->GetName(), name);
        return function != nullptr;
    }
    inline bool Flag(UObject* object, const char* name)
    {
        const int offset = object->GetOffset(name, false);
        return offset >= 0 && object->Get<bool>(offset);
    }
    // What the game calls each item. The name also decides what chests may hold after the event.
    inline const wchar_t* ItemOn(AActor* pillar)
    {
        static constexpr std::pair<const char*, const wchar_t*> items[]{
            { "Drumgun", L"GW.DrumGun" }, { "Tac", L"GW.Tac" }, { "Sword", L"GW.Sword" },
            { "Grappler", L"GW.Grappler" }, { "Bouncer", L"GW.Bouncer" }, { "Plane", L"Plane" } };
        const auto name = pillar->GetName();
        for (const auto& item : items) if (name.find(item.first) != std::string::npos) return item.second;
        return nullptr;
    }

    inline void Announce(int winner)
    {
        auto list = Pillars();
        const auto item = winner >= 0 && winner < list->Num() && list->at(winner) ? ItemOn(list->at(winner)) : nullptr;
        if (!item) { LOG_INFO(LogDev, "LiveNite: no item for pillar {}", winner); return; }
        vaultDecided = GetTickCount64();
        const auto name = UKismetStringLibrary::Conv_StringToName(item);
        LOG_INFO(LogDev, "LiveNite: the vault vote is over, pillar {} {} won after {} s", winner, list->at(winner)->GetName(), (vaultDecided - vaultSince) / 1000);
        Call(vaultScript, "SetUnvaultItemName", name);
        Call(vaultScript, "SetLootWeights", 0);
        Call(vault, "ForceVote", static_cast<uint8_t>(winner));
        // This also stops the game's own timer for a vote nobody finishes.
        Call(vault, "WinnerCalledParent", 0);
        // The game only goes on by itself when it belongs to Epic's network. If it did, do nothing twice.
        if (Flag(vaultScript, "LoadOutroLevel")) { LOG_INFO(LogDev, "LiveNite: the vault went on by itself"); return; }
        static auto protect = FindObject<UFunction>(L"/Script/FortniteGame.FortKismetLibrary.SetCanBeDamaged");
        static auto library = FindObject<UObject>(L"/Script/FortniteGame.Default__FortKismetLibrary");
        Call(vault, "EventVoteConcluded", 0);
        for (int i = 0; i < list->Num(); ++i)
        {
            auto pillar = list->at(i);
            if (!pillar) continue;
            Call(pillar, "IsWinner", i == winner);
            struct { AActor* actor; bool damaged; } params{ pillar, false };
            if (protect && library) library->ProcessEvent(protect, &params);
        }
        Call(vaultScript, "PillarsConcluded", name);
        LOG_INFO(LogDev, "LiveNite: ending started {}", Flag(vaultScript, "LoadOutroLevel"));
    }

    // Called for every hit on a building, before the game handles it.
    inline void OnVaultHit(AActor* pillar, float damage)
    {
        if (!vault || vaultDecided || damage <= 0) return;
        const int players = config ? static_cast<int>(config->players) : 1;
        auto list = Pillars();
        for (int i = 0; list && i < list->Num() && i < static_cast<int>(pillars.size()); ++i)
        {
            if (list->at(i) != pillar) continue;
            if (!anyHit) LOG_INFO(LogDev, "LiveNite: first vote, {} hit for {} with {} players", pillar->GetName(), damage, players);
            anyHit = true;
            pillars[i] = max(pillars[i] - damage * HitShare / max(1, players), 0.f);
            if (pillars[i] <= 0 && firstBroken < 0) firstBroken = i;
            // The pillar shows its votes by how far it has filled up.
            Call(pillar, "SetBigHealth", static_cast<__int64>(max(pillars[i], 1.f)));
            pillar->ForceNetUpdate();
            // A vote still going on starts the game's own time limit again.
            Call(vault, "StartAutoCompleteTimer", 0);
            return;
        }
    }

    inline void OpenVault(UObject* script)
    {
        ResetVault();
        vaultScript = script;
        vaultSince = GetTickCount64();
        onBuildingHit = OnVaultHit;
    }

    inline void TickVault()
    {
        if (!vaultSince) return;
        static ULONGLONG next = 0;
        const auto now = GetTickCount64();
        if (now < next) return;
        next = now + 250;
        if (GetEventScripting() != vaultScript) { ResetVault(); return; }
        if (!vault)
        {
            auto type = FindObject<UClass>("/Game/Athena/Prototype/Blueprints/Dopey/BP_DirtShell_Pillars.BP_DirtShell_Pillars_C");
            if (!type) return;
            auto found = UGameplayStatics::GetAllActorsOfClass(GetWorld(), type);
            if (found.Num() < 1 || !found.at(0)) return;
            vault = found.at(0);
            auto list = Pillars();
            if (!list || list->Num() < 1) { LOG_INFO(LogDev, "LiveNite: the vault has no pillars"); ResetVault(); return; }
            pillars.fill(PillarHealth);
            for (int i = 0; i < list->Num(); ++i)
                if (list->at(i)) Call(list->at(i), "SetBigHealth", static_cast<__int64>(PillarHealth));
            LOG_INFO(LogDev, "LiveNite: the vault is ready, {} pillars", list->Num());
        }
        if (vaultDecided)
        {
            static ULONGLONG reported = 0;
            if (reported == vaultDecided || now - vaultDecided < 20000) return;
            reported = vaultDecided;
            const int sequence = vaultScript->GetOffset("SnowOutroSequence", false);
            LOG_INFO(LogDev, "LiveNite: 20 s after the vote, eruption loaded {}", sequence >= 0 && vaultScript->Get<UObject*>(sequence) != nullptr);
            return;
        }
        if (firstBroken >= 0) { if (now - vaultSince >= VoteOpensFor) Announce(firstBroken); return; }
        // The game's time limit ran out and it has chosen a pillar. It goes wrong when nobody has voted, so
        // take the pillar with the most votes here, or the Drum Gun as in the real event.
        static const int winner = vault->GetOffset("VoteWinner", false);
        if (winner < 0 || vault->Get<uint8_t>(winner) == 255) return;
        auto list = Pillars();
        int leader = 0;
        for (int i = 0; i < list->Num() && i < static_cast<int>(pillars.size()); ++i)
        {
            if (!list->at(i)) continue;
            if (anyHit ? pillars[i] < pillars[leader] : list->at(i)->GetName().find("Drumgun") != std::string::npos) leader = i;
        }
        Announce(leader);
    }
}