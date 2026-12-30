/** Global Variables & State **/

let liveSocket = null;
let liveRetryCount = 0;
let liveRetryTask = null;
let isLiveOnline = false;
let isLiveStopped = false;

/** Constants **/

const LiveMaxRetryDelayMs = 30000;
const LiveCloseCodes = { SessionLost: 4401, NotAdmin: 4403 };

/** Element Selectors **/

const connectionStatus = $("#connectionStatus");
const offlineBanner = $("#offlineBanner");
const offlineBannerText = $("#offlineBannerText");

/** Functions **/

function setLiveState(isOnline, bannerText = "Connection to ModemTel lost. Reconnecting. What you see may be out of date.") {
	isLiveOnline = isOnline;
	connectionStatus.attr("data-state", isOnline ? "online" : "offline").text(isOnline ? "Live" : "Offline");
	offlineBanner.prop("hidden", isOnline);
	if (offlineBannerText.text() !== bannerText) offlineBannerText.text(bannerText);
	$(document).trigger("live:state", [isOnline]);
}

function connectLiveUpdates() {
	if (isLiveStopped || liveSocket !== null) return;
	clearTimeout(liveRetryTask);

	const protocol = window.location.protocol === "https:" ? "wss:" : "ws:";
	const socket = new WebSocket(`${protocol}//${window.location.host}/app/live`);
	liveSocket = socket;
	socket.onmessage = handleLiveMessage;
	socket.onclose = handleLiveClose;
}

function handleLiveMessage(event) {
	let message = null;
	try {
		message = JSON.parse(event.data);
	} catch {
		return;
	}

	if (message.type === "hello") {
		liveRetryCount = 0;
		setLiveState(true);
	}
	$(document).trigger(`live:${message.type}`, [message.data]);
}

function handleLiveClose(event) {
	if (event.target !== liveSocket) return;
	liveSocket = null;

	if (event.code === LiveCloseCodes.SessionLost) {
		isLiveStopped = true;
		goToSignIn();
		return;
	}
	if (event.code === LiveCloseCodes.NotAdmin) {
		isLiveStopped = true;
		setLiveState(false, "This account cannot receive live updates. Reload the page to see changes.");
		return;
	}

	setLiveState(false);
	const delay = Math.min(1000 * 2 ** liveRetryCount, LiveMaxRetryDelayMs);
	liveRetryCount++;
	liveRetryTask = setTimeout(connectLiveUpdates, delay + Math.random() * 500);
}

function sendLiveMessage(message) {
	if (liveSocket?.readyState !== WebSocket.OPEN) return false;
	liveSocket.send(JSON.stringify(message));
	return true;
}

function bindLiveConnectionEvents() {
	window.addEventListener("online", () => {
		liveRetryCount = 0;
		connectLiveUpdates();
	});
}

/** Init **/

function initLiveUpdates() {
	bindLiveConnectionEvents();
	connectLiveUpdates();
}
