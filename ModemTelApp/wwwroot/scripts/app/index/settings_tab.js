/** Global Variables & State **/

let SettingsData = null;
let settingsError = null;
let IsSavingSettings = false;

let UpdateStatus = null;
let updateStatusError = null;

/** Constants **/

const SettingsViews = ["api-keys", "notifications", "recordings", "logs", "updates", "telemetry"];
const DefaultRetentionDays = 30;
const MaxRetentionDays = 3650;

/** Change Helpers **/

const LogSettingsChanges = ChangesHelper.define({
	modemLogRetentionDays: { kind: "number", emptyAs: 0 },
});

/** Element Selectors **/

const settingsPage = $("#settingsPage");
const settingsViewLinks = settingsPage.find("[data-settings-view]");
const settingsPanes = settingsPage.find("[data-settings-pane]");
const settingsMessages = settingsPage.find("[data-settings-message]");
const settingsFields = settingsPage.find("[data-settings-fields]");

// Modem Logs
const logSettingsForm = settingsPage.find("#logSettingsForm");
const logRetentionCheck = settingsPage.find("#logRetentionCheck");
const logRetentionDaysField = settingsPage.find("#logRetentionDaysField");
const logRetentionDaysInput = settingsPage.find("#logRetentionDaysInput");
const saveLogSettingsButton = settingsPage.find("#saveLogSettingsButton");

// Updates
const updateStatusBody = settingsPage.find("#updateStatus");
const updateCheckedAt = settingsPage.find("#updateCheckedAt");
const checkUpdatesButton = settingsPage.find("#checkUpdatesButton");

/** API Functions **/

function FetchSettingsFromAPI() {
	return sendDashboardRequest("GET", "/app/settings");
}

function SaveSettingsToAPI(settings) {
	return sendDashboardRequest("PUT", "/app/settings", settings);
}

function FetchUpdateStatusFromAPI() {
	return sendDashboardRequest("GET", "/app/updates");
}

function CheckForUpdatesToAPI() {
	return sendDashboardRequest("POST", "/app/updates/check", null, 60000);
}

/** Functions **/

// Settings
async function loadSettings() {
	if (IsSavingSettings) return;
	try {
		const settings = await FetchSettingsFromAPI();
		const hasLogChanges = checkLogSettingsHasChanges().hasChanges;
		const hasNotificationChanges = checkNotificationSettingsHasChanges().hasChanges;
		const hasRecordingChanges = checkRecordingSettingsHasChanges().hasChanges;
		SettingsData = settings;
		settingsError = null;
		if (!hasLogChanges) fillLogSettings();
		if (!hasNotificationChanges) fillNotificationSettings();
		if (!hasRecordingChanges) fillRecordingSettings();
	} catch (error) {
		settingsError = error;
	}
	renderSettingsState();
}

function renderSettingsState() {
	const html = SettingsData !== null ? "" : settingsError === null ? skeletonHtml(3) : errorStateHtml("Settings could not be loaded", settingsError);
	settingsMessages.each((index, element) => setHtml($(element), html));
	settingsFields.prop("hidden", SettingsData === null);
}

async function saveSettings(changes, button) {
	IsSavingSettings = true;
	settingsFields.prop("disabled", true);
	setButtonBusy(button, true);
	try {
		SettingsData = await SaveSettingsToAPI({
			modemLogRetentionDays: SettingsData.modemLogRetentionDays,
			recordingRetentionDays: SettingsData.recordingRetentionDays,
			notificationWebhookUrl: SettingsData.notificationWebhookUrl,
			notificationEmails: SettingsData.notificationEmails,
			...changes,
		});
		showSuccess("Settings saved.");
		return true;
	} catch (error) {
		showError("The settings could not be saved.", error);
		return false;
	} finally {
		IsSavingSettings = false;
		settingsFields.prop("disabled", false);
		setButtonBusy(button, false);
	}
}

// Modem Logs
function fillLogSettings() {
	const days = SettingsData.modemLogRetentionDays || 0;
	logRetentionCheck.prop("checked", days > 0);
	logRetentionDaysInput.val(days || DefaultRetentionDays);
	logRetentionDaysField.prop("hidden", days === 0);
	setFieldError(logRetentionDaysInput, null);
	checkLogSettingsHasChanges();
}

function checkLogSettingsHasChanges() {
	if (SettingsData === null) return { hasChanges: false };
	const result = LogSettingsChanges.compare(
		SettingsData,
		{ modemLogRetentionDays: () => (logRetentionCheck.prop("checked") ? Number(logRetentionDaysInput.val()) || null : 0) },
		{ build: true },
	);
	const isEmptyInput = logRetentionCheck.prop("checked") && logRetentionDaysInput.val() === "";
	saveLogSettingsButton.prop("disabled", (!result.hasChanges && !isEmptyInput) || IsSavingSettings);
	return { ...result, hasChanges: result.hasChanges || isEmptyInput };
}

function validateLogSettings() {
	const days = Number(logRetentionDaysInput.val());
	const isValid = !logRetentionCheck.prop("checked") || (Number.isInteger(days) && days >= 1 && days <= MaxRetentionDays);
	return setFieldError(logRetentionDaysInput, isValid ? null : `Enter a whole number from 1 to ${formatCount(MaxRetentionDays)}.`);
}

async function saveLogSettings() {
	const { hasChanges, changes } = checkLogSettingsHasChanges();
	if (!hasChanges || IsSavingSettings) return;
	if (!validateLogSettings()) {
		logRetentionDaysInput.trigger("focus");
		return;
	}

	const days = changes.modemLogRetentionDays;
	const savedDays = SettingsData.modemLogRetentionDays || 0;
	if (days > 0 && (savedDays === 0 || days < savedDays)) {
		const isConfirmed = await new BootstrapConfirmDialog({
			title: "Delete old log lines?",
			message: `Modem log lines older than ${pluralize(days, "day")} are deleted within a minute. This cannot be undone.`,
			confirmText: "Save and delete",
			confirmButtonClass: "btn-danger",
		}).show();
		if (!isConfirmed) return;
	}
	if (await saveSettings(changes, saveLogSettingsButton)) fillLogSettings();
	checkLogSettingsHasChanges();
}

// Updates
async function loadUpdateStatus() {
	try {
		UpdateStatus = await FetchUpdateStatusFromAPI();
		updateStatusError = null;
	} catch (error) {
		updateStatusError = error;
	}
	renderUpdateStatus();
	$(document).trigger("data:updates");
}

async function checkForUpdates() {
	setButtonBusy(checkUpdatesButton, true);
	try {
		UpdateStatus = await CheckForUpdatesToAPI();
		updateStatusError = null;
		$(document).trigger("data:updates");
	} catch (error) {
		showError("The check for updates did not work.", error);
	} finally {
		setButtonBusy(checkUpdatesButton, false);
		renderUpdateStatus();
	}
}

function getUpdateNoticeHtml() {
	if (!UpdateStatus.isEnabled) return noticeHtml("info", "info", "The update check is turned off on the server.");
	if (UpdateStatus.lastError) return noticeHtml("warning", "warning", `The last check did not work. ${escapeHtml(UpdateStatus.lastError)}`);
	if (UpdateStatus.latestVersion === null) return noticeHtml("info", "info", UpdateStatus.lastCheckedAt === null ? "ModemTel has not checked for updates yet." : "No published release was found.");
	if (!UpdateStatus.isUpdateAvailable) return noticeHtml("success", "done", "You have the newest version.");
	const link = UpdateStatus.releaseUrl && isWebUrl(UpdateStatus.releaseUrl) ? ` <a href="${escapeHtml(UpdateStatus.releaseUrl)}" target="_blank" rel="noopener noreferrer">See the release</a>` : "";
	return noticeHtml("info", "download", `ModemTel ${escapeHtml(UpdateStatus.latestVersion)} is available.${link}`);
}

function renderUpdateStatus() {
	if (UpdateStatus === null) {
		setHtml(updateStatusBody, updateStatusError === null ? skeletonHtml(2) : errorStateHtml("The update status could not be loaded", updateStatusError));
		checkUpdatesButton.prop("disabled", true);
		return;
	}
	setHtml(
		updateStatusBody,
		`${getUpdateNoticeHtml()}
		<dl class="mt-facts mt-3">
			${factHtml("Your version", escapeHtml(UpdateStatus.currentVersion))}
			${factHtml("Newest release", escapeHtml(UpdateStatus.latestVersion ?? "None found"))}
			${UpdateStatus.publishedAt ? factHtml("Published", escapeHtml(formatDateTime(UpdateStatus.publishedAt))) : ""}
		</dl>`,
	);
	updateCheckedAt.text(`Last checked: ${formatDateTime(UpdateStatus.lastCheckedAt, "never")}`);
	checkUpdatesButton.prop("disabled", !UpdateStatus.isEnabled);
}

// Page
function showSettingsPage([view = "api-keys"]) {
	const currentView = SettingsViews.includes(view) ? view : "api-keys";
	settingsViewLinks.each((index, element) => {
		const isActive = element.dataset.settingsView === currentView;
		$(element).toggleClass("active", isActive).attr("aria-current", isActive ? "page" : null);
	});
	settingsPanes.each((index, element) => {
		$(element).prop("hidden", element.dataset.settingsPane !== currentView);
	});

	if (currentView === "api-keys") loadApiKeys();
	if (currentView === "notifications") refreshNotifications();
	if (["notifications", "recordings", "logs"].includes(currentView)) loadSettings();
	if (currentView === "updates") loadUpdateStatus();
	if (currentView === "telemetry") loadTelemetry();
}

function hideSettingsPage() {
	fillTelemetryForm();
	if (SettingsData === null) return;
	fillLogSettings();
	fillNotificationSettings();
	fillRecordingSettings();
}

function hasUnsavedSettingsChanges(nextRoute) {
	if (nextRoute?.name === "settings") return false;
	return checkLogSettingsHasChanges().hasChanges || checkNotificationSettingsHasChanges().hasChanges || checkRecordingSettingsHasChanges().hasChanges || hasTelemetryChanges();
}

function bindLogSettings() {
	logRetentionCheck.on("change", () => logRetentionDaysField.prop("hidden", !logRetentionCheck.prop("checked")));
	logSettingsForm.on("input change", () => {
		checkLogSettingsHasChanges();
		if (logRetentionDaysInput.hasClass("is-invalid")) validateLogSettings();
	});
	logSettingsForm.on("submit", (event) => {
		event.preventDefault();
		saveLogSettings();
	});
	settingsMessages.on("click", '[data-action="retry"]', loadSettings);
}

function bindUpdates() {
	checkUpdatesButton.on("click", checkForUpdates);
	updateStatusBody.on("click", '[data-action="retry"]', loadUpdateStatus);
}

/** Init **/

function initSettingsTab() {
	registerDashboardPage("settings", { elementId: "settingsPage", title: "Settings", show: showSettingsPage, hide: hideSettingsPage, hasUnsavedChanges: hasUnsavedSettingsChanges });
	bindLogSettings();
	bindUpdates();
	renderSettingsState();
	loadUpdateStatus();
}
