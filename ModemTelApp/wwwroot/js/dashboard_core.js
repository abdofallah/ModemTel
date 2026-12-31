/** Global Variables & State **/

let isLeavingForSignIn = false;
let sinceTickerTask = null;

/** Constants **/

const DefaultRequestTimeoutMs = 20000;
const MaxNotifyEmails = 10;

const ModemStateEnum = {
	Unknown: "Unknown",
	Initializing: "Initializing",
	Ready: "Ready",
	Error: "Error",
	Disabled: "Disabled",
};

const ModemSimStateEnum = {
	Unknown: "Unknown",
	Initializing: "Initializing",
	Ready: "Ready",
	NotInserted: "NotInserted",
	PinRequired: "PinRequired",
	PukRequired: "PukRequired",
	Error: "Error",
};

const CallStatusLabels = {
	Queued: { label: "Starting", tone: "info" },
	RingingIncoming: { label: "Ringing", tone: "info" },
	RingingOutgoing: { label: "Ringing", tone: "info" },
	CallInProgress: { label: "In call", tone: "success" },
	CallEndedByCaller: { label: "Ended", tone: "" },
	CallEndedByCallee: { label: "Ended", tone: "" },
	MissedCallIncoming: { label: "Missed", tone: "warning" },
	NoAnswerOutgoing: { label: "No answer", tone: "warning" },
	BusyOutgoing: { label: "Busy", tone: "warning" },
	Canceled: { label: "Canceled", tone: "" },
	Failed: { label: "Failed", tone: "danger" },
	Unknown: { label: "Interrupted", tone: "warning" },
};

const MessageStatusLabels = {
	Queued: { label: "Queued", tone: "info" },
	Sending: { label: "Sending", tone: "info" },
	Sent: { label: "Sent", tone: "success" },
	Delivered: { label: "Received", tone: "" },
	NotConfirmed: { label: "Not confirmed", tone: "warning" },
	Failed: { label: "Failed", tone: "danger" },
};

const HtmlEscapes = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#039;" };

const DateTimeFormat = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });
const TimeFormat = new Intl.DateTimeFormat(undefined, { hour: "2-digit", minute: "2-digit" });
const LogTimeFormat = new Intl.DateTimeFormat(undefined, { month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit", fractionalSecondDigits: 3, hourCycle: "h23" });

/** API Functions **/

class DashboardRequestError extends Error {
	constructor(message, code = null, data = null) {
		super(message);
		this.code = code;
		this.data = data;
	}
}

function goToSignIn() {
	if (isLeavingForSignIn) return;
	isLeavingForSignIn = true;
	window.location.href = "/login";
}

function isSessionLost(code) {
	return typeof code === "string" && code.startsWith("Session:") && code !== "Session:4";
}

function sendDashboardRequest(method, url, body = null, timeout = DefaultRequestTimeoutMs) {
	return new Promise((resolve, reject) => {
		$.ajax({
			url: url,
			type: method,
			data: body === null ? undefined : JSON.stringify(body),
			contentType: "application/json",
			dataType: "json",
			timeout: timeout,
			success: (response) => {
				if (response.success) {
					resolve(response.data);
					return;
				}
				if (isSessionLost(response.code)) goToSignIn();
				reject(new DashboardRequestError(response.message || "ModemTel could not complete the request.", response.code, response.data));
			},
			error: (xhr, status) => {
				const response = xhr.responseJSON;
				if (xhr.status === 401 || isSessionLost(response?.code)) goToSignIn();
				if (response?.message) {
					reject(new DashboardRequestError(response.message, response.code, response.data));
				} else if (status === "timeout") {
					reject(new DashboardRequestError("ModemTel took too long to answer. Try again.", "Client:TIMEOUT"));
				} else if (xhr.status === 0) {
					reject(new DashboardRequestError("Cannot reach ModemTel. Check that it is running.", "Client:OFFLINE"));
				} else {
					reject(new DashboardRequestError(`ModemTel answered with an error (HTTP ${xhr.status}).`, "Client:HTTP"));
				}
			},
		});
	});
}

function buildQueryString(values) {
	const query = new URLSearchParams();
	for (const [name, value] of Object.entries(values)) {
		if (value === null || value === undefined || value === "") continue;
		for (const item of Array.isArray(value) ? value : [value]) query.append(name, item);
	}
	return query.toString();
}

/** Functions **/

// Text and Dates
function escapeHtml(value) {
	return String(value ?? "").replace(/[&<>"']/g, (character) => HtmlEscapes[character]);
}

function parseDate(value) {
	if (!value) return null;
	const date = new Date(value);
	return Number.isNaN(date.getTime()) || date.getUTCFullYear() < 2000 ? null : date;
}

function formatDateTime(value, fallback = "-") {
	const date = parseDate(value);
	return date === null ? fallback : DateTimeFormat.format(date);
}

function formatListTime(value) {
	const date = parseDate(value);
	if (date === null) return "-";
	return date.toDateString() === new Date().toDateString() ? `Today, ${TimeFormat.format(date)}` : DateTimeFormat.format(date);
}

function formatDuration(totalSeconds) {
	if (totalSeconds === null || totalSeconds === undefined) return "-";
	const seconds = Math.max(0, Math.floor(totalSeconds));
	const hours = Math.floor(seconds / 3600);
	const minutes = Math.floor((seconds % 3600) / 60);
	const rest = String(seconds % 60).padStart(2, "0");
	return hours > 0 ? `${hours}:${String(minutes).padStart(2, "0")}:${rest}` : `${minutes}:${rest}`;
}

function formatCount(value) {
	return Number(value ?? 0).toLocaleString();
}

function toSentence(text) {
	const sentence = String(text ?? "").trim();
	return sentence === "" || /[.!?]$/.test(sentence) ? sentence : `${sentence}.`;
}

function pluralize(count, singular, plural = `${singular}s`) {
	return `${formatCount(count)} ${Number(count) === 1 ? singular : plural}`;
}

function getTodayRange() {
	const now = new Date();
	return {
		from: new Date(now.getFullYear(), now.getMonth(), now.getDate()).toISOString(),
		to: new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1).toISOString(),
	};
}

function getDateFilterRange(fromValue, toValue) {
	const to = toValue ? new Date(`${toValue}T00:00:00`) : null;
	if (to !== null) to.setDate(to.getDate() + 1);
	return {
		from: fromValue ? new Date(`${fromValue}T00:00:00`).toISOString() : null,
		to: to === null ? null : to.toISOString(),
	};
}

// Validation
function isWebUrl(value) {
	try {
		return ["http:", "https:"].includes(new URL(value).protocol);
	} catch {
		return false;
	}
}

function isEmailAddress(value) {
	return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(value);
}

function splitListInput(input) {
	return input
		.val()
		.split(/[\s,;]+/)
		.filter((part) => part !== "");
}

function setFieldError(input, message) {
	const feedback = $(`#${input.attr("id")}Error`);
	input.toggleClass("is-invalid", message !== null);
	if (message === null) {
		input.removeAttr("aria-invalid");
	} else {
		input.attr("aria-invalid", "true");
	}
	feedback.text(message ?? "").toggleClass("d-block", message !== null);
	return message === null;
}

// Phone Numbers
function getDialingCode(countryCode) {
	const country = CountriesList[countryCode];
	return country?.phone_code ? `+${String(country.phone_code).replace(/^\+/, "")}` : "";
}

function formatPhoneNumber(phoneNumber) {
	return `${getDialingCode(phoneNumber.countryCode)} ${phoneNumber.number}`.trim();
}

function getRemoteNumberLabel(item) {
	if (item.remoteNumber === "anonymous") return "Hidden number";
	return item.remoteNumber || "Unknown number";
}

function getPhoneNumberTitle(phoneNumber) {
	return phoneNumber.friendlyName?.trim() || formatPhoneNumber(phoneNumber);
}

function getModemTitle(modem) {
	return modem.friendlyName?.trim() || modem.imei;
}

// Elements
function iconHtml(name) {
	return `<svg class="mt-icon" aria-hidden="true"><use href="/img/icons.svg#${name}"></use></svg>`;
}

function badgeHtml(label, tone = "") {
	return `<span class="mt-badge ${tone ? `mt-tone-${tone}` : ""}">${escapeHtml(label)}</span>`;
}

function stateHtml({ icon, title, text = "", actionHtml = "", isError = false }) {
	return `
		<div class="mt-state ${isError ? "is-error" : ""}" ${isError ? 'role="alert"' : ""}>
			${iconHtml(icon)}
			<p class="mt-state-title">${escapeHtml(title)}</p>
			<p class="mt-state-text">${escapeHtml(text)}</p>
			${actionHtml}
		</div>`;
}

function errorStateHtml(title, error) {
	return stateHtml({
		icon: "warning",
		title: title,
		text: error.message,
		isError: true,
		actionHtml: '<button type="button" class="btn btn-secondary" data-action="retry" data-key="retry">Try again</button>',
	});
}

function skeletonHtml(rows = 5) {
	return `<div class="mt-skeleton" role="status"><span class="visually-hidden">Loading</span>${"<span></span>".repeat(rows)}</div>`;
}

function noticeHtml(tone, icon, contentHtml) {
	return `<div class="mt-notice mt-tone-${tone}">${iconHtml(icon)}<div>${contentHtml}</div></div>`;
}

function factHtml(label, valueHtml) {
	return `<div><dt>${escapeHtml(label)}</dt><dd>${valueHtml}</dd></div>`;
}

function signalHtml(strength) {
	const value = Number(strength ?? 0);
	if (value <= 0) return '<span class="mt-soft">No signal</span>';
	const bars = [1, 26, 51, 76].map((minimum) => `<span class="${value >= minimum ? "on" : ""}"></span>`).join("");
	return `<span class="mt-signal" aria-hidden="true">${bars}</span> <span class="mt-num">${value}%</span>`;
}

function sinceHtml(value) {
	const date = parseDate(value);
	return date === null ? "-" : `<span class="mt-num" data-since="${date.toISOString()}">${formatDuration((Date.now() - date.getTime()) / 1000)}</span>`;
}

function statusBadgeHtml(labels, status) {
	const known = labels[status];
	return badgeHtml(known?.label ?? status ?? "Unknown", known?.tone ?? "");
}

function callStatusBadgeHtml(call) {
	const isEnded = call.status === "CallEndedByCaller" || call.status === "CallEndedByCallee";
	return isEnded && !call.isAnswered ? badgeHtml("Not answered", "") : statusBadgeHtml(CallStatusLabels, call.status);
}

function listenButtonHtml(callId, listenState) {
	if (listenState !== "Available") return "";
	const id = escapeHtml(callId);
	return `<button type="button" class="btn btn-secondary btn-sm" data-listen-call="${id}" data-key="listen-${id}">${iconHtml("listen")} Listen</button>`;
}

function messageStatusBadgeHtml(message) {
	return message.direction === "Outbound" && message.status === "Delivered" ? badgeHtml("Delivered", "success") : statusBadgeHtml(MessageStatusLabels, message.status);
}

function modemStateBadgeHtml(modem) {
	if (modem.state === ModemStateEnum.Ready) return badgeHtml("Ready", "success");
	if (modem.state === ModemStateEnum.Initializing) return badgeHtml("Starting", "info");
	if (modem.state === ModemStateEnum.Error) return badgeHtml("Error", "danger");
	if (modem.state === ModemStateEnum.Disabled) return badgeHtml("Disabled");
	return badgeHtml("Not connected", "danger");
}

function getSimStateLabel(modem) {
	const labels = {
		[ModemSimStateEnum.Initializing]: "Starting",
		[ModemSimStateEnum.Ready]: "Ready",
		[ModemSimStateEnum.NotInserted]: "No SIM card",
		[ModemSimStateEnum.PinRequired]: "PIN needed",
		[ModemSimStateEnum.PukRequired]: "PUK needed",
		[ModemSimStateEnum.Error]: "SIM error",
	};
	return labels[modem.simState] ?? "Unknown";
}

function getOperatorName(modem) {
	return [...new Set((modem.operatorName ?? "").trim().split(/\s+/))].join(" ");
}

function setHtml(element, html) {
	if (element.data("renderedHtml") === html) return;
	const focusedKey = element[0].contains(document.activeElement) ? document.activeElement.getAttribute("data-key") : null;
	element.data("renderedHtml", html).html(html);
	if (focusedKey !== null) element.find("[data-key]").filter((index, item) => item.getAttribute("data-key") === focusedKey).first().trigger("focus");
}

function setButtonBusy(button, isBusy) {
	button.prop("disabled", isBusy).attr("aria-busy", isBusy);
	button.find(".spinner-border").remove();
	if (isBusy) button.prepend('<span class="spinner-border" aria-hidden="true"></span>');
}

function getPageCount(list) {
	return Math.ceil(list.total / list.pageSize);
}

function renderPager(element, list) {
	if (list === null || list.items.length === 0) {
		setHtml(element, "");
		return;
	}
	const first = (list.page - 1) * list.pageSize + 1;
	const last = Math.min(list.page * list.pageSize, list.total);
	setHtml(
		element,
		`<span class="mt-num" role="status">${formatCount(first)} to ${formatCount(last)} of ${formatCount(list.total)}</span>
		<div class="mt-pager-buttons">
			<button type="button" class="btn btn-secondary btn-sm" data-page="${list.page - 1}" data-key="previous" ${list.page <= 1 ? "disabled" : ""}>${iconHtml("previous")} Previous</button>
			<button type="button" class="btn btn-secondary btn-sm" data-page="${list.page + 1}" data-key="next" ${list.page >= getPageCount(list) ? "disabled" : ""}>Next ${iconHtml("next")}</button>
		</div>`,
	);
}

function fillSelect(select, options) {
	const selected = select.val();
	select.html(options.map((option) => `<option value="${escapeHtml(option.value)}" ${option.disabled ? "disabled" : ""}>${escapeHtml(option.label)}</option>`).join(""));
	if (options.some((option) => option.value === selected)) select.val(selected);
}

function showSuccess(message) {
	AlertManager.createAlert({ type: "success", message: message, timeout: 4000 });
}

function showError(message, error) {
	if (isLeavingForSignIn) return;
	AlertManager.createAlert({ type: "danger", message: message, resultMessage: error?.message ?? "", timeout: 8000 });
}

async function copyText(text, host) {
	if (navigator.clipboard && window.isSecureContext) {
		try {
			await navigator.clipboard.writeText(text);
			return true;
		} catch {
			return copyTextWithSelection(text, host);
		}
	}
	return copyTextWithSelection(text, host);
}

function copyTextWithSelection(text, host) {
	const previousFocus = document.activeElement;
	const holder = $("<textarea>", { class: "position-absolute opacity-0", "aria-hidden": "true", readonly: true }).val(text).appendTo(host);
	holder[0].select();
	const copied = document.execCommand("copy");
	holder.remove();
	previousFocus?.focus();
	return copied;
}

function debounce(callback, delay) {
	let task = null;
	return (...values) => {
		clearTimeout(task);
		task = setTimeout(() => callback(...values), delay);
	};
}

function updateSinceElements() {
	document.querySelectorAll("[data-since]").forEach((element) => {
		element.textContent = formatDuration((Date.now() - new Date(element.dataset.since).getTime()) / 1000);
	});
}

/** Init **/

function initDashboardCore() {
	sinceTickerTask = setInterval(updateSinceElements, 1000);
}
