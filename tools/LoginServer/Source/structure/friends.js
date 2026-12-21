// LiveNite: the roster is session-only. Never persist friends or export profiles.
const router = require("express").Router();
const fs = require("fs");
const env = process.env;
const local = env.LIVENITE_PLAYER;
const same = (a,b) => String(a).toLowerCase() === String(b).toLowerCase();
function peers(req) {
    if (!same(req.params.accountId,local)) return [];
    return (global.livePeers || []).filter(p => !same(p.name,local));
}
router.get("/friends/api/v1/*/settings", (req,res) => res.json({}));
router.get("/friends/api/v1/*/blocklist", (req,res) => res.json([]));
router.get("/friends/api/public/friends/:accountId", (req,res) => res.json(
    peers(req).map(p => ({accountId:p.name, status:"ACCEPTED", direction:"OUTBOUND", created:p.created, favorite:false}))));
router.get("/friends/api/v1/:accountId/summary", (req,res) => res.json({
    friends:peers(req).map(p => ({accountId:p.name, groups:[], mutual:0, alias:"", note:"", favorite:false, created:p.created})),
    incoming:[], outgoing:[], suggested:[], blocklist:[], settings:{acceptInvites:"public"}
}));
router.get("/friends/api/public/list/fortnite/*/recentPlayers", (req,res) => res.json([]));
router.get("/friends/api/public/blocklist/*", (req,res) => res.json({blockedUsers:[]}));
module.exports = router;

// Both legacy favorite_* fields and the newer locker slots may refer to item keys.
let stamp, last;
// Random works like Fortnite's: one of the player's own items of that kind. The profile also
// lists items from later seasons, so the match server makes the pick from what this build has.
const folders = {Character:"Characters",Backpack:"Backpacks",Pickaxe:"Pickaxes",Glider:"Gliders",SkyDiveContrail:"Contrails"};
let listed;
function owned(profile, category, prefix) {
    const kind = "athena" + category.toLowerCase() + ":";
    return Object.values(profile.items || {}).map(i => String(i && i.templateId || ""))
        .filter(t => t.toLowerCase().startsWith(kind)).map(t => t.split(":").pop())
        .filter(id => id.startsWith(prefix) && /^[a-zA-Z0-9_]{5,96}$/.test(id) && !/random/i.test(id));
}
function listOwned(profile) {
    if (listed || !env.LIVENITE_LOCKERS) return;
    const file = env.LIVENITE_LOCKERS + ".owned";
    const rows = Object.entries(folders).map(([category, folder]) =>
        folder + " " + owned(profile, category, {Character:"CID_",Backpack:"BID_",SkyDiveContrail:"Trails_"}[category] || "").join(" "));
    fs.writeFileSync(file + ".tmp", rows.join("\n"));
    fs.renameSync(file + ".tmp", file);
    listed = true;
}
function pickRandom(profile, category, prefix) {
    return (prefix || category) + (prefix.endsWith("_") ? "" : "_") + "Random";
}
function refresh() {
    try {
        const file = "./profiles/athena.json";
        // Read the saved profile, not the copy in the bundled virtual filesystem.
        const fd = fs.openSync(file,"r");
        let modified, profile;
        try {
            const stat = fs.fstatSync(fd);
            modified = stat.mtimeMs;
            if (modified === stamp || stat.size > 33554432) return;
            const buf = Buffer.alloc(stat.size);
            if (fs.readSync(fd,buf,0,buf.length,0) !== buf.length) return;
            profile = JSON.parse(buf.toString("utf8"));
        } finally { fs.closeSync(fd); }
        const a = profile.stats.attributes;
        const locker = profile.items[(a.loadouts || [])[a.active_loadout_index || 0]];
        const slots = locker && locker.attributes.locker_slots_data && locker.attributes.locker_slots_data.slots || {};
        function item(category, prefix) {
            const slot = slots[category];
            const old = a["favorite_"+category.toLowerCase()];
            const equipped = slot && slot.items && slot.items[0];
            function resolve(key) {
                const raw = String(profile.items[key] && profile.items[key].templateId || key || "");
                if(raw.includes(":") && !raw.toLowerCase().startsWith("athena"+category.toLowerCase()+":")) return "";
                let id = raw.split(":").pop();
                if (/random/i.test(id)) id = pickRandom(profile, category, prefix);
                return id.startsWith(prefix) && /^[a-zA-Z0-9_]{5,96}$/.test(id) ? id : "";
            }
            // Some profiles have default slot placeholders alongside actual favorites.
            // Prefer an explicit selection over a placeholder on either build.
            const keys=env.LIVENITE_BUILD==="45" ? [old,equipped] : [equipped,old];
            const choices=keys.map(resolve).filter(Boolean);
            return choices.find(x=>!/^Default(Pickaxe|Glider)$|^CID_.*Default$/i.test(x)) || choices[0] || "-";
        }
        const next = [item("Character","CID_"),item("Backpack","BID_"),item("Pickaxe",""),item("Glider",""),item("SkyDiveContrail","Trails_")].join(" ");
        if (!global.liveEquip) return;
        if (last !== next) global.liveEquip(next);
        last = next;
        // Players who join can have Random equipped when the host does not.
        listOwned(profile);
        stamp = modified;
    } catch (_) { /* profile is being saved, retry next tick */ }
}
if (local) setInterval(refresh,1000);

