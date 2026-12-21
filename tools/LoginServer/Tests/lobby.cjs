// Two players meet in a lobby. run.cjs starts the server this talks to, in a temporary folder.
const WebSocket=require("../Source/node_modules/ws");
const assert=require("node:assert/strict"),fs=require("fs");
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const wait=async f=>{for(let i=0;i<60;i++){if(await f())return;await delay(100)}throw Error("timeout: "+f)};
async function socket(path,protocol){
 const ws=new WebSocket("ws://127.0.0.1:80/"+path,protocol);
 ws.lines=[];
 ws.onmessage=e=>ws.lines.push(e.data);
 await new Promise((res,rej)=>{ws.onopen=res;ws.onerror=()=>rej(Error("connection failed"))});
 ws.expect=v=>wait(()=>ws.lines.some(l=>l.includes(v)));
 return ws;
}
(async()=>{
 const summary=async()=> (await (await fetch("http://127.0.0.1:3551/friends/api/v1/Alice/summary")).json()).friends;
 await wait(async()=>{try{return (await summary()).length===0}catch{return false}});
 console.log("PASS empty initial roster");
 const ini=await(await fetch("http://127.0.0.1:3551/fortnite/api/cloudstorage/system/DefaultEngine.ini",{headers:{"user-agent":"Fortnite/++Fortnite+Release-10.40-CL-9380822 Windows/10.0.0.0.64bit"}})).text();
 console.log("Cloud settings",ini.length,ini.match(/ServerPort=\d+/g));
 const a=await socket("","xmpp");
 a.send('<open xmlns="urn:ietf:params:xml:ns:xmpp-framing"/>');
 await a.expect("PLAIN");
 a.send('<auth mechanism="PLAIN">'+Buffer.from("\0Alice\0local").toString("base64")+'</auth>');
 await a.expect("success");
 a.send('<iq type="set" id="_xmpp_bind1"><bind><resource>V2:Fortnite:WIN::test</resource></bind></iq>');
 await a.expect("Alice@prod");
 a.send('<presence><status>{"Status":"In Lobby"}</status></presence>');
 const protocol="livenite-party-"+process.env.LIVENITE_BUILD;
 const duplicate=await socket("livenite",protocol);
 duplicate.send(JSON.stringify({name:"alice"}));
 await wait(()=>duplicate.readyState===3);
 console.log("PASS duplicate rejected");
 const b=await socket("livenite",protocol);
 b.send(JSON.stringify({name:"Bob",resource:"V2:Fortnite:WIN::GuestResource"}));
 await b.expect("In Lobby");await a.expect("FRIENDSHIP_REQUEST");
 assert.deepEqual((await summary()).map(f=>f.accountId),["Bob"]);
 await a.expect('subscription="both"');
 b.send(JSON.stringify({status:'{"Status":"Guest Lobby"}'}));
 await a.expect('Guest Lobby');
 await a.expect('Bob@prod.ol.epicgames.com/V2:Fortnite:WIN::GuestResource');
 await wait(()=>a.lines.filter(s=>s.includes("Guest Lobby")).length>=2);
 console.log("PASS late guest, roster push, real resource and presence refresh");
 b.send(JSON.stringify({to:"Alice",id:"request42",body:JSON.stringify({type:"com.epicgames.party.invitation"})}));
 await a.expect("party.invitation");await a.expect('id="request42"');
 a.send('<message id="response43" to="Bob@prod.ol.epicgames.com/V2:Fortnite:WIN::GuestResource"><body>{"type":"com.epicgames.party.joinrequest"}</body></message>');
 await b.expect("joinrequest"); await b.expect("response43");
 console.log("PASS party invite and join messages");
 // A missing resource was logged as sameclient=false on both real PCs.
 const types=["queryjoinability","queryjoinability.response","joinrequest","joinrequest.approved","joinacknowledged","joinacknowledged.response"];
 for(const [i,type] of types.entries()){
   const body=JSON.stringify({type:"com.epicgames.party."+type,payload:{partyId:"TestParty",appid:"Fortnite",buildid:"8371783",connectionType:"game"}});
   const id="party-step-"+i;
   b.send(JSON.stringify({to:"Alice",body,id}));
   await a.expect(id);
   const text=a.lines.find(v=>v.includes(id));
   assert(text.includes('from="Bob@prod.ol.epicgames.com/V2:Fortnite:WIN::GuestResource"') && text.replaceAll("&quot;",'"').includes(body));
   a.send('<message id="'+id+'-reply" to="Bob@prod.ol.epicgames.com/V2:Fortnite:WIN::GuestResource"><body>'+body+'</body></message>');
   await b.expect(id+"-reply");
   const answer=JSON.parse(b.lines.find(v=>v.includes(id+"-reply")));
   assert.equal(answer.body,body);assert.equal(answer.from,"Alice");
 }
 const first=JSON.parse(b.lines.find(v=>v.includes('"list"')));
 assert(first.list.some(p=>p.name==="Alice" && p.resource==="V2:Fortnite:WIN::test"));
 console.log("PASS guest and host resource IDs and V1 query, response, join request and acknowledgements");
 a.send('<presence to="Party-a@muc.prod.ol.epicgames.com/Alice"/>');
 b.send(JSON.stringify({room:"Party-a@muc.prod.ol.epicgames.com",nick:"Bob"}));
 await a.expect("epicgames.com/Bob");
 await b.expect('"nick":"Alice"');
 b.send(JSON.stringify({room:"Party-a@muc.prod.ol.epicgames.com",body:"party.updated"}));
 await a.expect("party.updated");
 console.log("PASS party membership and broadcasts");
 b.send(JSON.stringify({outfit:"CID_Guest BID_Guest"}));
 await wait(()=>fs.existsSync("test.locker") && fs.readFileSync("test.locker","utf8").includes("Bob CID_Guest BID_Guest"));
 const file="profiles/athena.json",original=fs.readFileSync(file),prof=JSON.parse(original);process.on("exit",()=>fs.writeFileSync(file,original));const attrs=prof.stats.attributes;
 if(process.env.LIVENITE_BUILD==="1040"){
 const slots=prof.items[attrs.loadouts[0]].attributes.locker_slots_data.slots;
 slots.Character.items[0]="AthenaCharacter:CID_Host";
 slots.Backpack.items[0]="AthenaBackpack:BID_Back";
 }else attrs.favorite_character="AthenaCharacter:CID_Host45";
 fs.writeFileSync(file,JSON.stringify(prof));
 await wait(()=>fs.readFileSync("test.locker","utf8").includes(process.env.LIVENITE_BUILD==="1040"?"Alice CID_Host BID_Back":"Alice CID_Host45"));
 console.log("PASS equipped outfit and accessory isolation");
 b.close();await a.expect("FRIENDSHIP_REMOVE");assert.deepEqual(await summary(),[]);
 await wait(()=>!/^Bob /m.test(fs.readFileSync("test.locker","utf8")));
 console.log("PASS logout cleanup");
 a.close();
})().then(()=>process.exit(0)).catch(e=>{console.error(e);process.exit(1)})
