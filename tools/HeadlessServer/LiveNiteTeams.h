#pragma once
#include <array>
#include <map>
#include <string>

namespace LiveNite {
struct TeamSeats {
    struct Seat { int used=0; std::string party; };
    std::array<Seat,100> seats{};
    std::map<std::string,int> players;
    int round=-1;
    int Assign(int epoch, int size, std::string player, std::string party) {
        if (epoch!=round) { seats={}; players.clear(); round=epoch; }
        for(auto& ch: player) if(ch>='A' && ch<='Z') ch+='a'-'A';
        if (players.count(player)) return players[player];
        // Reserve the rest of a party's seats even when a stranger joins between members.
        for(int pass=0;pass<2;++pass) for(int i=0;i<100;++i) {
            Seat& seat=seats[i];
            if (seat.used>=size) continue;
            if (pass==0 ? (!seat.used || seat.party!=party) : seat.used!=0) continue;
            seat.party=party;
            ++seat.used;
            return players[player]=3+i;
        }
        return 0;
    }
};
}
