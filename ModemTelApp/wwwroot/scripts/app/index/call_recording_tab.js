/** Global Variables & State **/

let CurrentRecording = null;
let RecordingSound = null;
let IsDeletingRecording = false;
const MutedRecordingSides = new Set();

/** Constants **/

const RecordingSides = ["remote", "app"];
const RecordingStatusTexts = {
	Recording: "This call is being recorded.",
	Failed: "This call could not be recorded.",
	Deleted: "The recording was deleted.",
};

/** Element Selectors **/

const callRecording = callDetails.find("#callRecording");
const recordingInfo = callRecording.find("#recordingInfo");
const recordingMessage = callRecording.find("#recordingMessage");
const recordingPlayer = callRecording.find("#recordingPlayer");
const recordingAudio = callRecording.find("#recordingAudio");
const downloadRecordingLink = callRecording.find("#downloadRecordingLink");
const deleteRecordingButton = callRecording.find("#deleteRecordingButton");
const recordingFileControls = recordingPlayer.find("#recordingAudio, #downloadRecordingLink, .mt-stack");

/** API Functions **/

function getRecordingUrl(id, action = "") {
	return `/app/recordings/${encodeURIComponent(id)}${action}`;
}

function FetchRecordingFromAPI(id) {
	return sendDashboardRequest("GET", getRecordingUrl(id));
}

function DeleteRecordingToAPI(id) {
	return sendDashboardRequest("DELETE", getRecordingUrl(id));
}

/** Functions **/

function recordingBadgeHtml(recording) {
	if (recording?.status === "Recording") return badgeHtml("Recording", "danger");
	if (recording?.status !== "Ready") return "";
	return recording.isComplete ? badgeHtml("Recorded") : badgeHtml("Partly recorded", "warning");
}

function renderRecordingMute(side) {
	const isMuted = MutedRecordingSides.has(side);
	const button = callRecording.find(`[data-recording-mute="${side}"]`);
	button.attr("aria-pressed", isMuted);
	setHtml(button, `${iconHtml(isMuted ? "sound-off" : "sound")} ${isMuted ? "Muted" : "Mute"}`);
	if (RecordingSound !== null) RecordingSound.sides[side].gain.value = isMuted ? 0 : 1;
}

function toggleRecordingMute(side) {
	if (!MutedRecordingSides.delete(side)) MutedRecordingSides.add(side);
	renderRecordingMute(side);
}

function openRecordingSound() {
	if (RecordingSound === null) {
		const context = new AudioContext();
		const splitter = context.createChannelSplitter(RecordingSides.length);
		const sides = {};
		context.createMediaElementSource(recordingAudio[0]).connect(splitter);
		RecordingSides.forEach((side, index) => {
			sides[side] = context.createGain();
			splitter.connect(sides[side], index);
			sides[side].connect(context.destination);
		});
		RecordingSound = { context, sides };
		RecordingSides.forEach(renderRecordingMute);
	}
	RecordingSound.context.resume().catch(() => null);
}

function closeRecordingFile() {
	recordingAudio[0].pause();
	if (!recordingAudio.attr("src")) return;
	recordingAudio.removeAttr("src");
	recordingAudio[0].load();
}

function getRecordingMessageHtml(recording) {
	if (recording.status === "Ready" && recording.isFileMissing) return noticeHtml("danger", "warning", "The file of this recording is missing, so it cannot be played.");
	if (recording.status === "Ready" && recording.hasPlaybackError) return noticeHtml("danger", "warning", "The recording could not be played. The file may be missing.");
	const reason = recording.message ? ` ${escapeHtml(toSentence(recording.message))}` : "";
	if (recording.status === "Ready") return recording.isComplete ? "" : noticeHtml("warning", "warning", `This recording ends early.${reason}`);
	const text = RecordingStatusTexts[recording.status] ?? "The recording is not available.";
	return recording.status === "Failed" ? noticeHtml("warning", "warning", `${text}${reason}`) : `<span class="mt-soft">${text}</span>`;
}

function getRecordingInfo(recording) {
	if (recording.status !== "Ready") return "";
	const deletion = recording.deletesAt ? `, deleted ${formatDateTime(recording.deletesAt)}` : "";
	return `${formatDuration(recording.durationSeconds)}, ${formatPlanBytes(recording.sizeBytes)}${deletion}`;
}

function renderCallRecording() {
	callRecording.prop("hidden", CurrentRecording === null);
	if (CurrentRecording === null) return;
	recordingInfo.text(getRecordingInfo(CurrentRecording));
	setHtml(recordingMessage, getRecordingMessageHtml(CurrentRecording));
	const hadFocus = recordingPlayer[0].contains(document.activeElement);
	recordingPlayer.prop("hidden", CurrentRecording.status !== "Ready");
	recordingFileControls.prop("hidden", CurrentRecording.isFileMissing === true);
	if (hadFocus && CurrentRecording.status !== "Ready") callDetails.trigger("focus");
}

async function loadRecordingReason(id) {
	try {
		const recording = await FetchRecordingFromAPI(id);
		if (id === CurrentRecording?.id) setCallRecording(recording);
	} catch {
		renderCallRecording();
	}
}

function setCallRecording(recording) {
	const isSame = recording !== null && recording.id === CurrentRecording?.id && recording.status === CurrentRecording.status;
	CurrentRecording = isSame ? { ...CurrentRecording, ...recording } : recording;
	if (!isSame) {
		closeRecordingFile();
		if (recording?.status === "Ready" && !recording.isFileMissing) {
			recordingAudio.attr("src", getRecordingUrl(recording.id, "/file"));
			downloadRecordingLink.attr("href", getRecordingUrl(recording.id, "/download"));
		}
	}
	renderCallRecording();
	const needsReason = recording?.status === "Failed" || (recording?.status === "Ready" && !recording.isComplete);
	if (needsReason && CurrentRecording.message === undefined) loadRecordingReason(recording.id);
}

function showRecordingError() {
	if (CurrentRecording?.status !== "Ready" || !recordingAudio.attr("src")) return;
	CurrentRecording.hasPlaybackError = true;
	renderCallRecording();
}

async function deleteRecording() {
	const id = CurrentRecording?.id;
	if (!id || IsDeletingRecording) return;
	const isConfirmed = await new BootstrapConfirmDialog({
		title: "Delete this recording?",
		message: "The sound is deleted for good. The call stays in the history.",
		confirmText: "Delete",
		confirmButtonClass: "btn-danger",
	}).show();
	if (!isConfirmed) return;

	IsDeletingRecording = true;
	setButtonBusy(deleteRecordingButton, true);
	try {
		await DeleteRecordingToAPI(id);
		showSuccess("Recording deleted.");
		if (id === CurrentRecording?.id) setCallRecording({ ...CurrentRecording, status: "Deleted" });
		refreshCallsSoon();
	} catch (error) {
		showError("The recording could not be deleted.", error);
	} finally {
		IsDeletingRecording = false;
		setButtonBusy(deleteRecordingButton, false);
		if (id === CurrentRecording?.id) (CurrentRecording.status === "Ready" ? deleteRecordingButton : callDetails).trigger("focus");
	}
}

function resetCallRecording() {
	MutedRecordingSides.clear();
	RecordingSides.forEach(renderRecordingMute);
	setCallRecording(null);
}

function bindCallRecording() {
	recordingAudio.on("play", openRecordingSound);
	recordingAudio.on("error", showRecordingError);
	callRecording.on("click", "[data-recording-mute]", (event) => toggleRecordingMute(event.currentTarget.dataset.recordingMute));
	deleteRecordingButton.on("click", deleteRecording);
	callDetails.on("hide.bs.offcanvas", resetCallRecording);
	$(document).on("live:recording.updated", (event, recording) => {
		if (recording.callId === CurrentCallId) setCallRecording({ ...recording, isFileMissing: recording.id === CurrentRecording?.id && CurrentRecording.isFileMissing === true });
		refreshCallsSoon();
	});
}

/** Init **/

function initCallRecordingTab() {
	RecordingSides.forEach(renderRecordingMute);
	bindCallRecording();
}
