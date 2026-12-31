/** Global Variables & State **/

let CurrentMessageId = null;
let MessagesHistory = null;

/** Constants **/

const reloadMessagesSoon = debounce(() => MessagesHistory.load(), 350);
const refreshMessagesSoon = debounce(refreshMessagesPage, 800);

/** Element Selectors **/

const messagesPage = $("#messagesPage");
const messageFilters = messagesPage.find("#messageFilters");
const messageSearchInput = messagesPage.find("#messageSearchInput");
const messageNumberSelect = messagesPage.find("#messageNumberSelect");
const messageDirectionSelect = messagesPage.find("#messageDirectionSelect");
const messageStatusSelect = messagesPage.find("#messageStatusSelect");
const messageFromInput = messagesPage.find("#messageFromInput");
const messageToInput = messagesPage.find("#messageToInput");
const messageStats = messagesPage.find("#messageStats");
const messagesList = messagesPage.find("#messagesList");
const messagesPager = messagesPage.find("#messagesPager");
const messageDetails = $("#messageDetails");
const messageDetailsBody = messageDetails.find("#messageDetailsBody");

/** API Functions **/

function FetchMessageDetailsFromAPI(id) {
	return sendDashboardRequest("GET", `/app/messages/${encodeURIComponent(id)}`);
}

/** Functions **/

function getMessageFilters() {
	const range = getHistoryDateRange(messageFromInput, messageToInput);
	if (range === null) return null;
	return {
		search: messageSearchInput.val().trim(),
		phoneNumberId: messageNumberSelect.val(),
		direction: messageDirectionSelect.val(),
		status: messageStatusSelect.val(),
		...range,
	};
}

function createMessageRowHtml(message) {
	return `
		<tr data-open>
			<td data-lead><div>
				<button type="button" class="mt-cell-main mt-num" data-open-trigger data-message-id="${escapeHtml(message.id)}" data-key="${escapeHtml(message.id)}">${escapeHtml(getRemoteNumberLabel(message))}</button>
				<span class="mt-cell-sub" dir="auto">${escapeHtml(message.body)}</span>
			</div></td>
			<td data-label="Direction" class="mt-cell-nowrap">${directionHtml(message)}</td>
			<td data-label="Status"><div class="mt-chips">${messageStatusBadgeHtml(message)}${message.isIncomplete ? badgeHtml("Incomplete", "warning") : ""}</div></td>
			<td data-label="Your number"><div><span class="mt-break">${escapeHtml(getHistoryNumberTitle(message))}</span></div></td>
			<td data-label="Time" class="mt-cell-nowrap">${escapeHtml(formatListTime(message.createdAt))}</td>
		</tr>`;
}

function createMessagesTableHtml(messages) {
	return `
		<table class="mt-table">
			<thead><tr><th scope="col">Other side</th><th scope="col">Direction</th><th scope="col">Status</th><th scope="col">Your number</th><th scope="col">Time</th></tr></thead>
			<tbody>${messages.map(createMessageRowHtml).join("")}</tbody>
		</table>`;
}

function createMessageStatsHtml(totals) {
	return [
		historyStatHtml("Messages", formatCount(totals.count)),
		historyStatHtml("Received", formatCount(totals.received)),
		historyStatHtml("Sent", formatCount(totals.sent)),
		historyStatHtml("Failed", formatCount(totals.failed)),
		totals.notConfirmed > 0 ? historyStatHtml("Not confirmed", formatCount(totals.notConfirmed)) : "",
	].join("");
}

function getMessageNoticeHtml(message) {
	if (message.status === "NotConfirmed") {
		const text = `${toSentence(message.errorMessage)} Ask the recipient if it arrived before you send it again.`;
		return `<div class="mb-3">${noticeHtml("warning", "warning", escapeHtml(text.trim()))}</div>`;
	}
	return message.errorMessage ? `<div class="mb-3">${noticeHtml("danger", "warning", escapeHtml(message.errorMessage))}</div>` : "";
}

function getMessageTextNoticeHtml(message) {
	const lines = [
		message.isIncomplete ? `${formatCount(message.partsReceived)} of ${formatCount(message.partsExpected)} parts of this message arrived. ModemTel adds a missing part if it still comes within a day.` : "",
		message.hasUnreadableText ? "Some characters of this message could not be read." : "",
	].filter(Boolean);
	return lines.length === 0 ? "" : `<div class="mb-3">${noticeHtml("warning", "warning", lines.map((line) => `<div>${escapeHtml(line)}</div>`).join(""))}</div>`;
}

function renderMessageDetails(message) {
	const isInbound = message.direction === "Inbound";
	setHtml(
		messageDetailsBody,
		`<div class="mt-message-body" dir="auto">${escapeHtml(message.body)}</div>
		${getMessageNoticeHtml(message)}
		${getMessageTextNoticeHtml(message)}
		<dl class="mt-facts">
			${factHtml(isInbound ? "From" : "To", `<span class="mt-num">${escapeHtml(getRemoteNumberLabel(message))}</span>`)}
			${factHtml("Status", messageStatusBadgeHtml(message))}
			${factHtml("Your number", escapeHtml(getHistoryNumberTitle(message)))}
			${factHtml("Modem", escapeHtml(message.modemName || message.modemIMEI || "-"))}
			${factHtml(isInbound ? "Received" : "Created", escapeHtml(formatDateTime(message.createdAt)))}
			${isInbound ? "" : factHtml("Sent", escapeHtml(formatDateTime(message.sentAt, message.status === "NotConfirmed" ? "Not confirmed" : "Not sent")))}
		</dl>`,
	);
}

async function loadMessageDetails(isBackground = false) {
	const id = CurrentMessageId;
	if (!isBackground) setHtml(messageDetailsBody, skeletonHtml(8));
	try {
		const message = await FetchMessageDetailsFromAPI(id);
		if (id === CurrentMessageId) renderMessageDetails(message);
	} catch (error) {
		if (id === CurrentMessageId && !isBackground) setHtml(messageDetailsBody, errorStateHtml("The message could not be loaded", error));
	}
}

function showMessageDetails(id) {
	CurrentMessageId = id;
	bootstrap.Offcanvas.getOrCreateInstance(messageDetails[0]).show();
	loadMessageDetails();
}

function refreshMessagesPage() {
	if (CurrentRoute?.name !== "messages") return;
	MessagesHistory.refresh();
	if (CurrentMessageId !== null) loadMessageDetails(true);
}

function clearMessageFilters() {
	messageFilters[0].reset();
	MessagesHistory.load();
}

function hideMessagesPage() {
	bootstrap.Offcanvas.getInstance(messageDetails[0])?.hide();
}

function createMessagesHistory() {
	MessagesHistory = new HistoryList({
		url: "/app/messages",
		container: messagesList,
		pager: messagesPager,
		stats: messageStats,
		errorTitle: "Messages could not be loaded",
		emptyState: { icon: "message", title: "No messages yet", text: "Every message that a modem sends or receives is listed here." },
		getFilters: getMessageFilters,
		renderTable: createMessagesTableHtml,
		renderStats: createMessageStatsHtml,
	});
}

function fillMessageFilterOptions() {
	fillSelect(messageStatusSelect, [
		{ value: "", label: "All" },
		{ value: "Queued", label: "Queued" },
		{ value: "Sending", label: "Sending" },
		{ value: "Sent", label: "Sent" },
		{ value: "Delivered", label: "Received" },
		{ value: "NotConfirmed", label: "Not confirmed" },
		{ value: "Failed", label: "Failed" },
	]);
	fillSelect(messageNumberSelect, getHistoryNumberOptions());
}

function bindMessageFilters() {
	messageSearchInput.on("input", reloadMessagesSoon);
	messageFilters.on("change", "select, input[type='date']", () => MessagesHistory.load());
	messageFilters.on("submit", (event) => {
		event.preventDefault();
		MessagesHistory.load();
	});
	$(document).on("data:numbers", () => fillSelect(messageNumberSelect, getHistoryNumberOptions()));
}

function bindMessagesList() {
	messagesList.on("click", "[data-message-id]", (event) => showMessageDetails(event.currentTarget.dataset.messageId));
	messagesList.on("click", '[data-action="retry"]', () => MessagesHistory.retry());
	messagesList.on("click", '[data-action="clear-filters"]', clearMessageFilters);
	messagesPager.on("click", "[data-page]", (event) => MessagesHistory.load(Number(event.currentTarget.dataset.page)));
	messageDetailsBody.on("click", '[data-action="retry"]', () => loadMessageDetails());
	messageDetails.on("hidden.bs.offcanvas", () => {
		CurrentMessageId = null;
	});
	$(document).on("live:hello live:message.updated", refreshMessagesSoon);
}

/** Init **/

function initMessagesTab() {
	registerDashboardPage("messages", { elementId: "messagesPage", title: "Messages", show: () => MessagesHistory.refresh(), hide: hideMessagesPage });
	createMessagesHistory();
	fillMessageFilterOptions();
	bindMessageFilters();
	bindMessagesList();
}
