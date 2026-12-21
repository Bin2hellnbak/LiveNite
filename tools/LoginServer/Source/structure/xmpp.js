// LiveNite private matches. Only presence, party stanzas and five locker IDs
// cross the LAN. The local login and matchmaking endpoints stay independent.
const WS = require("ws"), parse = require("xml-parser"), fs = require("fs");
const matchmaker = require("./matchmaker.js");
const env = process.env, name = env.LIVENITE_PLAYER, host = env.LIVENITE_PEER;
const protocol = "livenite-party-" + env.LIVENITE_BUILD;
const domain = "prod.ol.epicgames.com", admin = "xmpp-admin@"+domain;
const local = a => /^(127\.|::1$)/.test(a);
const lan = a => local(a) || /^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.)/.test(a);
const vpn = env.LIVENITE_RADMIN;
const radmin = a => vpn && vpn.startsWith("26.") && a.startsWith("26.");
const valid = n => typeof n==="string" && /^[A-Za-z0-9]{1,16}$/.test(n) && !/^LiveNiteHost$/i.test(n);
const same = (a,b) => String(a).toLowerCase() === String(b).toLowerCase();
const esc = s => String(s).replace(/&/g,"&amp;").replace(/</g,"&lt;").replace(/>/g,"&gt;").replace(/"/g,"&quot;");
const decode = s => String(s).replace(/&quot;/g,'"').replace(/&lt;/g,'<').replace(/&gt;/g,'>').replace(/&apos;/g,"'").replace(/&amp;/g,'&');
const send = (ws,data) => { if(ws.readyState===1 && ws.bufferedAmount<524288) ws.send(data); };
const peers = new Map();
const server = new WS.Server({port:80,maxPayload:262144,host:env.LIVENITE_HOST==="yes"?"0.0.0.0":"127.0.0.1"});
server.on("listening",()=>console.log("LiveNite social service listening"));
server.on("error",()=>console.log("LiveNite social service unavailable"));
global.Clients = [];
global.livePeers = [];
let connection, client, roster = [], status, outfit="- - - -", trail="-", rooms=new Map();
function publish() {
    const list = Array.from(peers.values(), p=>p.info);
    for(const p of peers.values()) p.send({list});
}
let retry;
function save() {
    if(!env.LIVENITE_LOCKERS) return;
    const file = env.LIVENITE_LOCKERS;
    try {
        const rows = Array.from(peers.values(),p=>p.info.name+" "+p.outfit+" "+(p.group||"-")+" "+(p.trail||"-"));
        fs.writeFileSync(file+".tmp",rows.join("\n"));
        fs.renameSync(file+".tmp",file);
    } catch (_) {
        // The match server may be reading the file at this moment.
        clearTimeout(retry);
        retry=setTimeout(save,200);
    }
}
function attach(n, deliver, resource) {
    if(typeof resource!=="string" || !/^[A-Za-z0-9_.:-]{1,160}$/.test(resource)) resource="V2:Fortnite:WIN::"+n;
    const key = n.toLowerCase();
    if(peers.has(key) || peers.size>=100) return;
    const p={info:{name:n,resource,created:new Date().toISOString()},send:deliver,outfit:"- - - -",rooms:new Map()};
    peers.set(key,p);
    publish();
    for(const other of peers.values()) if(other.status) deliver({from:other.info.name,status:other.status});
    return p;
}
function detach(p) {
    if(!p) return;
    for(const room of p.rooms.keys()) route(p,{room,leave:true});
    peers.delete(p.info.name.toLowerCase());
    publish(); save();
}
function route(p,m) {
    if(!p || !m) return;
    const from=p.info.name, id=typeof m.id==="string"?m.id.slice(0,128):undefined;
    if(typeof m.outfit==="string" && /^(-|CID_\w{1,92}) (-|BID_\w{1,92})( \w{5,96}| -){0,2}$/.test(m.outfit)) {
        const bits=m.outfit.split(" ");
        while(bits.length<4) bits.push("-");
        // Separate, so a host on an older LiveNite still accepts the outfit.
        p.trail=/^Trails_\w{1,90}$/.test(m.trail)?m.trail:"-";
        p.outfit=bits.join(" "); save(); return;
    }
    if(typeof m.status==="string" && m.status.length<32768) {
        p.status=m.status;
        for(const q of peers.values()) if(q!==p) q.send({from,status:p.status});
        return;
    }
    if(typeof m.room==="string" && /^[\w.-]{1,128}@muc\.prod\.ol\.epicgames\.com$/i.test(m.room)) {
        const room=m.room;
        if(m.leave && p.rooms.has(room)) {
            for(const q of peers.values()) if(q.rooms.has(room)) q.send({from,room,nick:p.rooms.get(room),leave:true});
            p.rooms.delete(room);
        } else if(typeof m.nick==="string" && m.nick.length<240 && p.rooms.size<8) {
            for(const q of peers.values()) if(q.rooms.has(room)) p.send({from:q.info.name,room,nick:q.rooms.get(room)});
            p.rooms.set(room,m.nick);
            for(const q of peers.values()) if(q.rooms.has(room)) q.send({from,room,nick:m.nick});
        } else if(p.rooms.has(room) && typeof m.body==="string") {
            for(const q of peers.values()) if(q.rooms.has(room)) q.send({from,room,nick:p.rooms.get(room),id,body:m.body});
        }
    } else if(valid(m.to) && typeof m.body==="string") {
        const q=peers.get(m.to.toLowerCase());
        if(q) {
            let type;
            try { type=String(JSON.parse(m.body).type).toLowerCase(); } catch (_) {}
            if(type==="com.epicgames.party.joinrequest") p.request=q;
            if(type==="com.epicgames.party.joinacknowledged" && q.request===p) {
                p.group=p.group||p.info.name;
                q.group=p.group; q.request=null; save();
            }
            if(type==="com.epicgames.party.leaverequest") {p.group=null;p.request=null;save();}
            q.send({from,id,body:m.body,chat:m.chat===true});
        }
    }
}
function stanza(tag,from,type,content,id) {
    if(!client) return;
    send(client.client,`<${tag} xmlns="jabber:client" to="${esc(client.jid)}" from="${esc(from)}"${type?' type="'+type+'"':''}${id?' id="'+esc(id)+'"':''}>${content}</${tag}>`);
}
function message(from,body,type,id) {
    stanza("message",from,type,"<body>"+esc(body)+"</body>",id);
}
function receive(m) {
    if(Array.isArray(m.list)) {
        const next=m.list.filter(p=>p && valid(p.name) && !same(p.name,name)).slice(0,99);
        const has=(list,p)=>list.some(q=>same(q.name,p.name));
        const now=new Date().toISOString();
        function rosterItem(p,sub) {
            if(!client) return;
            send(client.client,'<iq xmlns="jabber:client" type="set" id="ln-'+Date.now()+'-'+p.name+'" to="'+esc(client.jid)+'"><query xmlns="jabber:iq:roster"><item jid="'+p.name+'@'+domain+'" name="'+p.name+'" subscription="'+sub+'"/></query></iq>');
        }
        // Publish the REST roster before any notification can trigger a refresh.
        global.livePeers=next;
        for(const p of roster) if(!has(next,p)) {
            rosterItem(p,"remove");
            stanza("presence",p.name+"@"+domain+"/"+p.resource,"unavailable","");
            message(admin,JSON.stringify({type:"com.epicgames.friends.core.apiobjects.FriendRemoval",timestamp:now,payload:{accountId:p.name,reason:"DELETED"}}));
            message(admin,JSON.stringify({type:"FRIENDSHIP_REMOVE",from:p.name,to:name,timestamp:now,reason:"DELETED"}));
        }
        for(const p of next) if(!has(roster,p)) {
            rosterItem(p,"both");
            const payload={accountId:p.name,status:"ACCEPTED",direction:"INBOUND",created:now,favorite:false};
            const notify=()=>{
                if(!global.livePeers.includes(p)) return;
            message(admin,JSON.stringify({type:"com.epicgames.friends.core.apiobjects.Friend",payload,timestamp:now}));
            message(admin,JSON.stringify({type:"FRIENDSHIP_REQUEST",from:p.name,to:name,status:"ACCEPTED",timestamp:now}));
                if(p.status) receive({from:p.name,status:p.status});
            };
            notify();
            setTimeout(notify,1800);
        }
        for(const p of next) {
            const old=roster.find(q=>same(q.name,p.name));
            if(old) p.status=old.status;
        }
        roster=next;
        return;
    }
    if(!valid(m.from)) return;
    const peer=roster.find(p=>same(p.name,m.from));
    const jid=m.from+"@"+domain+"/"+(same(m.from,name)?client?.resource:peer?.resource || "Fortnite");
    if(peer && typeof m.status==="string") peer.status=m.status;
    if(typeof m.room==="string" && typeof m.nick==="string") {
        const from=m.room+"/"+m.nick;
        if(typeof m.body==="string") return message(from,m.body,"groupchat",m.id);
        const item='<item affiliation="member" role="'+(m.leave?"none":"participant")+'" jid="'+jid+'"/>';
        stanza("presence",from,m.leave?"unavailable":null,'<x xmlns="http://jabber.org/protocol/muc#user">'+item+(same(m.from,name)?'<status code="110"/>':'')+'</x>');
    } else if(typeof m.status==="string") stanza("presence",jid,"available","<status>"+esc(m.status)+"</status>");
    else if(typeof m.body==="string") message(jid,m.body,m.chat?"chat":null,m.id);
}
function emit(m) {
    if(!host) route(peers.get(name.toLowerCase()),m);
    else if(connection) send(connection,JSON.stringify(m));
}
global.liveEquip = value => {
    const ids=value.split(" ");
    trail=ids[4]||"-"; outfit=ids.slice(0,4).join(" "); emit({outfit,trail});
};
function connect() {
    if(!client || connection) return;
    if(!host) {
        if(!peers.has(name.toLowerCase())) attach(name,receive,client.resource);
        emit({outfit,trail});
        return;
    }
    if(!lan(host) && !radmin(host)) return;
    const ws=connection=new WS("ws://"+host+":80/livenite",protocol,{localAddress:radmin(host)?vpn:undefined,handshakeTimeout:4000,maxPayload:262144});
    ws.on("error",()=>{});
    ws.on("open",()=>{
        send(ws,JSON.stringify({name,resource:client.resource}));
        emit({outfit,trail});
        if(status) emit({status});
        for(const [room,nick] of rooms) emit({room,nick});
    });
    ws.on("message",s=>{try{receive(JSON.parse(s.toString()))}catch(_){}});
    ws.on("close",code=>{
        if(code===1008) console.log("LiveNite: choose distinct player names for this lobby");
        if(connection!==ws) return;
        connection=null; receive({list:[]});
        if(client && code!==1008) setTimeout(connect,3000);
    });
}

server.on("connection",(ws,req)=>{
    ws.on("error",()=>{});
    req=req||ws.upgradeReq;
    const ip=req.socket.remoteAddress.replace(/^::ffff:/,"");
    if(req.url==="/livenite") {
        if(env.LIVENITE_HOST!=="yes" || ws.protocol!==protocol || req.headers.origin || !(lan(ip) || (radmin(ip) && req.socket.localAddress===vpn))) return ws.close();
        let peer, alive=true;
        ws.on("pong",()=>{alive=true});
        const pulse=setInterval(()=>{
            if(!alive) return ws.terminate();
            alive=false;
            if(ws.readyState===1) ws.ping();
        },15000);
        const timeout=setTimeout(()=>{if(!peer) ws.close()},5000);
        ws.on("message",s=>{
            try {
                const m=JSON.parse(s.toString());
                if(peer) return route(peer,m);
                if(valid(m.name) && !same(m.name,name)) peer=attach(m.name,obj=>send(ws,JSON.stringify(obj)),m.resource);
                if(!peer) ws.close(1008,"Choose a different player name");
            } catch(_) { ws.close(); }
        });
        ws.on("close",()=>{clearTimeout(timeout);clearInterval(pulse);detach(peer)});
        return;
    }
    if(!local(ip)) return ws.close();
    if(ws.protocol.toLowerCase()!=="xmpp") {
        // Record each matchmaking step, so a failed Play shows why in the session log.
        console.log("LiveNite matchmaker open "+ws.protocol.slice(0,40));
        ws.on("close",(c,r)=>console.log("LiveNite matchmaker closed "+c+" "+String(r||"").slice(0,80)));
        return matchmaker(ws);
    }
    let account, bound;
    ws.on("message",raw=>{
        try {
            const x=parse(raw.toString()).root, a=x.attributes, child=k=>x.children.find(c=>c.name===k);
            if(x.name==="open") {
                send(ws,'<open xmlns="urn:ietf:params:xml:ns:xmpp-framing" from="'+domain+'" id="live" version="1.0"/>');
                send(ws,'<stream:features xmlns:stream="http://etherx.jabber.org/streams">'+(account?
                    '<bind xmlns="urn:ietf:params:xml:ns:xmpp-bind"/><session xmlns="urn:ietf:params:xml:ns:xmpp-session"/>':
                    '<mechanisms xmlns="urn:ietf:params:xml:ns:xmpp-sasl"><mechanism>PLAIN</mechanism></mechanisms>')+'</stream:features>');
            } else if(x.name==="auth" && !account) {
                account=Buffer.from(x.content,"base64").toString().split("\0")[1];
                if(!account || (!same(account,name) && account!=="LiveNiteHost")) return ws.close();
                send(ws,'<success xmlns="urn:ietf:params:xml:ns:xmpp-sasl"/>');
            } else if(x.name==="iq" && account) {
                if(a.type==="result" || a.type==="error") return;
                const bind=child("bind");
                let result="";
                if(bind && !bound) {
                    const resource=bind.children.find(c=>c.name==="resource");
                    const id=account+"@"+domain, jid=id+"/"+(resource?resource.content:"Fortnite");
                    bound={accountId:account,id,jid,resource:jid.slice(id.length+1),client:ws};
                    global.Clients.push(bound);
                    result='<bind xmlns="urn:ietf:params:xml:ns:xmpp-bind"><jid>'+esc(jid)+'</jid></bind>';
                }
                send(ws,'<iq xmlns="jabber:client" type="result" id="'+esc(a.id)+'" from="'+domain+'">'+result+'</iq>');
                if(bound && same(account,name) && !client) {
                    client=bound; roster=[]; connect(); if(!host) {
                        for(const p of peers.values()) if(p.status && !same(p.info.name,name)) receive({from:p.info.name,status:p.status});
                    }
                    console.log("LiveNite lobby connected");
                }
            } else if(client && client===bound) {
                const [target,...suffix]=(a.to||"").split("/");
                const nick=decode(suffix.join("/"));
                const room=target.includes("@muc.")?target:null;
                if(x.name==="presence" && room) {
                    const leave=a.type==="unavailable";
                    if(leave) rooms.delete(room); else rooms.set(room,nick);
                    emit({room,nick,leave});
                } else if(x.name==="presence" && child("status")) {
                    status=decode(child("status").content); emit({status});
                } else if(x.name==="message" && child("body")) {
                    const body=decode(child("body").content), to=target.split("@")[0], id=a.id;
                    let kind;
                    try { kind=JSON.parse(body).type; } catch (_) {}
                    if(typeof kind==="string" && /^com\.epicgames\.party\.\w+$/i.test(kind)){
                        console.log("LiveNite party: "+kind.slice(0,80)+" "+(room?"room":valid(to)?"direct":"local"));
                        // V1 also sends local party updates without a recipient.
                        if(!room && !valid(to)) return message(client.jid,body,null,id);
                    }
                    emit({room,to,id,body,chat:a.type==="chat"});
                }
            }
        } catch(_) { console.log("LiveNite ignored an invalid lobby stanza"); }
    });
    ws.on("close",()=>{
        global.Clients=global.Clients.filter(c=>c!==bound);
        if(!client || client!==bound) return;
        client=null; rooms.clear(); status=null;
        if(connection) connection.close();
        if(!host) detach(peers.get(name.toLowerCase()));
    });
});

