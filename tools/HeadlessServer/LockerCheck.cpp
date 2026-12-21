#define LIVENITE_TEST_LOCKER
#include "LiveNiteLocker.h"
#include <cassert>
#include "LiveNiteTeams.h"
int main(){
    LiveNite::TeamSeats teams;
    assert(teams.Assign(1,2,"Alice","Alice")==3);
    assert(teams.Assign(1,2,"Stranger","")==4);
    assert(teams.Assign(1,2,"Bob","Alice")==3);
    assert(teams.Assign(1,2,"BOB","Alice")==3);
    assert(teams.Assign(1,2,"Extra","Alice")!=3);
    assert(teams.Assign(2,2,"Bob","")==3 && teams.Assign(2,2,"Alice","")==3);
    assert(teams.Assign(2,2,"Other","")==4);
    for(int i=0;i<8;++i) assert(teams.Assign(3,4,std::to_string(i),"")==3+i/4);
    LiveNite::Locker g;
    std::istringstream equip("Host CID_Alpha - HalloweenScythe Duo_Umbrella Host\nGuest - - Pickaxe_ID_123 Glider_Cool Host");
    assert(LiveNite::ReadLocker(equip,"guest",g) && g.pick=="Pickaxe_ID_123" && g.glide=="Glider_Cool" && g.party=="Host" && g.trail.empty());
    std::istringstream trails("Host - - - - - Trails_ID_003_Fire\nGuest - - - - Host ../bad");
    assert(LiveNite::ReadLocker(trails,"host",g) && g.trail=="Trails_ID_003_Fire" && g.party.empty());
    assert(LiveNite::ReadLocker(trails,"guest",g) && g.trail.empty() && g.party=="Host");
    std::istringstream rows("Alice CID_Host BID_Back\nBob CID_Guest BID_Guest\nMallory CID_../bad BID_../bad");
    std::string a,b;
    assert(LiveNite::ReadLocker(rows,"bob",a,b) && a=="CID_Guest" && b=="BID_Guest");
    a.clear(); b.clear();
    assert(!LiveNite::ReadLocker(rows,"Mallory",a,b));
    std::istringstream empty("");
    assert(!LiveNite::ReadLocker(empty,"Alice",a,b));
}
