#pragma once
#include "LiveNiteButterfly.h"
#include "LiveNiteVault.h"
#include <cmath>

// 8.51: the volcano's boulders hit Retail Row, Polar Peak and Tilted Towers one after the other. The game has a
// ruined copy of each and asks for it itself, but a place can only load together with the rest of the map. So
// the ruins load at the start and wait, not solid and unknown to players, like the new lake in 6.21.
namespace LiveNite
{
    struct Town
    {
        const char* name;
        const char* before;       // the map piece of the town, and the level it streams in
        const char* beforeLevel;
        const char* after;
        const char* afterLevel;
        ULONGLONG hit;            // how far into the eruption the boulder lands, from the event's sequence
        float x, y, reach;        // where old ground loot is cleared. No reach leaves it alone.

        std::vector<ULevelStreaming*> ruins, shared;
        std::vector<std::string> oldLevels;
        std::unordered_set<AActor*> waiting, shown;
        ULONGLONG since, loaded, swapped, askedAt;
        int tries;
        bool ready, done;
    };
    inline Town towns[]{
        { "Retail Row", "LF_Athena_StreamingTest23", "Athena_POI_StripMall_002_", "LF_Athena_StreamingTest20_GE", "Athena_POI_StripMall_004_", 14930, 25088.f, 43008.f, 6400.f },
        { "Polar Peak", "IcebergFoundation", "Athena_POI_IceBergBottom_", "IcebergFoundation_GE", "Athena_POI_IceBergBottom2_", 32150, 0.f, 0.f, 0.f },
        { "Tilted Towers", "LF_Athena_POI_50x53", "Athena_POI_City_001_", "LF_Athena_POI_50x51_GE", "Athena_POI_City_001_b_", 53940, 33280.f, -59904.f, 12800.f } };
    inline ULONGLONG eruption = 0;

    inline bool RuinsMatch() { return config && config->version == 851 && Globals::bGoingToPlayEvent; }
    inline void ResetRuins()
    {
        eruption = 0;
        for (auto& town : towns)
        {
            town.ruins.clear();
            town.shared.clear();
            town.oldLevels.clear();
            town.waiting.clear();
            town.shown.clear();
            town.since = town.loaded = town.swapped = town.askedAt = 0;
            town.tries = 0;
            town.ready = town.done = false;
        }
        if (config && config->version == 851) { waitingLevels.clear(); usedSpots.clear(); }
    }
    inline std::vector<AActor*> PiecesBefore(const Town& town)
    {
        auto pieces = PiecesInside(town.beforeLevel);
        // Tilted's ruined level has the old name with a letter after it.
        std::erase_if(pieces, [&](AActor* piece) { return piece->GetPathName().find(town.afterLevel) != std::string::npos; });
        return pieces;
    }
    inline std::unordered_set<const void*> RuinLevels(const Town& town)
    {
        std::unordered_set<const void*> levels;
        for (auto stream : town.ruins) if (auto level = LevelOf(stream)) levels.insert(level);
        return levels;
    }
    inline void SwitchOff(AActor* piece)
    {
        constexpr uint8_t startsHidden = 3;
        static const int type = piece->GetOffset("DynamicFoundationType", false);
        if (type >= 0) piece->Get<uint8_t>(type) = startsHidden;
        SetPieceFlag(piece, "bFoundationEnabled", false);
        SetPieceFlag(piece, "bServerStreamedInLevel", false);
        piece->FlushNetDormancy();
        piece->ForceNetUpdate();
    }

    inline void HideRuins(Town& town, ULONGLONG now)
    {
        auto piece = LakePiece(town.after);
        if (!piece) return;
        if (!town.since) { town.since = now; DescribePiece("match start", LakePiece(town.before)); }
        auto stream = StreamOf(piece);
        if (!IsShown(stream))
        {
            if (now - town.since < (town.tries + 1) * 6000ULL) return;
            if (town.tries++ == 3)
            {
                town.ready = true;
                DescribePiece("ruins did not load", piece);
                // Nothing to see yet, so players must not be told it is there.
                SwitchOff(piece);
                return;
            }
            if (stream) SetStream(stream, true, true);
            else ShowFoundation(piece, true);
            DescribePiece("asked for the ruins again", piece);
            return;
        }
        if (!town.loaded) town.loaded = now;
        const auto pieces = PiecesInside(town.afterLevel);
        size_t loaded = 0;
        for (auto inner : pieces)
        {
            if (town.shown.insert(inner).second) ShowFoundation(inner, true);
            if (IsShown(StreamOf(inner))) ++loaded;
        }
        if (loaded < pieces.size() && now - town.loaded < 10000) return;

        town.ready = true;
        // A building that is the same before and after has one level for both. It is left alone.
        std::unordered_set<std::string> names, same;
        const auto old = PiecesBefore(town);
        for (auto inner : old) names.insert(LevelName(inner));
        for (auto inner : pieces)
        {
            const auto name = LevelName(inner);
            const bool shared = !name.empty() && names.contains(name);
            if (shared) same.insert(name);
            if (auto level = StreamOf(inner)) (shared ? town.shared : town.ruins).push_back(level);
            else DescribePiece("inside the ruins", inner);
        }
        town.ruins.push_back(stream);
        if (auto level = LevelOf(LakePiece(town.before))) town.oldLevels.push_back(level->GetPathName());
        for (auto inner : old)
            if (auto level = LevelOf(inner); level && !same.contains(LevelName(inner))) town.oldLevels.push_back(level->GetPathName());
        const auto levels = RuinLevels(town);
        const int changed = SetLevelsSolid(levels, town.waiting, false);
        waitingLevels.insert(levels.begin(), levels.end());
        SwitchOff(piece);
        town.shown.clear();
        LOG_INFO(LogDev, "LiveNite: ruins of {} are waiting, {} of {} pieces loaded, {} shared, {} things not solid yet, {} old levels",
            town.name, loaded, pieces.size(), town.shared.size(), changed, town.oldLevels.size());
    }

    inline void UnloadTown(Town& town)
    {
        auto& streams = GetWorld()->GetStreamingLevels();
        for (int i = 0; i < streams.Num(); ++i)
        {
            auto stream = streams.at(i);
            auto level = stream ? LevelOf(stream) : nullptr;
            if (!level) continue;
            auto left = std::find(town.oldLevels.begin(), town.oldLevels.end(), level->GetPathName());
            if (left == town.oldLevels.end()) continue;
            town.oldLevels.erase(left);
            SetStream(stream, false, false);
        }
    }
    inline void RevealRuins(Town& town)
    {
        auto& streams = GetWorld()->GetStreamingLevels();
        for (int i = 0; i < streams.Num(); ++i)
        {
            auto stream = streams.at(i);
            if (!stream || IsShown(stream)) continue;
            for (auto* list : { &town.ruins, &town.shared })
                if (std::find(list->begin(), list->end(), stream) != list->end()) SetStream(stream, true, true);
        }
    }

    inline void DestroyTown(Town& town, AFortGameStateAthena* state, ULONGLONG now)
    {
        auto piece = LakePiece(town.after), old = LakePiece(town.before);
        if (!piece || !old) { town.done = true; LOG_INFO(LogDev, "LiveNite: {} not found", town.name); return; }
        if (!town.swapped)
        {
            // Never take a town away before its ruins are there to stand on.
            if (!IsShown(StreamOf(piece)))
            {
                if (!town.askedAt) { town.askedAt = now; ShowFoundation(piece, true); }
                else if (now - town.askedAt > 20000)
                {
                    town.done = true;
                    SwitchOff(piece);
                    LOG_INFO(LogDev, "LiveNite: {} stays as it is, its ruins never loaded", town.name);
                }
                return;
            }
            town.swapped = now;
            DescribePiece("boulder landed, before", old);
            DescribePiece("boulder landed, after", piece);
            ShowFoundation(old, false);
            RevealRuins(town);
            const auto levels = RuinLevels(town);
            const int changed = SetLevelsSolid(levels, town.waiting, true);
            town.waiting.clear();
            for (auto level : levels) waitingLevels.erase(level);
            ShowFoundation(piece, true);
            const int cleared = town.reach <= 0 ? 0 : ClearItems([&](AActor* item) {
                const auto at = item->GetActorLocation();
                return std::abs((float)at.X - town.x) <= town.reach && std::abs((float)at.Y - town.y) <= town.reach; });
            LOG_INFO(LogDev, "LiveNite: {} is destroyed, {} things now solid, {} old items cleared", town.name, changed, cleared);
        }
        UnloadTown(town);
        RevealRuins(town);
        for (auto inner : PiecesInside(town.afterLevel))
            if (town.shown.insert(inner).second) ShowFoundation(inner, true);
        // The old town takes a moment to go, and loot would land on it.
        if (now - town.swapped >= 4000 && std::all_of(town.ruins.begin(), town.ruins.end(), IsShown))
        {
            const auto levels = RuinLevels(town);
            if (const int used = FillSpots(state, [&](AActor* spot) { return levels.contains(spot->GetOuter()); }))
                LOG_INFO(LogDev, "LiveNite: put loot on {} spots in the ruins of {}", used, town.name);
        }
        if (now - town.swapped < 30000) return;
        town.done = true;
        int ready = 0;
        for (auto inner : town.shown) if (IsShown(StreamOf(inner))) ++ready; else DescribePiece("missing in the ruins", inner);
        LOG_INFO(LogDev, "LiveNite: ruins of {} shown {}, {} of {} pieces, {} old levels not found", town.name, IsShown(StreamOf(piece)), ready, town.shown.size(), town.oldLevels.size());
    }

    inline void TickRuins(AFortGameStateAthena* state)
    {
        if (!RuinsMatch()) return;
        static ULONGLONG next = 0;
        const auto now = GetTickCount64();
        if (now < next) return;
        next = now + 250;
        for (auto& town : towns) if (!town.ready) HideRuins(town, now);
        if (!vaultDecided || !vaultScript || !state) return;
        if (!eruption)
        {
            // The volcano erupts this long after the event's last map has loaded.
            static const int sequence = vaultScript->GetOffset("SnowOutroSequence", false);
            static const int delay = vaultScript->GetOffset("PillarsToOutroDelay", false);
            if (sequence < 0 || !vaultScript->Get<UObject*>(sequence)) return;
            eruption = now + static_cast<ULONGLONG>((delay < 0 ? 35.f : vaultScript->Get<float>(delay)) * 1000.f);
            LOG_INFO(LogDev, "LiveNite: the volcano erupts in {} s", (eruption - now) / 1000);
        }
        // Let the game ask for each swap itself first.
        for (auto& town : towns) if (!town.done && now >= eruption + town.hit + 250) DestroyTown(town, state, now);
    }
}