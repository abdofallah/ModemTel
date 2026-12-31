/** Global Variables & State **/

let CurrentEditModemIMEI = null;
let CurrentEditModemView = "details";
let CurrentEditModemConfigurationData = null;
let IsSavingModemConfiguration = false;
let IsSavingModemBalanceCheck = false;
const PendingCallActions = new Set();

/** Constants **/

const ModemViews = ["details", "configuration", "proxy", "console"];
const CallEndTimeFormat = new Intl.DateTimeFormat(undefined, { hour: "2-digit", minute: "2-digit", second: "2-digit" });
const VoiceHelperNotices = {
	NotRunning: { tone: "warning", text: "The voice helper in this modem is not running, so calls may have no sound." },
	Unknown: { tone: "info", text: "The voice helper cannot be checked at the moment." },
	AdbMissing: { tone: "info", text: "The voice helper cannot be checked, because adb could not be used on the ModemTel computer. Check the server setting QuectelVoiceBridge:AdbPath." },
};
const SmsStoragePlaces = { SM: "on the SIM card", ME: "in the modem" };
const KeyPressStateLabels = { Available: "Available", NotAvailable: "Not available" };
const NoModemsState = { icon: "modem", title: "No modems found yet", text: "Connect a supported USB modem. ModemTel looks for it by itself and shows it here." };

/** Change Helpers **/

const ModemConfigurationChanges = ChangesHelper.define({
	friendlyName: "text",
	assignedPhoneNumberId: "enum",
});

/** Element Selectors **/

const modemsPage = $("#modemsPage");

// List
const modemsListView = modemsPage.find("#modemsListView");
const modemsSearchInput = modemsPage.find("#modemsSearchInput");
const modemsList = modemsPage.find("#modemsList");

// Manager
const modemManagerView = modemsPage.find("#modemManagerView");
const modemManagerName = modemsPage.find("#modemManagerName");
const modemManagerState = modemsPage.find("#modemManagerState");
const modemManagerMessage = modemsPage.find("#modemManagerMessage");
const modemManagerBody = modemsPage.find("#modemManagerBody");
const modemViewLinks = modemsPage.find("[data-modem-view]");

// Manager Details
const modemDetailsPane = modemsPage.find("#modemDetailsPane");
const modemDisconnectedNotice = modemsPage.find("#modemDisconnectedNotice");
const modemCurrentCall = modemsPage.find("#modemCurrentCall");
const modemFacts = modemsPage.find("#modemFacts");

// Manager Configuration
const modemProxyPane = modemsPage.find("#modemProxyPane");
const modemConfigurationForm = modemsPage.find("#modemConfigurationForm");
const modemConfigurationMessage = modemsPage.find("#modemConfigurationMessage");
const modemConfigurationFields = modemsPage.find("#modemConfigurationFields");
const modemFriendlyNameInput = modemsPage.find("#modemFriendlyNameInput");
const modemAssignedNumberSelect = modemsPage.find("#modemAssignedNumberSelect");
const saveModemButton = modemsPage.find("#saveModemButton");

// Manager Balance Checks
const modemBalanceCheckCard = modemsPage.find("#modemBalanceCheckCard");
const modemSwitch2GCheck = modemsPage.find("#modemSwitch2GCheck");
const modemSwitch2GWarning = modemsPage.find("#modemSwitch2GWarning");

/** API Functions **/

function SaveModemConfigurationToAPI(imei, configuration) {
	return sendDashboardRequest("POST", `/app/modems/${encodeURIComponent(imei)}/configuration/save`, configuration);
}

function SaveModemBalanceCheckToAPI(imei, isEnabled) {
	return sendDashboardRequest("PUT", `/app/modems/${encodeURIComponent(imei)}/balance-check`, { switchTo2G: isEnabled });
}

function RejectModemCallToAPI(imei) {
	return sendDashboardRequest("POST", `/app/modems/${encodeURIComponent(imei)}/command/rejectcall`);
}

function EndModemCallToAPI(imei) {
	return sendDashboardRequest("POST", `/app/modems/${encodeURIComponent(imei)}/command/endcall`);
}

/** Functions **/

// Calls
function liveCallHtml(modem) {
	const call = modem.currentCall;
	const isRinging = call.status === "RingingIncoming";
	const isPending = PendingCallActions.has(modem.imei);
	const action = isRinging ? "reject" : "end";
	const label = isRinging ? "Reject" : call.status === "CallInProgress" ? "End call" : "Cancel call";
	const ending = PlanCallEndings.get(call.callId);
	const direction = call.direction === "Outbound" ? "Outgoing" : "Incoming";
	return `
		<div class="mt-live-call">
			<div class="min-w-0">
				<div class="mt-live-call-number">${escapeHtml(getRemoteNumberLabel(call))}</div>
				<div class="mt-soft mt-small">${direction}, ${escapeHtml(getModemTitle(modem))}</div>
				${ending ? `<div class="mt-small mt-text-warning">${escapeHtml(PlanCodeTexts[ending.code] ?? "The plan runs out.")} This call ends at ${escapeHtml(CallEndTimeFormat.format(new Date(ending.endsAt)))}.</div>` : ""}
			</div>
			${statusBadgeHtml(CallStatusLabels, call.status)}
			${call.answeredTime ? sinceHtml(call.answeredTime) : ""}
			<div class="mt-live-call-actions">
				${listenButtonHtml(call.callId, call.listenState)}
				<button type="button" class="btn btn-danger" data-call-action="${action}" data-imei="${escapeHtml(modem.imei)}" data-key="call-${escapeHtml(modem.imei)}" ${isPending ? "disabled" : ""}>
					${iconHtml("hang-up")} ${label}
				</button>
			</div>
		</div>`;
}

async function runModemCallAction(imei, action) {
	if (PendingCallActions.has(imei)) return;
	PendingCallActions.add(imei);
	$(document).trigger("data:modems");
	try {
		await (action === "reject" ? RejectModemCallToAPI(imei) : EndModemCallToAPI(imei));
	} catch (error) {
		showError(action === "reject" ? "The call could not be rejected." : "The call could not be ended.", error);
	} finally {
		PendingCallActions.delete(imei);
		loadModems();
	}
}

// List
function matchesModemSearch(modem, search) {
	if (search === "") return true;
	const phoneNumber = findPhoneNumber(modem.assignedPhoneNumberId);
	const texts = [modem.friendlyName, modem.imei, modem.operatorName, phoneNumber?.friendlyName, phoneNumber?.number, phoneNumber && formatPhoneNumber(phoneNumber)];
	return texts.some((text) => text?.toLowerCase().includes(search));
}

function createModemRowHtml(modem) {
	const phoneNumber = findPhoneNumber(modem.assignedPhoneNumberId);
	const isReady = modem.state === ModemStateEnum.Ready;
	return `
		<tr data-open>
			<td data-lead><div>
				<a class="mt-cell-main" href="${escapeHtml(getRouteHash({ name: "modems", params: [modem.imei] }))}" data-open-trigger data-key="${escapeHtml(modem.imei)}">${escapeHtml(getModemTitle(modem))}</a>
				<span class="mt-cell-sub mt-num">${escapeHtml(modem.imei)}</span>
			</div></td>
			<td data-label="Status">${modem.currentCall ? statusBadgeHtml(CallStatusLabels, modem.currentCall.status) : modemStateBadgeHtml(modem)}</td>
			<td data-label="SIM card">${isReady ? escapeHtml(getSimStateLabel(modem)) : "-"}</td>
			<td data-label="Network"><div>${isReady ? `<span class="mt-break">${escapeHtml(getOperatorName(modem) || "No network")}</span>` : "-"}</div></td>
			<td data-label="Signal" class="mt-cell-nowrap"><div>${isReady ? signalHtml(modem.signalStrength) : "-"}</div></td>
			<td data-label="Phone number"><div>${phoneNumber === null ? '<span class="mt-soft">None</span>' : `<span class="mt-cell-nowrap mt-num">${escapeHtml(formatPhoneNumber(phoneNumber))}</span>`}</div></td>
		</tr>`;
}

function fillModemsList() {
	if (ModemsList === null) {
		setHtml(modemsList, modemsListError === null ? skeletonHtml(6) : errorStateHtml("Modems could not be loaded", modemsListError));
		return;
	}
	if (ModemsList.length === 0) {
		setHtml(modemsList, stateHtml(NoModemsState));
		return;
	}
	const search = modemsSearchInput.val().trim().toLowerCase();
	const modems = ModemsList.filter((modem) => matchesModemSearch(modem, search));
	setHtml(
		modemsList,
		modems.length === 0
			? stateHtml({ icon: "search", title: "No modem matches your search" })
			: `<table class="mt-table">
				<thead><tr><th scope="col">Modem</th><th scope="col">Status</th><th scope="col">SIM card</th><th scope="col">Network</th><th scope="col">Signal</th><th scope="col">Phone number</th></tr></thead>
				<tbody>${modems.map(createModemRowHtml).join("")}</tbody>
			</table>`,
	);
}

// Manager
function getModemConfiguration(modem) {
	return { friendlyName: modem.friendlyName, assignedPhoneNumberId: modem.assignedPhoneNumberId || null };
}

function getVoiceHelperNoticeHtml(modem) {
	const notice = VoiceHelperNotices[modem.voiceHelperState];
	return notice ? noticeHtml(notice.tone, notice.tone, notice.text) : "";
}

function getKeyPressesFactHtml(modem) {
	if (!modem.keyPresses) return "";
	const { state, message } = modem.keyPresses;
	const reason = message ? `<div class="mt-soft mt-small">${escapeHtml(toSentence(message))}</div>` : "";
	return factHtml("Receiving key presses", `${KeyPressStateLabels[state] ?? "Not known"}${reason}`);
}

function getSmsStorageWarningHtml({ smsStorage }) {
	if (!smsStorage || smsStorage.level === "Fine") return "";
	const place = SmsStoragePlaces[smsStorage.storage] ?? "in this modem";
	const advice = smsStorage.oldCount > 0 && smsStorage.storage === "SM" ? " You can delete the older messages with a phone that shows the messages on the SIM card." : "";
	if (smsStorage.level === "Full") return noticeHtml("danger", "warning", `<strong>The message storage ${place} is full.</strong> No new messages arrive until there is space.${advice}`);
	return noticeHtml("warning", "warning", `The message storage ${place} is nearly full. When it is full, no new messages arrive.${advice}`);
}

function getSmsStorageFactHtml({ smsStorage }) {
	if (!smsStorage) return "";
	const waiting = smsStorage.waitingCount > 0 ? `<div class="mt-text-warning mt-small">${escapeHtml(pluralize(smsStorage.waitingCount, "message"))} ${smsStorage.waitingCount === 1 ? "waits" : "wait"} for a phone number</div>` : "";
	const old = smsStorage.oldCount > 0 ? `<div class="mt-soft mt-small">${escapeHtml(pluralize(smsStorage.oldCount, "older message"))} that ModemTel does not touch</div>` : "";
	return factHtml("Message storage", `${formatCount(smsStorage.used)} of ${formatCount(smsStorage.total)} used, ${SmsStoragePlaces[smsStorage.storage] ?? "in this modem"}${waiting}${old}`);
}

function getSmsFormatWarningHtml(modem) {
	return modem.isSmsFormatRefused ? noticeHtml("danger", "warning", "This modem cannot send messages at the moment. ModemTel tries again by itself.") : "";
}

function fillModemManagerDetails(modem) {
	const isConnected = modem.state !== ModemStateEnum.Unknown;
	const isReady = modem.state === ModemStateEnum.Ready;
	const phoneNumber = findPhoneNumber(modem.assignedPhoneNumberId);

	const warnings = `${getSmsFormatWarningHtml(modem)}${getSmsStorageWarningHtml(modem)}${getModemNetworkWarningHtml(modem)}${getVoiceHelperNoticeHtml(modem)}`;
	setHtml(
		modemDisconnectedNotice,
		isConnected ? warnings : noticeHtml("warning", "disconnected", `This modem is not connected. Check its USB cable and power. Last connected: ${escapeHtml(formatDateTime(modem.lastSeenConnected, "never"))}.`),
	);
	modemDisconnectedNotice.addClass("mt-stack").prop("hidden", isConnected && warnings === "");
	setHtml(modemCurrentCall, modem.currentCall ? liveCallHtml(modem) : '<span class="mt-soft">No call right now.</span>');
	setHtml(
		modemFacts,
		[
			factHtml("Modem", modemStateBadgeHtml(modem)),
			factHtml("SIM card", isReady ? escapeHtml(getSimStateLabel(modem)) : "-"),
			factHtml("Network", isReady ? escapeHtml(getOperatorName(modem) || "No network") : "-"),
			factHtml("Signal", isReady ? signalHtml(modem.signalStrength) : "-"),
			factHtml("Phone number", phoneNumber === null ? "None" : `<a href="${escapeHtml(getRouteHash({ name: "numbers", params: [phoneNumber.id] }))}" data-key="number">${escapeHtml(formatPhoneNumber(phoneNumber))}</a>`),
			factHtml("Model", escapeHtml([modem.manufacturer, modem.model].filter(Boolean).join(" ") || "-")),
			factHtml("Firmware", escapeHtml(modem.firmware || "-")),
			modem.voiceHelperState === "Running" ? factHtml("Voice helper", "Running") : "",
			getKeyPressesFactHtml(modem),
			getSmsStorageFactHtml(modem),
			factHtml("IMEI", `<span class="mt-num">${escapeHtml(modem.imei)}</span>`),
			factHtml("Port", escapeHtml(modem.portId || "-")),
			factHtml("Last ready", escapeHtml(formatDateTime(modem.lastSeenReady, "Never"))),
		].join(""),
	);
}

function fillModemNumberOptions() {
	fillSelect(modemAssignedNumberSelect, [
		{ value: "", label: "None" },
		...PhoneNumbersList.map((phoneNumber) => {
			const isTaken = phoneNumber.modemIMEI && phoneNumber.modemIMEI !== CurrentEditModemIMEI;
			const label = phoneNumber.friendlyName?.trim() ? `${phoneNumber.friendlyName} (${formatPhoneNumber(phoneNumber)})` : formatPhoneNumber(phoneNumber);
			return { value: phoneNumber.id, label: isTaken ? `${label}, used by another modem` : label, disabled: isTaken };
		}),
	]);
}

function fillModemConfigurationForm(configuration) {
	CurrentEditModemConfigurationData = configuration;
	modemFriendlyNameInput.val(configuration.friendlyName);
	modemAssignedNumberSelect.val(configuration.assignedPhoneNumberId ?? "");
	setFieldError(modemFriendlyNameInput, null);
	checkModemConfigurationHasChanges();
}

function updateModemConfiguration(modem) {
	const canEdit = PhoneNumbersList !== null;
	modemConfigurationFields.prop("disabled", !canEdit || IsSavingModemConfiguration);
	setHtml(modemConfigurationMessage, canEdit ? "" : phoneNumbersListError === null ? skeletonHtml(2) : errorStateHtml("Phone numbers could not be loaded", phoneNumbersListError));
	if (!canEdit) return;

	fillModemNumberOptions();
	const configuration = getModemConfiguration(modem);
	if (CurrentEditModemConfigurationData === null) {
		fillModemConfigurationForm(configuration);
		return;
	}
	const isChangedElsewhere = ModemConfigurationChanges.compare(CurrentEditModemConfigurationData, configuration).hasChanges;
	if (isChangedElsewhere && !IsSavingModemConfiguration && !checkModemConfigurationHasChanges().hasChanges) fillModemConfigurationForm(configuration);
}

function checkModemConfigurationHasChanges() {
	if (CurrentEditModemConfigurationData === null) return { hasChanges: false };
	const result = ModemConfigurationChanges.compare(
		CurrentEditModemConfigurationData,
		{
			friendlyName: () => modemFriendlyNameInput.val().trim(),
			assignedPhoneNumberId: () => modemAssignedNumberSelect.val() || null,
		},
		{ build: true },
	);
	saveModemButton.prop("disabled", !result.hasChanges || IsSavingModemConfiguration);
	return result;
}

function validateModemConfiguration() {
	return setFieldError(modemFriendlyNameInput, modemFriendlyNameInput.val().trim() === "" ? "Enter a name for this modem." : null);
}

async function saveModemConfiguration() {
	const { hasChanges, changes } = checkModemConfigurationHasChanges();
	if (!hasChanges || IsSavingModemConfiguration) return;
	if (!validateModemConfiguration()) {
		modemFriendlyNameInput.trigger("focus");
		return;
	}

	const imei = CurrentEditModemIMEI;
	IsSavingModemConfiguration = true;
	modemConfigurationFields.prop("disabled", true);
	setButtonBusy(saveModemButton, true);
	try {
		await SaveModemConfigurationToAPI(imei, { ...changes, isEnabled: findModem(imei).isEnabled });
		if (imei === CurrentEditModemIMEI) CurrentEditModemConfigurationData = changes;
		showSuccess("Modem saved.");
		await Promise.all([loadModems(), loadPhoneNumbers()]);
	} catch (error) {
		showError("The modem could not be saved.", error);
	} finally {
		IsSavingModemConfiguration = false;
		setButtonBusy(saveModemButton, false);
		modemConfigurationFields.prop("disabled", false);
		checkModemConfigurationHasChanges();
	}
}

function getModemNetworkWarningHtml(modem) {
	if (!modem.isNetworkRestorePending) return "";
	return noticeHtml("warning", "warning", "This modem may still be on 2G after a balance check. ModemTel keeps trying to restore its normal network.");
}

function updateModemBalanceCheck(modem) {
	if (!IsSavingModemBalanceCheck) modemSwitch2GCheck.prop("checked", modem.is2GSwitchEnabled === true);
	const untested = modem.is2GSwitchTested === false ? noticeHtml("warning", "warning", "This is not tested on this modem. 2G needs more power, so a weak USB port can restart the modem.") : "";
	setHtml(modemSwitch2GWarning, untested);
	modemSwitch2GWarning.prop("hidden", untested === "");
}

async function saveModemBalanceCheck() {
	const imei = CurrentEditModemIMEI;
	const isEnabled = modemSwitch2GCheck.prop("checked");
	IsSavingModemBalanceCheck = true;
	modemSwitch2GCheck.prop("disabled", true);
	try {
		await SaveModemBalanceCheckToAPI(imei, isEnabled);
		showSuccess(isEnabled ? "2G is allowed for balance checks." : "2G is off for balance checks.");
		await loadModems();
	} catch (error) {
		showError("The change could not be saved.", error);
	} finally {
		IsSavingModemBalanceCheck = false;
		modemSwitch2GCheck.prop("disabled", false);
		renderModemsPage();
	}
}

function showModemManagerMessage(html) {
	setHtml(modemManagerMessage, html);
	modemManagerMessage.prop("hidden", html === "");
	modemManagerBody.prop("hidden", html !== "");
}

function fillModemManager() {
	const modem = findModem(CurrentEditModemIMEI);
	if (modem === null) {
		modemManagerName.text("Modem");
		setHtml(modemManagerState, "");
		if (ModemsList !== null) {
			showModemManagerMessage(stateHtml({ icon: "modem", title: "Modem not found", text: "ModemTel has no modem with this IMEI." }));
		} else {
			showModemManagerMessage(modemsListError === null ? skeletonHtml(6) : errorStateHtml("The modem could not be loaded", modemsListError));
		}
		return;
	}

	showModemManagerMessage("");
	modemManagerName.text(getModemTitle(modem));
	setHtml(modemManagerState, modemStateBadgeHtml(modem));
	fillModemManagerDetails(modem);
	updateModemConfiguration(modem);
	updateModemBalanceCheck(modem);
}

function showModemView() {
	modemViewLinks.each((index, element) => {
		const view = element.dataset.modemView;
		const isActive = view === CurrentEditModemView;
		$(element)
			.attr("href", getRouteHash({ name: "modems", params: view === "details" ? [CurrentEditModemIMEI] : [CurrentEditModemIMEI, view] }))
			.toggleClass("active", isActive)
			.attr("aria-current", isActive ? "page" : null);
	});
	modemDetailsPane.prop("hidden", CurrentEditModemView !== "details");
	modemConfigurationForm.prop("hidden", CurrentEditModemView !== "configuration");
	modemBalanceCheckCard.prop("hidden", CurrentEditModemView !== "configuration");
	modemProxyPane.prop("hidden", CurrentEditModemView !== "proxy");
	modemConsolePane.prop("hidden", CurrentEditModemView !== "console");
	if (CurrentEditModemView === "proxy") openModemProxy(CurrentEditModemIMEI);
	if (CurrentEditModemView === "console") {
		openModemConsole(CurrentEditModemIMEI);
	} else {
		closeModemConsole();
	}
}

function renderModemsPage() {
	if (CurrentRoute?.name !== "modems") return;
	if (CurrentEditModemIMEI === null) {
		fillModemsList();
	} else {
		fillModemManager();
	}
}

function showModemsPage([imei = null, view = "details"]) {
	if (imei !== CurrentEditModemIMEI) {
		CurrentEditModemConfigurationData = null;
		closeModemProxy();
	}
	CurrentEditModemIMEI = imei;
	CurrentEditModemView = ModemViews.includes(view) ? view : "details";
	modemsListView.prop("hidden", imei !== null);
	modemManagerView.prop("hidden", imei === null);
	renderModemsPage();
	if (imei === null) {
		closeModemConsole();
	} else {
		showModemView();
	}
}

function hideModemsPage() {
	closeModemConsole();
	closeModemProxy();
	CurrentEditModemIMEI = null;
	CurrentEditModemConfigurationData = null;
}

function hasUnsavedModemChanges(nextRoute) {
	if (nextRoute?.name === "modems" && nextRoute.params[0] === CurrentEditModemIMEI) return false;
	return checkModemConfigurationHasChanges().hasChanges || checkProxyHasChanges().hasChanges;
}

function bindModemsList() {
	modemsSearchInput.on("input", fillModemsList);
	modemsPage.on("click", '[data-action="retry"]', (event) => {
		if ($(event.target).closest(consoleOutput).length > 0) return;
		loadModems();
		loadPhoneNumbers();
	});
	$(document).on("data:modems data:numbers", renderModemsPage);
	$(document).on("click", "[data-call-action]", (event) => {
		const button = event.currentTarget;
		runModemCallAction(button.dataset.imei, button.dataset.callAction);
	});
}

function bindModemConfiguration() {
	modemFriendlyNameInput.on("input", () => {
		checkModemConfigurationHasChanges();
		if (modemFriendlyNameInput.hasClass("is-invalid")) validateModemConfiguration();
	});
	modemAssignedNumberSelect.on("change", checkModemConfigurationHasChanges);
	modemSwitch2GCheck.on("change", saveModemBalanceCheck);
	modemConfigurationForm.on("submit", (event) => {
		event.preventDefault();
		saveModemConfiguration();
	});
}

/** Init **/

function initModemsTab() {
	registerDashboardPage("modems", { elementId: "modemsPage", title: "Modems", show: showModemsPage, hide: hideModemsPage, hasUnsavedChanges: hasUnsavedModemChanges });
	bindModemsList();
	bindModemConfiguration();
}
