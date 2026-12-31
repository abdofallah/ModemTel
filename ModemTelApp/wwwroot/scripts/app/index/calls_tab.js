/** Global Variables & State **/

let CurrentCallId = null;
let CallsHistory = null;

/** Constants **/

const CallResultFilters = {
	answered: { label: "Answered", statuses: [], isAnswered: true },
	active: { label: "Active now", statuses: ["Queued", "RingingIncoming", "RingingOutgoing", "CallInProgress"] },
	missed: { label: "Missed", statuses: ["MissedCallIncoming"] },
	notAnswered: { label: "Not answered", statuses: ["NoAnswerOutgoing", "CallEndedByCaller", "CallEndedByCallee"], isAnswered: false },
	busy: { label: "Busy", statuses: ["BusyOutgoing"] },
	canceled: { label: "Canceled", statuses: ["Canceled"] },
	failed: { label: "Failed", statuses: ["Failed"] },
	interrupted: { label: "Interrupted", statuses: ["Unknown"] },
};

const reloadCallsSoon = debounce(() => CallsHistory.load(), 350);
const refreshCallsSoon = debounce(refreshCallsPage, 800);

/** Element Selectors **/

const callsPage = $("#callsPage");
const callFilters = callsPage.find("#callFilters");
const callSearchInput = callsPage.find("#callSearchInput");
const callNumberSelect = callsPage.find("#callNumberSelect");
const callDirectionSelect = callsPage.find("#callDirectionSelect");
const callStatusSelect = callsPage.find("#callStatusSelect");
const callFromInput = callsPage.find("#callFromInput");
const callToInput = callsPage.find("#callToInput");
const callStats = callsPage.find("#callStats");
const callsList = callsPage.find("#callsList");
const callsPager = callsPage.find("#callsPager");
const callDetails = $("#callDetails");
const callDetailsBody = callDetails.find("#callDetailsBody");

/** API Functions **/

function FetchCallDetailsFromAPI(id) {
	return sendDashboardRequest("GET", `/app/calls/${encodeURIComponent(id)}`);
}

/** Functions **/

function getHistoryNumberTitle(item) {
	return item.phoneNumberName || (item.direction === "Inbound" ? item.to : item.from) || "Deleted number";
}

function getHistoryNumberOptions() {
	return [{ value: "", label: "All" }, ...(PhoneNumbersList ?? []).map((phoneNumber) => ({ value: phoneNumber.id, label: `${getPhoneNumberTitle(phoneNumber)} (${formatPhoneNumber(phoneNumber)})` }))];
}

function getHistoryDateRange(fromInput, toInput) {
	const isValid = !fromInput.val() || !toInput.val() || fromInput.val() <= toInput.val();
	setFieldError(toInput, isValid ? null : "Must not be before the start.");
	return isValid ? getDateFilterRange(fromInput.val(), toInput.val()) : null;
}

function directionHtml(item) {
	return item.direction === "Inbound" ? `${iconHtml("incoming")} Incoming` : `${iconHtml("outgoing")} Outgoing`;
}

function historyStatHtml(label, value) {
	return `<div class="mt-stat"><dt>${escapeHtml(label)}</dt><dd>${escapeHtml(value)}</dd></div>`;
}

function getCallFilters() {
	const range = getHistoryDateRange(callFromInput, callToInput);
	if (range === null) return null;
	const result = CallResultFilters[callStatusSelect.val()];
	return {
		search: callSearchInput.val().trim(),
		phoneNumberId: callNumberSelect.val(),
		direction: callDirectionSelect.val(),
		status: result?.statuses ?? [],
		answered: result?.isAnswered ?? "",
		...range,
	};
}

function createCallRowHtml(call) {
	return `
		<tr data-open>
			<td data-lead><div>
				<button type="button" class="mt-cell-main mt-num" data-open-trigger data-call-id="${escapeHtml(call.id)}" data-key="${escapeHtml(call.id)}">${escapeHtml(getRemoteNumberLabel(call))}</button>
				<span class="mt-cell-sub">${directionHtml(call)}</span>
			</div></td>
			<td data-label="Result"><div class="mt-chips">${callStatusBadgeHtml(call)}${recordingBadgeHtml(call.recording)}${listenButtonHtml(call.id, call.listenState)}</div></td>
			<td data-label="Your number"><div><span class="mt-break">${escapeHtml(getHistoryNumberTitle(call))}</span></div></td>
			<td data-label="Started" class="mt-cell-nowrap">${escapeHtml(formatListTime(call.startTime))}</td>
			<td data-label="Talk time" class="mt-num">${call.isActive && call.answeredTime ? sinceHtml(call.answeredTime) : call.isAnswered ? formatDuration(call.durationSeconds) : "-"}</td>
		</tr>`;
}

function createCallsTableHtml(calls) {
	return `
		<table class="mt-table">
			<thead><tr><th scope="col">Other side</th><th scope="col">Result</th><th scope="col">Your number</th><th scope="col">Started</th><th scope="col">Talk time</th></tr></thead>
			<tbody>${calls.map(createCallRowHtml).join("")}</tbody>
		</table>`;
}

function createCallStatsHtml(totals) {
	return [
		historyStatHtml("Calls", formatCount(totals.count)),
		historyStatHtml("Incoming", formatCount(totals.inbound)),
		historyStatHtml("Outgoing", formatCount(totals.outbound)),
		historyStatHtml("Answered", formatCount(totals.answered)),
		historyStatHtml("Missed", formatCount(totals.missed)),
		historyStatHtml("Talk time", `${formatCount(totals.minutes)} min`),
	].join("");
}

function getNotRecordedHtml(call) {
	const reason = call.recording ? null : call.logs?.find((line) => line.startsWith("Not recorded:"));
	return reason ? `<div class="mb-3">${noticeHtml("warning", "warning", escapeHtml(toSentence(reason)))}</div>` : "";
}

function renderCallDetails(call) {
	setHtml(
		callDetailsBody,
		`${getNotRecordedHtml(call)}
		<dl class="mt-facts">
			${factHtml("Other side", `<span class="mt-num">${escapeHtml(getRemoteNumberLabel(call))}</span>`)}
			${factHtml("Result", callStatusBadgeHtml(call))}
			${factHtml("Direction", call.direction === "Inbound" ? "Incoming" : "Outgoing")}
			${factHtml("Your number", escapeHtml(getHistoryNumberTitle(call)))}
			${factHtml("Modem", escapeHtml(call.modemName || call.modemIMEI || "-"))}
			${factHtml("Sound", `${formatCount(call.audioSampleRate / 1000)} kHz`)}
			${factHtml("Started", escapeHtml(formatDateTime(call.startTime)))}
			${factHtml("Answered", escapeHtml(formatDateTime(call.answeredTime, "Not answered")))}
			${factHtml("Ended", escapeHtml(formatDateTime(call.endTime)))}
			${factHtml("Talk time", call.isActive && call.answeredTime ? sinceHtml(call.answeredTime) : call.isAnswered ? formatDuration(call.durationSeconds) : "-")}
		</dl>
		${call.planCode ? `<div class="mb-3">${noticeHtml("warning", "warning", `The SIM plan ended this call. ${escapeHtml(PlanCodeTexts[call.planCode] ?? "")}`)}</div>` : ""}
		<h3 class="mt-card-title mb-2">Log</h3>
		${call.logs?.length > 0 ? `<pre class="mt-log-lines" tabindex="0">${escapeHtml(call.logs.join("\n"))}</pre>` : '<p class="mt-soft">No log lines for this call.</p>'}`,
	);
}

async function loadCallDetails(isBackground = false) {
	const id = CurrentCallId;
	if (!isBackground) {
		setHtml(callDetailsBody, skeletonHtml(8));
		setCallRecording(null);
	}
	try {
		const call = await FetchCallDetailsFromAPI(id);
		if (id !== CurrentCallId) return;
		renderCallDetails(call);
		setCallListenState(call.listenState);
		setCallRecording(call.recording ?? null);
	} catch (error) {
		if (id === CurrentCallId && !isBackground) setHtml(callDetailsBody, errorStateHtml("The call could not be loaded", error));
	}
}

function showCallDetails(id) {
	CurrentCallId = id;
	bootstrap.Offcanvas.getOrCreateInstance(callDetails[0]).show();
	loadCallDetails();
}

function refreshCallsPage() {
	if (CurrentRoute?.name === "calls") CallsHistory.refresh();
	if (CurrentCallId !== null) loadCallDetails(true);
}

function clearCallFilters() {
	callFilters[0].reset();
	CallsHistory.load();
}

function hideCallsPage() {
	bootstrap.Offcanvas.getInstance(callDetails[0])?.hide();
}

function createCallsHistory() {
	CallsHistory = new HistoryList({
		url: "/app/calls",
		container: callsList,
		pager: callsPager,
		stats: callStats,
		errorTitle: "Calls could not be loaded",
		emptyState: { icon: "phone", title: "No calls yet", text: "Every call that a modem makes or receives is listed here." },
		getFilters: getCallFilters,
		renderTable: createCallsTableHtml,
		renderStats: createCallStatsHtml,
	});
}

function fillCallFilterOptions() {
	fillSelect(callStatusSelect, [{ value: "", label: "All" }, ...Object.entries(CallResultFilters).map(([value, filter]) => ({ value, label: filter.label }))]);
	fillSelect(callNumberSelect, getHistoryNumberOptions());
}

function bindCallFilters() {
	callSearchInput.on("input", reloadCallsSoon);
	callFilters.on("change", "select, input[type='date']", () => CallsHistory.load());
	callFilters.on("submit", (event) => {
		event.preventDefault();
		CallsHistory.load();
	});
	$(document).on("data:numbers", () => fillSelect(callNumberSelect, getHistoryNumberOptions()));
}

function bindCallsList() {
	callsList.on("click", "[data-call-id]", (event) => showCallDetails(event.currentTarget.dataset.callId));
	callsList.on("click", '[data-action="retry"]', () => CallsHistory.retry());
	callsList.on("click", '[data-action="clear-filters"]', clearCallFilters);
	callsPager.on("click", "[data-page]", (event) => CallsHistory.load(Number(event.currentTarget.dataset.page)));
	callDetailsBody.on("click", '[data-action="retry"]', () => loadCallDetails());
	callDetails.on("hidden.bs.offcanvas", () => {
		CurrentCallId = null;
	});
	$(document).on("live:hello live:call.updated", refreshCallsSoon);
}

/** Init **/

function initCallsTab() {
	registerDashboardPage("calls", { elementId: "callsPage", title: "Calls", show: () => CallsHistory.refresh(), hide: hideCallsPage });
	createCallsHistory();
	fillCallFilterOptions();
	bindCallFilters();
	bindCallsList();
}
