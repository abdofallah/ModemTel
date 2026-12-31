/** Global Variables & State **/

let CurrentListener = null;
let CurrentListenState = null;
let listenMessage = null;
const MutedListenSides = new Set();

/** Constants **/

const ListenLowestDecibels = -55;

/** Element Selectors **/

const callListen = callDetails.find("#callListen");
const startListenButton = callListen.find("#startListenButton");
const stopListenButton = callListen.find("#stopListenButton");
const listenStateText = callListen.find("#listenStateText");
const listenTime = callListen.find("#listenTime");
const listenControls = callListen.find("#listenControls");
const listenVolumeInput = callListen.find("#listenVolumeInput");

/** Functions **/

function getListenSampleRate(id) {
	const modem = ModemsList?.find((current) => current.currentCall?.callId === id);
	return modem?.currentCall.audioSampleRate ?? 16000;
}

function setListenLevel(side, level) {
	const decibels = level > 0 ? 20 * Math.log10(level) : ListenLowestDecibels;
	const percent = Math.min(100, Math.max(0, (1 - decibels / ListenLowestDecibels) * 100));
	callListen.find(`[data-listen-level="${side}"]`).css("width", `${percent}%`);
}

function renderListenMute(side) {
	const isMuted = MutedListenSides.has(side);
	const button = callListen.find(`[data-listen-mute="${side}"]`);
	button.attr("aria-pressed", isMuted);
	setHtml(button, `${iconHtml(isMuted ? "sound-off" : "sound")} ${isMuted ? "Muted" : "Mute"}`);
}

function renderCallListen() {
	const isActive = CurrentListener !== null;
	const canListen = CurrentListenState === "Available";
	callListen.prop("hidden", !isActive && !canListen && listenMessage === null);
	startListenButton.prop("hidden", isActive || !canListen);
	stopListenButton.prop("hidden", !isActive);
	listenControls.prop("hidden", !isActive);
	listenTime.prop("hidden", !CurrentListener?.hasStarted);
	const text = isActive ? (CurrentListener.hasStarted ? "Listening" : "Connecting") : (listenMessage ?? "Hear both sides of this call.");
	if (listenStateText.text() !== text) listenStateText.text(text);
}

function setCallListenState(state) {
	CurrentListenState = state;
	renderCallListen();
}

function handleListenStart() {
	setHtml(listenTime, sinceHtml(new Date().toISOString()));
	renderCallListen();
}

function handleListenStop(reason) {
	const hadFocus = callListen[0].contains(document.activeElement);
	CurrentListener = null;
	listenMessage = reason;
	ListenSides.forEach((side) => setListenLevel(side, 0));
	renderCallListen();
	if (!hadFocus) return;
	if (startListenButton.prop("hidden")) callDetails.trigger("focus");
	else startListenButton.trigger("focus");
}

function stopListening() {
	CurrentListener?.stop();
}

function resetCallListen() {
	stopListening();
	listenMessage = null;
	MutedListenSides.clear();
	ListenSides.forEach(renderListenMute);
	setCallListenState(null);
}

function startListening(id) {
	if (CurrentListener?.callId === id) return;
	if (CurrentCallId !== id) showCallDetails(id);
	stopListening();
	listenMessage = null;
	CurrentListener = new CallListener({ callId: id, sampleRate: getListenSampleRate(id), onStart: handleListenStart, onLevel: setListenLevel, onStop: handleListenStop });
	CurrentListener.start();
	CurrentListener.setVolume(listenVolumeInput.val() / 100);
	ListenSides.forEach((side) => CurrentListener.setMuted(side, MutedListenSides.has(side)));
	renderCallListen();
	focusStopListening();
}

function toggleListenMute(side) {
	if (!MutedListenSides.delete(side)) MutedListenSides.add(side);
	CurrentListener?.setMuted(side, MutedListenSides.has(side));
	renderListenMute(side);
}

function focusStopListening() {
	if (CurrentListener !== null) stopListenButton.trigger("focus");
}

function bindCallListen() {
	$(document).on("click", "[data-listen-call]", (event) => startListening(event.currentTarget.dataset.listenCall));
	startListenButton.on("click", () => startListening(CurrentCallId));
	stopListenButton.on("click", stopListening);
	callListen.on("click", "[data-listen-mute]", (event) => toggleListenMute(event.currentTarget.dataset.listenMute));
	listenVolumeInput.on("input", () => CurrentListener?.setVolume(listenVolumeInput.val() / 100));
	callDetails.on("shown.bs.offcanvas", focusStopListening);
	callDetails.on("hide.bs.offcanvas", resetCallListen);
	window.addEventListener("hashchange", hideCallsPage);
	window.addEventListener("pagehide", stopListening);
}

/** Init **/

function initCallListenTab() {
	ListenSides.forEach(renderListenMute);
	bindCallListen();
}
