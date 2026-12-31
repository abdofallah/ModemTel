/** Global Variables & State **/

let TelemetryData = null;
let telemetryError = null;
let IsSavingTelemetry = false;

/** Element Selectors **/

const telemetryForm = $("#telemetryForm");
const telemetryMessage = telemetryForm.find("#telemetryMessage");
const telemetryFields = telemetryForm.find("#telemetryFields");
const telemetryCheck = telemetryForm.find("#telemetryCheck");
const telemetryState = telemetryForm.find("#telemetryState");
const telemetrySentTitle = telemetryForm.find("#telemetrySentTitle");
const telemetrySentList = telemetryForm.find("#telemetrySentList");
const telemetryNeverSentList = telemetryForm.find("#telemetryNeverSentList");
const saveTelemetryButton = telemetryForm.find("#saveTelemetryButton");

/** API Functions **/

function FetchTelemetryFromAPI() {
	return sendDashboardRequest("GET", "/app/settings/telemetry");
}

function SaveTelemetryToAPI(isEnabled) {
	return sendDashboardRequest("PUT", "/app/settings/telemetry", { isEnabled });
}

/** Functions **/

function hasTelemetryChanges() {
	return TelemetryData !== null && telemetryCheck.prop("checked") !== TelemetryData.isEnabled;
}

function updateTelemetrySaveButton() {
	saveTelemetryButton.prop("disabled", IsSavingTelemetry || !hasTelemetryChanges());
}

function fillTelemetryForm() {
	if (TelemetryData === null) return;
	telemetryCheck.prop("checked", TelemetryData.isEnabled);
	updateTelemetrySaveButton();
}

function telemetryItemsHtml(items) {
	return items.map((item) => `<li>${escapeHtml(item)}</li>`).join("");
}

function getTelemetryMessageHtml() {
	if (TelemetryData === null) return telemetryError === null ? skeletonHtml(4) : errorStateHtml("The telemetry setting could not be loaded", telemetryError);
	return TelemetryData.isAvailable ? "" : `<div class="mb-3">${noticeHtml("info", "info", "This server has no telemetry address, so nothing is sent, whatever you choose here.")}</div>`;
}

function getTelemetryStateHtml({ isEnabled, isAvailable }) {
	if (!isEnabled) return `${badgeHtml("Off")} Nothing is sent.`;
	return `${badgeHtml("On", "success")} ${isAvailable ? "ModemTel sends what is listed below." : ""}`;
}

function renderTelemetry() {
	setHtml(telemetryMessage, getTelemetryMessageHtml());
	telemetryFields.prop("hidden", TelemetryData === null);
	if (TelemetryData !== null) {
		setHtml(telemetryState, getTelemetryStateHtml(TelemetryData));
		telemetrySentTitle.text(TelemetryData.isEnabled ? "What is sent" : "What would be sent");
		setHtml(telemetrySentList, telemetryItemsHtml(TelemetryData.sent));
		setHtml(telemetryNeverSentList, telemetryItemsHtml(TelemetryData.neverSent));
	}
	updateTelemetrySaveButton();
}

async function loadTelemetry() {
	if (IsSavingTelemetry) return;
	try {
		const data = await FetchTelemetryFromAPI();
		const hasChanges = hasTelemetryChanges();
		TelemetryData = data;
		telemetryError = null;
		if (!hasChanges) fillTelemetryForm();
	} catch (error) {
		telemetryError = error;
	}
	renderTelemetry();
}

async function saveTelemetry() {
	if (IsSavingTelemetry || !hasTelemetryChanges()) return;
	IsSavingTelemetry = true;
	telemetryFields.prop("disabled", true);
	setButtonBusy(saveTelemetryButton, true);
	try {
		TelemetryData = await SaveTelemetryToAPI(telemetryCheck.prop("checked"));
		fillTelemetryForm();
		showSuccess("Telemetry setting saved.");
	} catch (error) {
		showError("The telemetry setting could not be saved.", error);
	} finally {
		IsSavingTelemetry = false;
		telemetryFields.prop("disabled", false);
		setButtonBusy(saveTelemetryButton, false);
		renderTelemetry();
	}
}

function bindTelemetry() {
	telemetryCheck.on("change", updateTelemetrySaveButton);
	telemetryForm.on("submit", (event) => {
		event.preventDefault();
		saveTelemetry();
	});
	telemetryMessage.on("click", '[data-action="retry"]', loadTelemetry);
}

/** Init **/

function initTelemetryTab() {
	bindTelemetry();
}
