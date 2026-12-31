/** Global Variables & State **/

let NotificationsData = null;
let notificationsError = null;
let notificationsRequestId = 0;
let isSendingTestNotification = false;

/** Constants **/

const NotificationTones = { info: "info", warning: "warning", critical: "danger" };
const refreshNotificationsSoon = debounce(refreshNotifications, 500);

/** Change Helpers **/

const NotificationSettingsChanges = ChangesHelper.define({
	notificationWebhookUrl: "text",
	notificationEmails: "set",
});

/** Element Selectors **/

const unreadNotificationsCount = $("#unreadNotificationsCount");
const notificationsLink = $("#notificationsLink");
const notificationsList = $("#notificationsList");
const notificationsPager = $("#notificationsPager");
const notificationsPagerFoot = $("#notificationsPagerFoot");
const readAllNotificationsButton = $("#readAllNotificationsButton");
const notificationSettingsForm = $("#notificationSettingsForm");
const notificationWebhookInput = notificationSettingsForm.find("#notificationWebhookInput");
const notificationEmailsInput = notificationSettingsForm.find("#notificationEmailsInput");
const notificationEmailsInputHelp = notificationSettingsForm.find("#notificationEmailsInputHelp");
const notificationTestButtons = notificationSettingsForm.find("[data-test-channel]");
const notificationTestNote = notificationSettingsForm.find("#notificationTestNote");
const saveNotificationSettingsButton = notificationSettingsForm.find("#saveNotificationSettingsButton");

/** API Functions **/

function FetchNotificationsFromAPI(page) {
	return sendDashboardRequest("GET", `/app/notifications?${buildQueryString({ page: page, pageSize: 10 })}`);
}

function ReadNotificationToAPI(id) {
	return sendDashboardRequest("POST", `/app/notifications/${encodeURIComponent(id)}/read`);
}

function ReadAllNotificationsToAPI() {
	return sendDashboardRequest("POST", "/app/notifications/read-all");
}

function SendTestNotificationToAPI(channel) {
	return sendDashboardRequest("POST", "/app/settings/notifications/test", { channel: channel }, 60000);
}

/** Functions **/

// List
async function loadNotifications(page = 1) {
	const requestId = ++notificationsRequestId;
	try {
		const data = await FetchNotificationsFromAPI(page);
		if (requestId !== notificationsRequestId) return;
		NotificationsData = data;
		notificationsError = null;
	} catch (error) {
		if (requestId !== notificationsRequestId) return;
		notificationsError = error;
	}
	fillNotifications();
}

function refreshNotifications() {
	return loadNotifications(NotificationsData?.page ?? 1);
}

function deliveryText(label, status) {
	if (status === "sent") return `${label} sent`;
	return status === "failed" ? `${label} failed` : null;
}

function getNotificationLinkHtml(notification) {
	if (notification.link && isWebUrl(notification.link)) return `<a class="btn btn-secondary btn-sm" href="${escapeHtml(notification.link)}" target="_blank" rel="noopener noreferrer">Open</a>`;
	if (notification.type === "voice.default_changed") return '<a class="btn btn-secondary btn-sm" href="#numbers">Show phone numbers</a>';
	if (notification.type.startsWith("recording.")) return '<a class="btn btn-secondary btn-sm" href="#settings/recordings">Recording settings</a>';
	if (notification.phoneNumberId) return `<a class="btn btn-secondary btn-sm" href="${escapeHtml(getRouteHash({ name: "plans", params: [notification.phoneNumberId] }))}">Show plan</a>`;
	return "";
}

function createNotificationHtml(notification) {
	const details = [formatDateTime(notification.createdAt), deliveryText("Webhook", notification.webhookStatus), deliveryText("Email", notification.emailStatus)].filter(Boolean).join(", ");
	const id = escapeHtml(notification.id);
	return `
		<li class="${notification.isRead ? "" : "mt-unread"}">
			<span class="mt-list-icon mt-tone-${NotificationTones[notification.severity] ?? "info"}">${iconHtml(notification.severity === "info" ? "info" : "warning")}</span>
			<div class="mt-list-main">
				<strong>${escapeHtml(notification.title)}${notification.isRead ? "" : '<span class="visually-hidden">, unread</span>'}</strong>
				<div>${escapeHtml(notification.message)}</div>
				<span class="mt-soft mt-small">${escapeHtml(details)}</span>
			</div>
			${getNotificationLinkHtml(notification)}
			${notification.isRead ? "" : `<button type="button" class="btn btn-secondary btn-sm" data-read-notification="${id}" data-key="${id}">Mark as read</button>`}
		</li>`;
}

function updateUnreadCount() {
	const count = NotificationsData?.unreadCount ?? 0;
	unreadNotificationsCount.prop("hidden", count === 0).text(count > 99 ? "99+" : count);
	notificationsLink.attr("aria-label", count === 0 ? "Notifications" : `Notifications, ${formatCount(count)} unread`);
	readAllNotificationsButton.prop("hidden", count === 0);
}

function fillNotifications() {
	updateUnreadCount();
	if (NotificationsData === null) {
		setHtml(notificationsList, notificationsError === null ? skeletonHtml(3) : errorStateHtml("Notifications could not be loaded", notificationsError));
		return;
	}
	renderPager(notificationsPager, NotificationsData);
	notificationsPagerFoot.prop("hidden", getPageCount(NotificationsData) < 2);
	setHtml(
		notificationsList,
		NotificationsData.items.length === 0
			? stateHtml({ icon: "bell", title: "No notifications", text: "Plan warnings and new ModemTel versions are listed here." })
			: `<ul class="mt-list">${NotificationsData.items.map(createNotificationHtml).join("")}</ul>`,
	);
}

async function readNotification(id) {
	try {
		await ReadNotificationToAPI(id);
		await refreshNotifications();
	} catch (error) {
		showError("The notification could not be marked as read.", error);
	}
}

async function readAllNotifications() {
	setButtonBusy(readAllNotificationsButton, true);
	try {
		await ReadAllNotificationsToAPI();
		await refreshNotifications();
	} catch (error) {
		showError("The notifications could not be marked as read.", error);
	} finally {
		setButtonBusy(readAllNotificationsButton, false);
	}
}

// Settings
function fillNotificationSettings() {
	notificationWebhookInput.val(SettingsData.notificationWebhookUrl ?? "");
	notificationEmailsInput.val((SettingsData.notificationEmails ?? []).join(", ")).prop("disabled", !SettingsData.isEmailAvailable);
	notificationEmailsInputHelp.text(SettingsData.isEmailAvailable ? "Separate addresses with commas." : "Email is off until the server has SMTP settings.");
	setFieldError(notificationWebhookInput, null);
	setFieldError(notificationEmailsInput, null);
	checkNotificationSettingsHasChanges();
}

function checkNotificationSettingsHasChanges() {
	if (SettingsData === null) return { hasChanges: false };
	const result = NotificationSettingsChanges.compare(
		SettingsData,
		{
			notificationWebhookUrl: () => notificationWebhookInput.val().trim(),
			notificationEmails: () => splitListInput(notificationEmailsInput),
		},
		{ build: true },
	);
	saveNotificationSettingsButton.prop("disabled", !result.hasChanges || IsSavingSettings);
	updateNotificationTestButtons(result.hasChanges);
	return result;
}

function updateNotificationTestButtons(hasChanges) {
	const channels = {
		webhook: Boolean(SettingsData.notificationWebhookUrl),
		email: SettingsData.isEmailAvailable && SettingsData.notificationEmails?.length > 0,
	};
	notificationTestButtons.each((index, element) => {
		$(element).prop("disabled", hasChanges || isSendingTestNotification || !channels[element.dataset.testChannel]);
	});
}

function validateNotificationSettings(changes) {
	const emailError = !changes.notificationEmails.every(isEmailAddress) ? "Check the email addresses." : changes.notificationEmails.length > MaxNotifyEmails ? `Use at most ${MaxNotifyEmails}.` : null;
	const checks = [validateWebhookInput(notificationWebhookInput), setFieldError(notificationEmailsInput, emailError)];
	return checks.every((isValid) => isValid);
}

async function saveNotificationSettings() {
	const { hasChanges, changes } = checkNotificationSettingsHasChanges();
	if (!hasChanges || IsSavingSettings) return;
	if (!validateNotificationSettings(changes)) {
		notificationSettingsForm.find(".is-invalid").first().trigger("focus");
		return;
	}
	notificationTestNote.text("");
	if (await saveSettings(changes, saveNotificationSettingsButton)) fillNotificationSettings();
	checkNotificationSettingsHasChanges();
}

async function sendTestNotification(channel) {
	const button = notificationTestButtons.filter(`[data-test-channel="${channel}"]`);
	isSendingTestNotification = true;
	setButtonBusy(button, true);
	notificationTestNote.text("Sending a test");
	try {
		await SendTestNotificationToAPI(channel);
		notificationTestNote.text(channel === "email" ? "Test email sent." : "Test sent to the webhook.");
	} catch (error) {
		notificationTestNote.text("");
		showError("The test could not be sent.", error);
	} finally {
		isSendingTestNotification = false;
		setButtonBusy(button, false);
		checkNotificationSettingsHasChanges();
	}
}

function bindNotificationsList() {
	notificationsList.on("click", "[data-read-notification]", (event) => readNotification(event.currentTarget.dataset.readNotification));
	notificationsList.on("click", '[data-action="retry"]', () => refreshNotifications());
	notificationsPager.on("click", "[data-page]", (event) => loadNotifications(Number(event.currentTarget.dataset.page)));
	readAllNotificationsButton.on("click", readAllNotifications);
	$(document).on("live:hello live:notification.created", refreshNotificationsSoon);
}

function bindNotificationSettings() {
	notificationSettingsForm.on("input", (event) => {
		checkNotificationSettingsHasChanges();
		const input = $(event.target);
		if (input.hasClass("is-invalid")) setFieldError(input, null);
	});
	notificationSettingsForm.on("submit", (event) => {
		event.preventDefault();
		saveNotificationSettings();
	});
	notificationTestButtons.on("click", (event) => sendTestNotification(event.currentTarget.dataset.testChannel));
}

/** Init **/

function initNotificationsTab() {
	bindNotificationsList();
	bindNotificationSettings();
	fillNotifications();
}
