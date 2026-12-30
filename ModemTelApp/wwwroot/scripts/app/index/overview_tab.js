/** Global Variables & State **/

let OverviewData = null;
let overviewError = null;
let overviewRequestId = 0;
let overviewModemsSignature = null;

/** Constants **/

const refreshOverviewSoon = debounce(loadOverview, 800);

const WarningViews = {
	"modem.error": "console",
	"modem.no_number": "configuration",
};

/** Element Selectors **/

const overviewPage = $("#overviewPage");
const overviewStats = overviewPage.find("#overviewStats");
const overviewCalls = overviewPage.find("#overviewCalls");
const overviewModems = overviewPage.find("#overviewModems");
const overviewWarnings = overviewPage.find("#overviewWarnings");

/** API Functions **/

function FetchOverviewFromAPI(range) {
	return sendDashboardRequest("GET", `/app/overview?${buildQueryString(range)}`);
}

/** Functions **/

function isOverviewVisible() {
	return CurrentRoute?.name === "overview";
}

async function loadOverview() {
	if (!isOverviewVisible()) return;
	const requestId = ++overviewRequestId;
	try {
		const data = await FetchOverviewFromAPI(getTodayRange());
		if (requestId !== overviewRequestId) return;
		OverviewData = data;
		overviewError = null;
	} catch (error) {
		if (requestId !== overviewRequestId) return;
		overviewError = error;
	}
	renderOverviewStats();
	renderOverviewWarnings();
}

function statHtml(label, value, note) {
	return `<div class="mt-stat"><dt>${escapeHtml(label)}</dt><dd>${escapeHtml(value)}<small>${escapeHtml(note)}</small></dd></div>`;
}

function getLoadNote(error) {
	return error === null ? "Loading" : "Could not load";
}

function renderOverviewStats() {
	const calls = OverviewData?.calls ?? null;
	const messages = OverviewData?.messages ?? null;
	const readyCount = (ModemsList ?? []).filter((modem) => modem.state === ModemStateEnum.Ready).length;
	const activeCount = (ModemsList ?? []).filter((modem) => modem.currentCall).length;
	const failedCalls = calls?.failed > 0 ? `, ${formatCount(calls.failed)} failed` : "";
	const failedMessages = messages?.failed > 0 ? `, ${formatCount(messages.failed)} failed` : "";
	const unconfirmedMessages = messages?.notConfirmed > 0 ? `, ${formatCount(messages.notConfirmed)} not confirmed` : "";

	setHtml(
		overviewStats,
		[
			statHtml("Modems ready", ModemsList === null ? "-" : formatCount(readyCount), ModemsList === null ? getLoadNote(modemsListError) : `of ${pluralize(ModemsList.length, "modem")}`),
			statHtml("Active calls", ModemsList === null ? "-" : formatCount(activeCount), ModemsList === null ? getLoadNote(modemsListError) : "right now"),
			statHtml("Calls today", calls === null ? "-" : formatCount(calls.count), calls === null ? getLoadNote(overviewError) : `${formatCount(calls.inbound)} incoming, ${formatCount(calls.outbound)} outgoing${failedCalls}`),
			statHtml("Messages today", messages === null ? "-" : formatCount(messages.count), messages === null ? getLoadNote(overviewError) : `${formatCount(messages.received)} received, ${formatCount(messages.sent)} sent${failedMessages}${unconfirmedMessages}`),
		].join(""),
	);
}

function renderOverviewCalls() {
	if (ModemsList === null) {
		setHtml(overviewCalls, modemsListError === null ? skeletonHtml(2) : errorStateHtml("Calls could not be loaded", modemsListError));
		return;
	}
	const modems = ModemsList.filter((modem) => modem.currentCall);
	setHtml(
		overviewCalls,
		modems.length === 0
			? stateHtml({ icon: "phone", title: "No active calls", text: "Calls appear here while they ring and while they are connected." })
			: `<ul class="mt-list">${modems.map((modem) => `<li><div class="flex-grow-1 min-w-0">${liveCallHtml(modem)}</div></li>`).join("")}</ul>`,
	);
}

function createOverviewModemHtml(modem) {
	const phoneNumber = findPhoneNumber(modem.assignedPhoneNumberId);
	const isReady = modem.state === ModemStateEnum.Ready;
	return `
		<li>
			<div class="mt-list-main">
				<a href="${escapeHtml(getRouteHash({ name: "modems", params: [modem.imei] }))}" data-key="modem-${escapeHtml(modem.imei)}">${escapeHtml(getModemTitle(modem))}</a>
				<span class="mt-soft mt-small mt-num">${escapeHtml(phoneNumber === null ? "No phone number" : formatPhoneNumber(phoneNumber))}</span>
			</div>
			${isReady ? `<span class="mt-small mt-break">${escapeHtml(getOperatorName(modem) || "No network")}</span><span class="mt-small mt-cell-nowrap">${signalHtml(modem.signalStrength)}</span>` : ""}
			${modemStateBadgeHtml(modem)}
		</li>`;
}

function renderOverviewModems() {
	if (ModemsList === null) {
		setHtml(overviewModems, modemsListError === null ? skeletonHtml(3) : errorStateHtml("Modems could not be loaded", modemsListError));
		return;
	}
	setHtml(overviewModems, ModemsList.length === 0 ? stateHtml(NoModemsState) : `<ul class="mt-list">${ModemsList.map(createOverviewModemHtml).join("")}</ul>`);
}

function getWarningRoute(warning) {
	if (warning.code.startsWith("plan.") && warning.phoneNumberId) return { name: "plans", params: [warning.phoneNumberId] };
	if (warning.modemIMEI) return { name: "modems", params: [warning.modemIMEI, WarningViews[warning.code]].filter(Boolean) };
	if (warning.phoneNumberId) return { name: "numbers", params: [warning.phoneNumberId] };
	return null;
}

function createWarningHtml(warning, index) {
	const route = getWarningRoute(warning);
	const tone = warning.severity === "critical" ? "danger" : warning.severity === "info" ? "info" : "warning";
	const text = escapeHtml(warning.message);
	return `
		<li>
			<span class="mt-list-icon mt-tone-${tone}">${iconHtml(tone === "info" ? "info" : "warning")}</span>
			<div class="mt-list-main">${route === null ? `<strong>${text}</strong>` : `<a href="${escapeHtml(getRouteHash(route))}" data-key="warning-${index}">${text}</a>`}</div>
		</li>`;
}

function getOverviewWarnings() {
	const warnings = [...OverviewData.warnings].sort((first, second) => Number(second.severity === "critical") - Number(first.severity === "critical"));
	return warnings.map(createWarningHtml);
}

function getUpdateWarningHtml() {
	if (!UpdateStatus?.isUpdateAvailable) return [];
	return [
		`<li>
			<span class="mt-list-icon mt-tone-info">${iconHtml("download")}</span>
			<div class="mt-list-main"><a href="#settings/updates" data-key="warning-update">ModemTel ${escapeHtml(UpdateStatus.latestVersion)} is available</a></div>
		</li>`,
	];
}

function renderOverviewWarnings() {
	if (OverviewData === null) {
		setHtml(overviewWarnings, overviewError === null ? skeletonHtml(3) : errorStateHtml("Warnings could not be loaded", overviewError));
		return;
	}
	const items = [...getOverviewWarnings(), ...getUpdateWarningHtml()];
	setHtml(overviewWarnings, items.length === 0 ? stateHtml({ icon: "done", title: "Nothing needs attention" }) : `<ul class="mt-list">${items.join("")}</ul>`);
}

function renderOverview() {
	if (!isOverviewVisible()) return;
	renderOverviewStats();
	renderOverviewCalls();
	renderOverviewModems();
	renderOverviewWarnings();
}

function refreshOverviewWhenModemsChange() {
	const signature = JSON.stringify((ModemsList ?? []).map((modem) => [modem.imei, modem.state, modem.simState, modem.assignedPhoneNumberId]));
	if (signature === overviewModemsSignature) return;
	overviewModemsSignature = signature;
	refreshOverviewSoon();
}

function showOverviewPage() {
	renderOverview();
	loadOverview();
}

function bindOverviewEvents() {
	$(document).on("data:modems data:numbers data:updates", renderOverview);
	$(document).on("data:modems", refreshOverviewWhenModemsChange);
	$(document).on("live:hello live:call.updated live:message.updated live:notification.created live:plan.updated", refreshOverviewSoon);
	document.addEventListener("visibilitychange", () => {
		if (!document.hidden) refreshOverviewSoon();
	});
	overviewPage.on("click", '[data-action="retry"]', () => {
		loadModems();
		loadOverview();
	});
}

/** Init **/

function initOverviewTab() {
	registerDashboardPage("overview", { elementId: "overviewPage", title: "Overview", show: showOverviewPage });
	bindOverviewEvents();
}
