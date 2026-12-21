const Express = require("express");
const express = Express.Router();
// Lasts for the session.
const privacy = require("./../responses/privacy.json");

express.get("/fortnite/api/game/v2/privacy/account/:accountId", async (req, res) => {
    privacy.accountId = req.params.accountId;

    res.json(privacy);
})

express.post("/fortnite/api/game/v2/privacy/account/:accountId", async (req, res) => {
    privacy.accountId = req.params.accountId;
    privacy.optOutOfPublicLeaderboards = req.body.optOutOfPublicLeaderboards;

    res.json(privacy);
    res.end();
})

module.exports = express;