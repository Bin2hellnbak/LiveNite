const functions = require("./functions.js");

// Send each matchmaking step a moment apart, like the real service. From 5.41 the game
// rejects the whole sequence when every step arrives at once.
module.exports = (ws) => {
const id = () => functions.MakeID().replace(/-/g, "");
const ticketId = id(), matchId = id(), sessionId = id();
const steps = [
[0, { payload: { state: "Connecting" }, name: "StatusUpdate" }],
[400, { payload: { totalPlayers: 1, connectedPlayers: 1, state: "Waiting" }, name: "StatusUpdate" }],
[800, { payload: { ticketId, queuedPlayers: 0, estimatedWaitSec: 0, status: {}, state: "Queued" }, name: "StatusUpdate" }],
[1600, { payload: { matchId, state: "SessionAssignment" }, name: "StatusUpdate" }],
[2400, { payload: { matchId, sessionId, joinDelaySec: 1 }, name: "Play" }]
];
// After Play the service ends the connection normally. From 5.41 the game treats any other
// ending as a failed match search.
for (const [delay, message] of steps) setTimeout(() => {
if (ws.readyState !== 1) return;
ws.send(JSON.stringify(message));
if (message.name === "Play") ws.close(1000);
}, delay);
};
