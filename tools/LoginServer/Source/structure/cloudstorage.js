const Express = require("express");
const express = Express.Router();
const crypto = require("crypto");
const fs = require("fs");
const path = require("path");
const functions = require("./functions.js");
const iniparser = require("ini");
const config = iniparser.parse(fs.readFileSync(path.join(__dirname, "..", "Config", "config.ini")).toString());
const shippedPlaylists = require("./../responses/playlists.json");

// Epic's DefaultGame.ini decided which modes the lobby showed. Each build gets the list it shipped with, and
// the mode LiveNite's server runs is added if it is not on it, so the lobby can show and select it.
// The server runs one match, so only its mode can be picked. The others stay in view but greyed out, the way
// Epic showed a mode they had switched off. Modes the lobby did not show stay hidden.
function LobbyPlaylists(memory) {
    const host = config.Lobby && config.Lobby.playlist;
    // Before season 5 the lobby had a fixed list, and Epic switched its modes on and off with PlaylistOverrides
    // (name and on or off only). The game has no FrontEndPlaylistData yet.
    if (memory.season < 5) {
        if (!host) return "";
        const modes = ["Playlist_DefaultSolo", "Playlist_DefaultDuo", "Playlist_DefaultSquad"];
        if (!modes.includes(host)) modes.push(host);
        return ["!PlaylistOverrides=ClearArray",
            ...modes.map(name => `+PlaylistOverrides=(PlaylistName=${name}, bEnabled=${name == host})`)].join("\r\n");
    }
    const build = Object.keys(shippedPlaylists).find(key => Number(key) === memory.build);
    let lines = [...shippedPlaylists[build ?? "default"]];
    if (host) {
        const isHost = line => line.startsWith(`(PlaylistName=${host},`);
        if (!lines.some(isHost))
            lines.push(`(PlaylistName=${host}, PlaylistAccess=(bEnabled=true, bIsDefaultPlaylist=true, bVisibleWhenDisabled=true, bDisplayAsLimitedTime=true, DisplayPriority=0))`);
        lines = lines.map(line => isHost(line)
            ? line.replace("bEnabled=false", "bEnabled=true").replace("bIsDefaultPlaylist=false", "bIsDefaultPlaylist=true")
                .replace("bInvisibleWhenEnabled=true", "bInvisibleWhenEnabled=false")
            : /bEnabled=true/.test(line) && !/bInvisibleWhenEnabled=true/.test(line)
                ? line.replace("bEnabled=true", "bEnabled=false").replace("bIsDefaultPlaylist=true", "bIsDefaultPlaylist=false")
                    .replace("bVisibleWhenDisabled=false", "bVisibleWhenDisabled=true")
                : line);
    }
    return ["!FrontEndPlaylistData=ClearArray", ...lines.map(line => `+FrontEndPlaylistData=${line}`)].join("\r\n");
}

function SystemFile(name, req) {
    const file = path.join(__dirname, "..", "CloudStorage", name);
    if (!fs.existsSync(file)) return null;
    if (name.toLowerCase() != "defaultgame.ini") return fs.readFileSync(file);
    const text = fs.readFileSync(file, "utf8").replace("@LOBBY_PLAYLISTS@", () => LobbyPlaylists(functions.GetVersionInfo(req)));
    return Buffer.from(text, "utf8");
}

express.use((req, res, next) => {
    // Get raw body in encoding latin1 for ClientSettings
    if (req.originalUrl.toLowerCase().startsWith("/fortnite/api/cloudstorage/user/") && req.method == "PUT") {
        req.rawBody = "";
        req.setEncoding("latin1");

        req.on("data", (chunk) => req.rawBody += chunk);
        req.on("end", () => next());
    }
    else return next();
})

express.get("/fortnite/api/cloudstorage/system", async (req, res) => {
    const memory = functions.GetVersionInfo(req);

    const dir = path.join(__dirname, "..", "CloudStorage")
    var CloudFiles = [];

    fs.readdirSync(dir).forEach(name => {
        if (name.toLowerCase().endsWith(".ini")) {
            const ParsedFile = SystemFile(name, req);
            const ParsedStats = fs.statSync(path.join(dir, name));

            CloudFiles.push({
                "uniqueFilename": name,
                "filename": name,
                "hash": crypto.createHash('sha1').update(ParsedFile).digest('hex'),
                "hash256": crypto.createHash('sha256').update(ParsedFile).digest('hex'),
                "length": ParsedFile.length,
                "contentType": "application/octet-stream",
                "uploaded": ParsedStats.mtime,
                "storageType": "S3",
                "storageIds": {},
                "doNotCache": true
            })
        }
    });

    res.json(CloudFiles)
})

express.get("/fortnite/api/cloudstorage/system/:file", async (req, res) => {
    const ParsedFile = SystemFile(path.basename(req.params.file), req);
    if (ParsedFile) {

        return res.status(200).send(ParsedFile).end();
    } else {
        res.status(200);
        res.end();
    }
})

express.get("/fortnite/api/cloudstorage/user/*/:file", async (req, res) => {
    try {
        if (!fs.existsSync(path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings"))) {
            fs.mkdirSync(path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings"));
        }
    } catch (err) {}

    res.set("Content-Type", "application/octet-stream")

    if (req.params.file.toLowerCase() != "clientsettings.sav") {
        return res.status(404).json({
            "error": "file not found"
        });
    }

    const memory = functions.GetVersionInfo(req);

    var currentBuildID = memory.CL;

    let file;
    if (process.env.LOCALAPPDATA) file = path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings", `ClientSettings-${currentBuildID}.Sav`);
    else file = path.join(__dirname, "..", "ClientSettings", `ClientSettings-${currentBuildID}.Sav`);

    if (fs.existsSync(file)) {
        const ParsedFile = fs.readFileSync(file);

        return res.status(200).send(ParsedFile).end();
    } else {
        res.status(200);
        res.end();
    }
})

express.get("/fortnite/api/cloudstorage/user/:accountId", async (req, res) => {
    try {
        if (!fs.existsSync(path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings"))) {
            fs.mkdirSync(path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings"));
        }
    } catch (err) {}

    res.set("Content-Type", "application/json")

    const memory = functions.GetVersionInfo(req);

    var currentBuildID = memory.CL;
    
    let file;
    if (process.env.LOCALAPPDATA) file = path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings", `ClientSettings-${currentBuildID}.Sav`);
    else file = path.join(__dirname, "..", "ClientSettings", `ClientSettings-${currentBuildID}.Sav`);

    if (fs.existsSync(file)) {
        const ParsedFile = fs.readFileSync(file, 'latin1');
        const ParsedStats = fs.statSync(file);

        return res.json([{
            "uniqueFilename": "ClientSettings.Sav",
            "filename": "ClientSettings.Sav",
            "hash": crypto.createHash('sha1').update(ParsedFile).digest('hex'),
            "hash256": crypto.createHash('sha256').update(ParsedFile).digest('hex'),
            "length": Buffer.byteLength(ParsedFile),
            "contentType": "application/octet-stream",
            "uploaded": ParsedStats.mtime,
            "storageType": "S3",
            "storageIds": {},
            "accountId": req.params.accountId,
            "doNotCache": true
        }]);
    } else {
        return res.json([]);
    }
})

express.put("/fortnite/api/cloudstorage/user/*/:file", async (req, res) => {
    try {
        if (!fs.existsSync(path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings"))) {
            fs.mkdirSync(path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings"));
        }
    } catch (err) {}

    if (req.params.file.toLowerCase() != "clientsettings.sav") {
        return res.status(404).json({
            "error": "file not found"
        });
    }

    const memory = functions.GetVersionInfo(req);

    var currentBuildID = memory.CL;

    let file;
    if (process.env.LOCALAPPDATA) file = path.join(process.env.LOCALAPPDATA, "LawinServer", "ClientSettings", `ClientSettings-${currentBuildID}.Sav`);
    else file = path.join(__dirname, "..", "ClientSettings", `ClientSettings-${currentBuildID}.Sav`);

    fs.writeFileSync(file, req.rawBody, 'latin1');
    res.status(204).end();
})

module.exports = express;
