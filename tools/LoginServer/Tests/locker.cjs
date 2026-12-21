// The locker and party code on its own, without a server.
const fs=require('fs'),vm=require('vm'),assert=require('assert/strict'),path=require('path');
const source=f=>fs.readFileSync(path.join(__dirname,'../Source/structure',f+'.js'),'utf8');
function extract(build,placeholder=false) {
    const env={LIVENITE_PLAYER:'Host',LIVENITE_BUILD:build};
    const bytes=Buffer.from(JSON.stringify({stats:{attributes:{favorite_character:'AthenaCharacter:CID_First',favorite_backpack:'AthenaBackpack:BID_Back',favorite_pickaxe:'a',favorite_glider:'AthenaGlider:Duo_Umbrella',loadouts:['locker']}},
        items:{a:{templateId:'AthenaPickaxe:HalloweenScythe'},locker:{attributes:{locker_slots_data:{slots:{
            Character:{items:[placeholder?"AthenaCharacter:Random":""]},
            Pickaxe:{items:['AthenaPickaxe:DefaultPickaxe']},
            Glider:{items:[placeholder?'AthenaGlider:DefaultGlider':'AthenaGlider:Glider_Second']}}}}}}}));
    const disk={openSync:()=>1,closeSync:()=>{},fstatSync:()=>({size:bytes.length,mtimeMs:1}),readSync:(_,buf)=>bytes.copy(buf)};
    let result;
    vm.runInNewContext(source('friends'),{module:{},Buffer,process:{env},global:{liveEquip:v=>result=v},setInterval:f=>f(),
        require:id=>id==='fs'?disk:{Router:()=>({get(){}})}});
    return result;
}
const all=extract("45"), outfit=all.split(" ").slice(0,4).join(" ");
// Random is passed on, and the match server picks the item.
assert.equal(extract("1040",true),"CID_Random BID_Back HalloweenScythe Duo_Umbrella -");
assert.equal(all,"CID_First BID_Back HalloweenScythe Duo_Umbrella -");
assert.equal(extract("1040"),"CID_First BID_Back HalloweenScythe Glider_Second -");
let rows;
const env={LIVENITE_PLAYER:'Host',LIVENITE_LOCKERS:'fixture'};
const disk={writeFileSync:(_,value)=>rows=value,renameSync(){}};
const {attach,route}=vm.runInNewContext(source('xmpp')+'\n;({attach,route})',{process:{env},console,global:{},
    require:id=>id==='fs'?disk:{Server:class {on(){}}}});
const a=attach('Host',()=>{}),b=attach('Guest',()=>{});
route(a,{outfit,trail:'Trails_ID_001'});route(b,{outfit:'CID_Guest - Pickaxe_ID_012 Glider_Guest'});
const send=(p,to,type)=>route(p,{to,body:JSON.stringify({type:'com.epicgames.party.'+type})});
send(b,'Host','joinrequest');send(a,'Guest','joinacknowledged');
assert.equal(rows,'Host '+outfit+' Host Trails_ID_001\nGuest CID_Guest - Pickaxe_ID_012 Glider_Guest Host -');
route(b,{outfit:'CID_Guest - ../invalid Glider_Bad'});
assert(!rows.includes('invalid'));
send(b,'Host','leaverequest');
assert(rows.endsWith('Glider_Guest - -'));
route(b,{outfit:'CID_Older BID_Older'});
assert(rows.endsWith('CID_Older BID_Older - - - -'));
console.log('PASS both locker formats, distinct tools, contrails, party join/leave and older clients');
