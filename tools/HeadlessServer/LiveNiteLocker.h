#pragma once
#include <fstream>
#include <sstream>
#include <algorithm>
#include <unordered_map>
#include <random>
#include <vector>
#include <cctype>

namespace LiveNite {
inline bool LockerItem(const std::string& id, const char* prefix) {
    return id.size() <= 96 && id.starts_with(prefix) &&
        id.find_first_not_of("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_") == std::string::npos;
}
struct Locker {
    std::string skin, back, pick, glide, party, trail;
};
inline bool ReadLocker(std::istream& file, const std::string& player, Locker& gear) {
    std::string line;
    gear={};
    for(int i=0; i<100 && std::getline(file,line); ++i) {
        std::istringstream row(line);
        std::string name,a,b,c,d,group,trail;
        if(!(row>>name>>a>>b) || _stricmp(name.c_str(),player.c_str())) continue;
        row>>c>>d>>group>>trail;
        if(LockerItem(a,"CID_")) gear.skin=a;
        if(LockerItem(b,"BID_")) gear.back=b;
        if(c.size()>=5 && LockerItem(c,"")) gear.pick=c;
        if(d.size()>=5 && LockerItem(d,"")) gear.glide=d;
        if(group.size()<=16 && LockerItem(group,"")) gear.party=group;
        if(LockerItem(trail,"Trails_")) gear.trail=trail;
        return true;
    }
    return false;
}
inline bool ReadLocker(std::istream& f,const std::string& name,std::string& skin,std::string& back) {
    Locker g; ReadLocker(f,name,g); skin=g.skin;back=g.back;
    return !skin.empty() || !back.empty();
}
#ifndef LIVENITE_TEST_LOCKER
inline UObject* LockerAsset(const std::string& folder, const std::string& id) {
    if (id.empty()) return nullptr;
    const auto path = "/Game/Athena/Items/Cosmetics/" + folder + "/" + id + "." + id;
    const std::wstring wide(path.begin(), path.end());
    return LoadObject<UFortItemDefinition>(wide.c_str());
}
// Random: one of the player's own items that this version of the game has, kept for the session.
// The backend lists what the player owns, which includes items from later seasons.
inline std::unordered_map<std::string, std::string> randomPicks;
inline bool IsRandom(const std::string& id) { return id.size() > 7 && id.ends_with("_Random"); }
inline std::string PickRandom(const std::string& player, const std::string& folder) {
    auto key = player + "/" + folder;
    std::transform(key.begin(), key.end(), key.begin(), [](unsigned char c) { return (char)std::tolower(c); });
    if (auto found = randomPicks.find(key); found != randomPicks.end()) return found->second;
    std::vector<std::string> ids;
    wchar_t path[1024]{};
    auto count = GetEnvironmentVariableW(L"LIVENITE_LOCKERS", path, 1000);
    if (count && count < 1000) {
        std::ifstream file(std::wstring(path) + L".owned");
        std::string line;
        while (std::getline(file, line)) {
            std::istringstream row(line);
            std::string kind, id;
            if (!(row >> kind) || kind != folder) continue;
            while (row >> id && ids.size() < 5000) if (LockerItem(id, "")) ids.push_back(id);
            break;
        }
    }
    if (ids.empty()) return "";  // the backend has not listed them yet
    std::mt19937 random{ (unsigned)GetTickCount64() ^ (unsigned)std::hash<std::string>{}(key) };
    std::shuffle(ids.begin(), ids.end(), random);
    std::string chosen;
    int tries = 0;
    for (const auto& id : ids) {
        if (++tries > 150) break;
        auto item = LockerAsset(folder, id);
        if (!item) continue;
        if (folder == "Pickaxes") {
            int def = item->GetOffset("WeaponDefinition", false);
            if (def < 0 || !item->Get<UObject*>(def)) continue;
        }
        chosen = id;
        break;
    }
    LOG_INFO(LogDev, "LiveNite locker: random {} is {} after {} tries", folder, chosen.empty() ? "the default" : chosen, tries);
    return randomPicks[key] = chosen;
}
inline Locker Equipped(const std::string& name) {
    wchar_t path[1024]{};
    auto count=GetEnvironmentVariableW(L"LIVENITE_LOCKERS",path,1024);
    Locker gear;
    if(count && count<1024) { std::ifstream file(path); ReadLocker(file,name,gear); }
    auto pick = [&](std::string& id, const char* folder) { if (IsRandom(id)) id = PickRandom(name, folder); };
    pick(gear.skin, "Characters");
    pick(gear.back, "Backpacks");
    pick(gear.pick, "Pickaxes");
    pick(gear.glide, "Gliders");
    pick(gear.trail, "Contrails");
    return gear;
}
#ifndef LIVENITE_FIXTURE
inline void SetItem(FFortAthenaLoadout* loadout, const char* field, UObject* item) {
    if(!loadout || !item || !FFortAthenaLoadout::GetStruct()) return;
    const auto offset=FindOffsetStruct("/Script/FortniteGame.FortAthenaLoadout",field,false);
    if(offset<0 || offset+int(sizeof(UObject*))>FFortAthenaLoadout::GetStructSize()) return;
    *reinterpret_cast<UObject**>(reinterpret_cast<unsigned char*>(loadout)+offset)=item;
}
inline void PrepareTools(AFortPlayerController* controller, AFortPlayerState* state, AFortPlayerPawn* pawn=nullptr) {
    if(!controller || !state) return;
    const auto gear=Equipped(state->GetPlayerName().ToString());
    auto character=LockerAsset("Characters",gear.skin);
    auto backpack=LockerAsset("Backpacks",gear.back);
    auto pick=LockerAsset("Pickaxes",gear.pick);
    auto glide=LockerAsset("Gliders",gear.glide);
    auto trail=LockerAsset("Contrails",gear.trail);
    if(pick) {
        int def=pick->GetOffset("WeaponDefinition",false);
        if(def<0 || !pick->Get<UObject*>(def)) pick=nullptr;
    }
    auto apply=[&](FFortAthenaLoadout* loadout) {
        SetItem(loadout,"Character",character);
        SetItem(loadout,"Backpack",backpack);
        SetItem(loadout,"Pickaxe",pick);
        SetItem(loadout,"Glider",glide);
        SetItem(loadout,"SkyDiveContrail",trail);
    };
    auto pc=controller->GetCosmeticLoadout();
    auto body=pawn ? pawn->GetCosmeticLoadout() : nullptr;
    apply(pc);
    apply(body);
    if(pc) controller->ForceNetUpdate();
    if(body) pawn->ForceNetUpdate();
    LOG_INFO(LogDev,"LiveNite locker: selected {} character {} backpack {} pickaxe {} glider {} contrail {} controller {} pawn {}",
        !gear.skin.empty(),character!=nullptr,backpack!=nullptr,pick!=nullptr,glide!=nullptr,trail!=nullptr,pc!=nullptr,body!=nullptr);
}
#endif
struct Outfit { UObject* parts[3]{}; int restored=0; ULONGLONG at=0; };
inline std::unordered_map<AFortPlayerState*, Outfit> outfits;
// Older builds keep the parts in CharacterParts, later ones in CharacterData.
inline UObject** OutfitParts(AFortPlayerState* state) {
    static const int offset=[state] {
        int owner=state->GetOffset("CharacterParts",false);
        int parts=owner<0 ? -1 : FindOffsetStruct("/Script/FortniteGame.CustomCharacterParts","Parts",false);
        if(owner<0 || parts<0) {
            owner=state->GetOffset("CharacterData",false);
            parts=owner<0 ? -1 : FindOffsetStruct("/Script/FortniteGame.CustomCharacterData","Parts",false);
        }
        return owner<0 || parts<0 ? -1 : owner+parts;
    }();
    return offset<0 ? nullptr : reinterpret_cast<UObject**>(reinterpret_cast<unsigned char*>(state)+offset);
}
inline void RememberOutfit(AFortPlayerState* state, UObject* const* chosen) {
    auto& outfit=outfits[state];
    for(int slot=0;slot<3;++slot) outfit.parts[slot]=chosen[slot];
}
inline bool ApplyLocker(AFortPlayerPawn* pawn, AFortPlayerState* state, bool restoring=false) {
    if(!state) return false;
    auto gear=Equipped(state->GetPlayerName().ToString());
    auto& skin=gear.skin;
    auto& back=gear.back;
    if(skin.empty() && back.empty()) return false;
    // Resolve all specializations before publishing one complete outfit. A hat
    // or an accessory must never replace the body from an earlier specialization.
    auto location = state->GetOffset("CharacterParts", false);
    auto offset = FindOffsetStruct("/Script/FortniteGame.CustomCharacterParts", "Parts", false);
    auto notify = FindObject<UFunction>(L"/Script/FortniteGame.FortPlayerState.OnRep_CharacterParts");

    UObject* chosen[6]{};
    int skipped = 0;
    auto add = [&](UObject* part, bool accessory) {
        if (!part) return;
        int type = part->GetOffset("CharacterPartType", false);
        if (type < 0) type = part->GetOffset("PartType", false);
        const int slot = type >= 0 ? part->Get<uint8_t>(type) : (accessory ? 3 : -1);
        if (slot < 0 || slot >= 6 || (accessory && slot != 3)) { ++skipped; return; }
        chosen[slot] = part;
    };
    auto resolve = [](TSoftObjectPtr<UObject>& soft, UClass* cls) -> UObject* {
        if (!cls || !soft.IsValid()) return nullptr;
        const auto path = soft.SoftObjectPtr.ObjectID.AssetPathName.ToString();
        const std::wstring asset(path.begin(), path.end());
        return LoadObject<UObject>(asset.c_str(), cls);
    };
    if (auto cid = LockerAsset("Characters", skin)) {
        auto off = cid->GetOffset("HeroDefinition", false);
        auto hero = off < 0 ? nullptr : cid->Get<UObject*>(off);
        auto specs = hero ? hero->GetOffset("Specializations", false) : -1;
        if (specs >= 0) {
            auto specClass = FindObject<UClass>(L"/Script/FortniteGame.FortHeroSpecialization");
            auto partClass = FindObject<UClass>(L"/Script/FortniteGame.CustomCharacterPart");
            auto& entries = hero->Get<TArray<TSoftObjectPtr<UObject>>>(specs);
            for (int i = 0; i < entries.Num(); ++i) {
                auto spec = resolve(entries.at(i, GetSoftObjectSize()), specClass);
                int index = spec ? spec->GetOffset("CharacterParts", false) : -1;
                if (index < 0) continue;
                auto& pieces = spec->Get<TArray<TSoftObjectPtr<UObject>>>(index);
                for (int j = 0; j < pieces.Num(); ++j)
                    add(resolve(pieces.at(j, GetSoftObjectSize()), partClass), false);
            }
        }
    }
    if (auto bid = LockerAsset("Backpacks", back)) {
        auto off = bid->GetOffset("CharacterParts", false);
        if (off >= 0) {
            auto& pieces = bid->Get<TArray<UObject*>>(off);
            for (int i = 0; i < pieces.Num(); ++i) add(pieces.at(i), true);
        }
    }
    // The game may have put its own item on the back, such as a jetpack.
    if(restoring) if(auto worn=OutfitParts(state); worn && worn[3] && worn[3]->GetName()!="NoBackpack") chosen[3]=worn[3];
    // Never combine a partial specialization with the default body.
    const bool complete=chosen[0] && chosen[1];
    if(!complete && (!pawn || !skin.empty())) {
        LOG_INFO(LogDev,"LiveNite locker: incomplete outfit head {} body {} skipped {}",chosen[0]!=nullptr,chosen[1]!=nullptr,skipped);
        return false;
    }
    // Prefer the game's own replication path when present. Submit the resolved
    // parts together so later specializations cannot replace the entire outfit.
    if(complete && FindObject<UFunction>(L"/Script/FortniteGame.FortKismetLibrary.ApplyCharacterCosmetics")) {
        TArray<UObject*> pieces{};
        for(auto part : chosen) if(part) pieces.Add(part);
        bool applied=false;
        UFortKismetLibrary::ApplyCharacterCosmetics(GetWorld(),pieces,state,&applied);
        pieces.Free();
        if(applied) {
            // Some versions report success but leave the default outfit in place.
            auto worn=OutfitParts(state);
            if(worn && !std::equal(chosen,chosen+3,worn)) {
                for(int slot=0;slot<4;++slot) if(slot<3 || chosen[slot]) worn[slot]=chosen[slot];
                auto changed=FindObject<UFunction>(L"/Script/FortniteGame.FortPlayerState.OnRep_CharacterData");
                if(!changed) changed=notify;
                if(changed) state->ProcessEvent(changed);
            }
            state->ForceNetUpdate();
            if(pawn) pawn->ForceNetUpdate();
            RememberOutfit(state,chosen);
            LOG_INFO(LogDev,"LiveNite locker: applied complete outfit via game");
            return true;
        }
    }
    if (location < 0 || offset < 0 || !notify) {
        LOG_INFO(LogDev, "LiveNite locker: player outfit slots unavailable");
        return false;
    }
    auto parts = reinterpret_cast<UObject**>(reinterpret_cast<unsigned char*>(state) + location + offset);
    bool changed = false;
    for (int slot = 0; slot < 6; ++slot) {
        if ((!complete && slot!=3) || chosen[slot] == parts[slot]) continue;
        parts[slot] = chosen[slot];
        changed = true;
    }
    if (changed) state->ProcessEvent(notify);
    if(pawn && complete) {
        auto update=FindObject<UFunction>(L"/Script/FortniteGame.FortKismetLibrary.UpdatePlayerCustomCharacterPartsVisualization");
        if(update) UFortKismetLibrary::StaticClass()->ProcessEvent(update,&state);
    }
    state->ForceNetUpdate();
    if(pawn) pawn->ForceNetUpdate();
    if(complete) RememberOutfit(state,chosen);
    LOG_INFO(LogDev, "LiveNite locker: head {} body {} hat {} back {} skipped {}",
        chosen[0] != nullptr, chosen[1] != nullptr, chosen[2] != nullptr, chosen[3] != nullptr, skipped);
    return complete;
}
// Giving a player an event item, such as the one used inside Butterfly, makes the
// game rebuild them from an empty profile, which is the default skin.
inline void KeepOutfit(AFortPlayerPawn* pawn, AFortPlayerState* state) {
    auto found=outfits.find(state);
    auto worn=pawn && found!=outfits.end() ? OutfitParts(state) : nullptr;
    if(!worn) return;
    auto& outfit=found->second;
    if(std::equal(outfit.parts,outfit.parts+3,worn)) return;
    const auto now=GetTickCount64();
    // Stop if the game keeps replacing it, rather than swapping back and forth.
    if(now-outfit.at>10000) outfit.restored=0;
    if(outfit.restored>=5) return;
    ++outfit.restored;
    outfit.at=now;
    LOG_INFO(LogDev,"LiveNite locker: the game replaced an outfit, restoring it");
    ApplyLocker(pawn,state,true);
}
#endif
}