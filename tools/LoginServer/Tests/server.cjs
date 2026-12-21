// Every version gets the hotfix files, and their sizes and checksums match what it then downloads.
const assert=require("node:assert/strict"),crypto=require("crypto"),fs=require("fs");
const base="http://127.0.0.1:3551", list="/fortnite/api/cloudstorage/system";
const agent=v=>({headers:{"user-agent":"Fortnite/++Fortnite+Release-"+v+" Windows/10"}});
(async()=>{
 for(const v of ["4.5-CL-4159770","8.51-CL-6165369","9.40-CL-7315705","10.40-CL-9380822","14.60-CL-14786821"]){
  const files=await (await fetch(base+list,agent(v))).json();
  assert.equal(files.length,4,v);
  for(const f of files){
   const body=Buffer.from(await (await fetch(base+list+"/"+f.filename,agent(v))).arrayBuffer());
   assert.equal(body.length,f.length,f.filename);
   assert.equal(crypto.createHash("sha1").update(body).digest("hex"),f.hash);
   assert.equal(crypto.createHash("sha256").update(body).digest("hex"),f.hash256);
  }
 }
 console.log("PASS hotfix list and downloads match on five versions");
 const ini=async n=>(await fetch(base+list+"/"+n,agent("11.30-CL-10708866"))).text();
 const game=await ini("DefaultGame.ini");
 assert.equal(game.split("+TextReplacements=").length,19);
 assert(game.includes('NativeString="Set_04_E", LocalizedStrings=(("en","Jedi Mind Trick")') && game.includes("Mace Windu's Lightsaber"));
 assert((await ini("DefaultRuntimeOptions.ini")).includes("\nbSavedLoadoutsUseGodTile=false"));
 console.log("PASS the 11.30 votes have their real words, and Season 12 lockers open");
 const modes=async v=>(await (await fetch(base+list+"/DefaultGame.ini",agent(v))).text()).split("\n").filter(s=>s.startsWith("+FrontEndPlaylistData=")).map(s=>s.split(",")[0].split("=")[2]);
 assert.deepEqual(await modes("12.61-CL-13498980"),["Playlist_DefaultDuo","Playlist_DefaultSquad","Playlist_DefaultSolo","Playlist_Respawn_24","Playlist_Playground","Playlist_PlaygroundV2","Playlist_Creative_TDM_v1","Playlist_Papaya","Playlist_Fritter_64"]);

 const open=async v=>(await (await fetch(base+list+"/DefaultGame.ini",agent(v))).text()).split("\n").filter(s=>s.startsWith("+FrontEndPlaylistData=")&&/bEnabled=true/.test(s)).map(s=>s.split(",")[0].split("=")[2]);
 assert.deepEqual(await open("12.61-CL-13498980"),["Playlist_Fritter_64"]);
 assert.deepEqual(await open("5.30-CL-4834550"),["Playlist_Fritter_64"]);
 const old=(await (await fetch(base+list+"/DefaultGame.ini",agent("4.5-CL-4159770"))).text()).split("\r\n").filter(s=>/PlaylistOverrides|FrontEndPlaylistData/.test(s));
 assert.deepEqual(old,["!PlaylistOverrides=ClearArray","+PlaylistOverrides=(PlaylistName=Playlist_DefaultSolo, bEnabled=false)","+PlaylistOverrides=(PlaylistName=Playlist_DefaultDuo, bEnabled=false)","+PlaylistOverrides=(PlaylistName=Playlist_DefaultSquad, bEnabled=false)","+PlaylistOverrides=(PlaylistName=Playlist_Fritter_64, bEnabled=true)"]);
 console.log("PASS each version lists its own modes and the server's mode, and only that one can be picked")
 // As the 12.61 game server writes it when its timer starts.
 fs.writeFileSync(process.env.LIVENITE_CALENDAR,"2020-06-15T18:00:00.000Z 2020-06-15T18:05:00.000Z");
 const calendar=async v=>(await (await fetch(base+"/fortnite/api/calendar/v1/timeline",agent(v))).json()).channels["client-events"].states[0].activeEvents;
 assert.deepEqual((await calendar("12.61-CL-13498980")).find(e=>e.eventType=="FCD01"),{eventType:"FCD01",activeSince:"2020-06-15T18:00:00.000Z",activeUntil:"2020-06-15T18:05:00.000Z"});
 assert.equal((await calendar("11.30-CL-10708866")).find(e=>e.eventType=="FCD01"),undefined);
 fs.writeFileSync(process.env.LIVENITE_CALENDAR,"2020-06-15T18:10:00.000Z");
 assert.deepEqual((await calendar("10.40-CL-9380822")).find(e=>e.eventType=="EventFlag.LobbySeason10_1"),{eventType:"EventFlag.LobbySeason10_1",activeSince:"2020-06-15T18:10:00.000Z",activeUntil:"9999-01-01T00:00:00.000Z"});
 assert.equal((await calendar("12.61-CL-13498980")).find(e=>e.eventType=="EventFlag.LobbySeason10_1"),undefined);
 fs.unlinkSync(process.env.LIVENITE_CALENDAR);
 assert.equal((await calendar("10.40-CL-9380822")).find(e=>e.eventType=="EventFlag.LobbySeason10_1"),undefined);
 console.log("PASS The Device's clock reaches 12.61's calendar, and the black hole lobby 10.40's")
 // Fortnite asks for these as it signs in.
 for(const id of ["athena","common_core","common_public","campaign","creative","collections","metadata","profile0"]){
  const headers={...agent("14.60-CL-14786821").headers,"content-type":"application/json"};
  const reply=await fetch(base+"/fortnite/api/game/v2/profile/Alice/client/QueryProfile?profileId="+id+"&rvn=-1",{headers,method:"POST",body:"{}"});
  assert.equal((await reply.json()).profileChanges[0].profile.profileId,id);
 }
 console.log("PASS every player file loads");
})().then(()=>process.exit(0)).catch(e=>{console.error(e);process.exit(1)});