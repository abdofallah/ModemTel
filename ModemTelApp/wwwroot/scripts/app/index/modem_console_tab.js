/** Global Variables & State **/

let CurrentConsoleIMEI = null;
let consoleLoadId = 0;
let isLoadingConsoleLogs = false;
let consolePendingLogs = [];
let consoleRange = null;
let consoleLineLimit = 100;
let consoleOlderCursor = null;
let consoleNewestTimestamp = null;
const consoleLogIds = new Set();
let isSendingConsoleCommand = false;
let ConsoleCommandHistory = [];
let consoleHistoryIndex = 0;
let consoleUssdPhase = "none";
let consoleUssdReplyCount = 0;

/** Constants **/

const ConsoleCommandTimeoutMs = 90000;
const ConsoleHistoryLimit = 50;
const UssdPhases = { None: "none", Waiting: "waiting", Answer: "answer", Check: "check" };
const ConsoleUssdHints = {
	none: "",
	waiting: "Waiting for the network's reply. You can only cancel the USSD session now. AT commands still work.",
	check: "A balance check is using this modem now. USSD codes are blocked until it ends.",
	answer: "The network is waiting for your answer. Send it as a USSD code, for example 1.",
};
const ConsoleCommandPlaceholders = { at: "AT+CSQ", ussd: "*100#" };

/** Element Selectors **/

const modemConsolePane = $("#modemConsolePane");
const consoleRangeSelect = modemConsolePane.find("#consoleRangeSelect");
const consoleMaxLogsSelect = modemConsolePane.find("#consoleMaxLogsSelect");
const consoleFollowCheck = modemConsolePane.find("#consoleFollowCheck");
const consoleStatus = modemConsolePane.find("#consoleStatus");
const consoleReloadButton = modemConsolePane.find("#consoleReloadButton");
const consoleCustomRange = modemConsolePane.find("#consoleCustomRange");
const consoleFromInput = modemConsolePane.find("#consoleFromInput");
const consoleToInput = modemConsolePane.find("#consoleToInput");
const consoleOutput = modemConsolePane.find("#consoleOutput");
const consoleLines = modemConsolePane.find("#consoleLines");
const consoleOlderButton = modemConsolePane.find("#consoleOlderButton");
const consoleCommandForm = modemConsolePane.find("#consoleCommandForm");
const consoleCommandType = modemConsolePane.find("#consoleCommandType");
const consoleCommandInput = modemConsolePane.find("#consoleCommandInput");
const consoleSendButton = modemConsolePane.find("#consoleSendButton");
const consoleCancelUssdButton = modemConsolePane.find("#consoleCancelUssdButton");
const consoleUssdHint = modemConsolePane.find("#consoleUssdHint");
const consoleNote = modemConsolePane.find("#consoleNote");

/** API Functions **/

function FetchModemLogsFromAPI(imei, request) {
	return sendDashboardRequest("POST", `/app/modems/${encodeURIComponent(imei)}/logs`, request);
}

function SendModemCommandToAPI(imei, command) {
	return sendDashboardRequest("POST", `/app/modems/${encodeURIComponent(imei)}/command/send`, command, ConsoleCommandTimeoutMs);
}

function CancelModemUssdToAPI(imei) {
	return sendDashboardRequest("POST", `/app/modems/${encodeURIComponent(imei)}/command/cancelussd`);
}

/** Functions **/

// Period
function isConsoleCustomRange() {
	return consoleRangeSelect.val() === "custom";
}

function isConsoleFollowing() {
	return consoleFollowCheck.prop("checked") && !isConsoleCustomRange();
}

function getConsoleRange() {
	if (!isConsoleCustomRange()) {
		setFieldError(consoleToInput, null);
		return { since: new Date(Date.now() - Number(consoleRangeSelect.val()) * 3600000).toISOString(), until: null };
	}
	const from = new Date(consoleFromInput.val());
	const to = new Date(consoleToInput.val());
	if (Number.isNaN(from.getTime()) || Number.isNaN(to.getTime())) {
		setFieldError(consoleToInput, "Choose both dates.");
		return null;
	}
	if (to <= from) {
		setFieldError(consoleToInput, "The end must be after the start.");
		return null;
	}
	setFieldError(consoleToInput, null);
	return { since: from.toISOString(), until: to.toISOString() };
}

function toDateTimeInputValue(date) {
	return new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
}

function toggleConsoleCustomRange() {
	consoleCustomRange.prop("hidden", !isConsoleCustomRange());
	consoleFollowCheck.prop("disabled", isConsoleCustomRange());
	if (isConsoleCustomRange() && !consoleFromInput.val()) {
		consoleFromInput.val(toDateTimeInputValue(new Date(Date.now() - 86400000)));
		consoleToInput.val(toDateTimeInputValue(new Date()));
	}
}

// Logs
function createLogElement(log) {
	const date = parseDate(log.timestamp);
	const text = log.relatedCommand && log.relatedCommand !== log.message ? `[${log.relatedCommand}] ${log.message}` : log.message;
	return $("<div>", { class: "mt-log" })
		.attr("data-type", log.type)
		.attr("data-log-id", log.id)
		.append($("<span>", { class: "mt-log-time" }).text(date === null ? "" : LogTimeFormat.format(date)))
		.append($("<span>", { class: "mt-log-text", dir: "auto" }).text(text));
}

function takeNewConsoleLogs(logs) {
	return logs.filter((log) => {
		if (consoleLogIds.has(log.id)) return false;
		consoleLogIds.add(log.id);
		return true;
	});
}

function setConsoleOlderCursor(cursor) {
	consoleOlderCursor = cursor;
	consoleOlderButton.prop("hidden", cursor === null);
}

function clearConsoleLogs() {
	consoleLogIds.clear();
	consoleNewestTimestamp = null;
	consoleLineLimit = Number(consoleMaxLogsSelect.val());
	setConsoleOlderCursor(null);
	consoleLines.empty();
}

function trimConsoleLogs() {
	const entries = consoleLines.children(".mt-log");
	if (entries.length <= consoleLineLimit) return;
	const removed = entries.slice(0, entries.length - consoleLineLimit);
	removed.each((index, element) => {
		consoleLogIds.delete(element.dataset.logId);
	});
	removed.remove();
	setConsoleOlderCursor(null);
}

function appendConsoleLogs(logs) {
	const newLogs = takeNewConsoleLogs(logs);
	if (newLogs.length === 0) return;
	const output = consoleOutput[0];
	const isAtBottom = output.scrollHeight - output.scrollTop - output.clientHeight < 40;
	consoleLines.children(":not(.mt-log)").remove();
	consoleLines.append(newLogs.map(createLogElement));
	consoleNewestTimestamp = newLogs.at(-1).timestamp;
	trimConsoleLogs();
	if (isAtBottom) output.scrollTop = output.scrollHeight;
}

async function loadConsoleLogs() {
	if (CurrentConsoleIMEI === null) return;
	const range = getConsoleRange();
	if (range === null) return;

	const loadId = ++consoleLoadId;
	consoleRange = range;
	isLoadingConsoleLogs = true;
	consolePendingLogs = [];
	updateConsoleStatus();
	clearConsoleLogs();
	consoleLines.html(skeletonHtml(6));

	try {
		const logs = await FetchModemLogsFromAPI(CurrentConsoleIMEI, { ...range, maxLogs: consoleLineLimit });
		if (loadId !== consoleLoadId) return;
		consoleLines.empty();
		appendConsoleLogs([...logs.items.reverse(), ...consolePendingLogs]);
		setConsoleOlderCursor(logs.nextCursor);
		if (consoleLogIds.size === 0) {
			consoleLines.html(stateHtml({ icon: "console", title: "No log lines in this period", text: isConsoleFollowing() ? "New lines appear here as they happen." : "Choose another period." }));
		}
		consoleOutput[0].scrollTop = consoleOutput[0].scrollHeight;
	} catch (error) {
		if (loadId !== consoleLoadId) return;
		consoleLines.html(errorStateHtml("The log could not be loaded", error));
	} finally {
		if (loadId === consoleLoadId) {
			isLoadingConsoleLogs = false;
			consolePendingLogs = [];
			updateConsoleStatus();
		}
	}
}

async function loadOlderConsoleLogs() {
	const loadId = consoleLoadId;
	setButtonBusy(consoleOlderButton, true);
	try {
		const logs = await FetchModemLogsFromAPI(CurrentConsoleIMEI, { ...consoleRange, maxLogs: Number(consoleMaxLogsSelect.val()), cursor: consoleOlderCursor });
		if (loadId !== consoleLoadId) return;
		const output = consoleOutput[0];
		const heightBefore = output.scrollHeight;
		const olderLogs = takeNewConsoleLogs(logs.items.reverse());
		consoleLineLimit += olderLogs.length;
		consoleLines.prepend(olderLogs.map(createLogElement));
		setConsoleOlderCursor(logs.nextCursor);
		output.scrollTop += output.scrollHeight - heightBefore;
	} catch (error) {
		if (loadId === consoleLoadId) showError("Older lines could not be loaded.", error);
	} finally {
		setButtonBusy(consoleOlderButton, false);
	}
}

async function catchUpConsoleLogs() {
	if (CurrentConsoleIMEI === null || isLoadingConsoleLogs || isConsoleCustomRange()) return;
	if (consoleNewestTimestamp === null) {
		loadConsoleLogs();
		return;
	}
	const loadId = consoleLoadId;
	try {
		const logs = await FetchModemLogsFromAPI(CurrentConsoleIMEI, { since: consoleNewestTimestamp, until: null, maxLogs: Number(consoleMaxLogsSelect.val()) });
		if (loadId !== consoleLoadId) return;
		if (logs.nextCursor !== null) {
			loadConsoleLogs();
			return;
		}
		appendConsoleLogs(logs.items.reverse());
	} catch (error) {
		if (loadId === consoleLoadId) setConsoleNote(`New lines could not be loaded. ${error.message}`, true);
	}
}

function addLiveConsoleLog(data) {
	if (data.imei !== CurrentConsoleIMEI || !isConsoleFollowing()) return;
	if (isLoadingConsoleLogs) {
		consolePendingLogs.push(data.log);
		return;
	}
	appendConsoleLogs([data.log]);
}
function updateConsoleStatus() {
	let text = "Live updates are off";
	if (isLoadingConsoleLogs) {
		text = "Loading";
	} else if (isConsoleCustomRange()) {
		text = "Showing past lines";
	} else if (isConsoleFollowing()) {
		text = isLiveOnline ? "Showing new lines as they happen" : "Paused until the connection is back";
	}
	if (consoleStatus.text() !== text) consoleStatus.text(text);
}

// Commands
function setConsoleNote(text, isError = false) {
	consoleNote.toggleClass("is-error", isError).text(text);
}

function getConsoleUssdPhase(modem) {
	if (isPlanCheckRunningOnModem(CurrentConsoleIMEI)) return UssdPhases.Check;
	if (modem?.isUSSDReplyExpected) return UssdPhases.Answer;
	return modem?.isUSSDSessionActive ? UssdPhases.Waiting : UssdPhases.None;
}

function isConsoleUssdBlocked() {
	return [UssdPhases.Waiting, UssdPhases.Check].includes(consoleUssdPhase) && consoleCommandType.val() === "ussd";
}

function updateConsoleUssdPhase(modem) {
	const phase = getConsoleUssdPhase(modem);
	if (phase === consoleUssdPhase) return;
	consoleUssdPhase = phase;
	if (phase === UssdPhases.Answer && consoleCommandInput.val() === "") consoleCommandType.val("ussd");
	consoleUssdHint.text(ConsoleUssdHints[phase]);
}

function getConsoleCommandPlaceholder(isReady) {
	if (!isReady) return "The modem is not ready";
	if (consoleUssdPhase === UssdPhases.Answer && consoleCommandType.val() === "ussd") return "Your answer, for example 1";
	return ConsoleCommandPlaceholders[consoleCommandType.val()];
}

function updateConsoleCommandState() {
	const modem = findModem(CurrentConsoleIMEI);
	const isReady = modem?.state === ModemStateEnum.Ready;
	updateConsoleUssdPhase(modem);
	consoleCommandInput.prop("disabled", !isReady).attr("placeholder", getConsoleCommandPlaceholder(isReady));
	if (!isSendingConsoleCommand) consoleSendButton.prop("disabled", !isReady || isConsoleUssdBlocked());
	consoleCancelUssdButton.prop("hidden", [UssdPhases.None, UssdPhases.Check].includes(consoleUssdPhase));
}

function showConsoleUssdReply(data) {
	if (data.imei !== CurrentConsoleIMEI) return;
	consoleUssdReplyCount++;
	setConsoleNote(data.message);
}

function showConsoleCommandResult(type, lines) {
	if (type === "ussd") {
		if (!isLiveOnline) setConsoleNote("Sent. The reply appears in the log when the connection is back.");
		return;
	}
	if (!isConsoleFollowing() || !isLiveOnline) setConsoleNote((lines ?? []).join("\n") || "The modem accepted the command.");
}
function rememberConsoleCommand(command) {
	if (ConsoleCommandHistory.at(-1) !== command) ConsoleCommandHistory.push(command);
	ConsoleCommandHistory = ConsoleCommandHistory.slice(-ConsoleHistoryLimit);
	consoleHistoryIndex = ConsoleCommandHistory.length;
}

function showConsoleHistoryCommand(step) {
	consoleHistoryIndex = Math.min(Math.max(consoleHistoryIndex + step, 0), ConsoleCommandHistory.length);
	consoleCommandInput.val(ConsoleCommandHistory[consoleHistoryIndex] ?? "");
}

async function sendConsoleCommand() {
	const command = consoleCommandInput.val().trim();
	const imei = CurrentConsoleIMEI;
	const type = consoleCommandType.val();
	const replyCount = consoleUssdReplyCount;
	if (command === "" || isSendingConsoleCommand || isConsoleUssdBlocked()) return;

	isSendingConsoleCommand = true;
	setButtonBusy(consoleSendButton, true);
	setConsoleNote("");
	rememberConsoleCommand(command);
	try {
		const lines = await SendModemCommandToAPI(imei, { type: type, command: command });
		if (imei !== CurrentConsoleIMEI) return;
		consoleCommandInput.val("");
		if (replyCount === consoleUssdReplyCount) showConsoleCommandResult(type, lines);
	} catch (error) {
		if (imei !== CurrentConsoleIMEI) return;
		setConsoleNote([error.message, ...(Array.isArray(error.data) ? error.data : [])].join("\n"), true);
	} finally {
		isSendingConsoleCommand = false;
		setButtonBusy(consoleSendButton, false);
		updateConsoleCommandState();
		if (imei === CurrentConsoleIMEI) consoleCommandInput.trigger("focus");
	}
}

async function cancelConsoleUssd() {
	setButtonBusy(consoleCancelUssdButton, true);
	try {
		await CancelModemUssdToAPI(CurrentConsoleIMEI);
		setConsoleNote("USSD session canceled.");
	} catch (error) {
		setConsoleNote(error.message, true);
	} finally {
		setButtonBusy(consoleCancelUssdButton, false);
	}
}

// Open and Close
function subscribeConsoleLogs() {
	if (CurrentConsoleIMEI !== null) sendLiveMessage({ type: "logs.subscribe", imei: CurrentConsoleIMEI });
}

function openModemConsole(imei) {
	if (CurrentConsoleIMEI !== imei) {
		closeModemConsole();
		CurrentConsoleIMEI = imei;
		setConsoleNote("");
		subscribeConsoleLogs();
		loadConsoleLogs();
	}
	updateConsoleCommandState();
	updateConsoleStatus();
}

function closeModemConsole() {
	if (CurrentConsoleIMEI === null) return;
	sendLiveMessage({ type: "logs.unsubscribe", imei: CurrentConsoleIMEI });
	CurrentConsoleIMEI = null;
	consoleLoadId++;
	isLoadingConsoleLogs = false;
}

function bindConsoleSettings() {
	consoleRangeSelect.on("change", () => {
		toggleConsoleCustomRange();
		loadConsoleLogs();
	});
	consoleMaxLogsSelect.on("change", loadConsoleLogs);
	consoleFromInput.on("change", loadConsoleLogs);
	consoleToInput.on("change", loadConsoleLogs);
	consoleReloadButton.on("click", loadConsoleLogs);
	consoleFollowCheck.on("change", () => {
		updateConsoleStatus();
		if (isConsoleFollowing()) catchUpConsoleLogs();
	});
	consoleOlderButton.on("click", loadOlderConsoleLogs);
	consoleOutput.on("click", '[data-action="retry"]', loadConsoleLogs);
}

function bindConsoleCommands() {
	consoleCommandForm.on("submit", (event) => {
		event.preventDefault();
		sendConsoleCommand();
	});
	consoleCommandInput.on("keydown", (event) => {
		if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
		event.preventDefault();
		showConsoleHistoryCommand(event.key === "ArrowUp" ? -1 : 1);
	});
	consoleCommandType.on("change", updateConsoleCommandState);
	consoleCancelUssdButton.on("click", cancelConsoleUssd);
}

function bindConsoleLiveUpdates() {
	$(document).on("live:hello", () => {
		subscribeConsoleLogs();
		catchUpConsoleLogs();
	});
	$(document).on("live:state", updateConsoleStatus);
	$(document).on("live:modem.log", (event, data) => addLiveConsoleLog(data));
	$(document).on("live:modem.ussd", (event, data) => showConsoleUssdReply(data));
	$(document).on("data:modems data:plans", () => {
		if (CurrentConsoleIMEI !== null) updateConsoleCommandState();
	});
}

/** Init **/

function initModemConsoleTab() {
	bindConsoleSettings();
	bindConsoleCommands();
	bindConsoleLiveUpdates();
}
