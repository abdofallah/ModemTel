/** Global Variables & State **/

let IsInstalling = false;

/** Constants **/

const MinPasswordLength = 8;
const MaxPasswordLength = 64;

/** Element Selectors **/

const installForm = $("#installForm");
const installMessage = installForm.find("#installMessage");
const installFirstNameInput = installForm.find("#installFirstNameInput");
const installLastNameInput = installForm.find("#installLastNameInput");
const installEmailInput = installForm.find("#installEmailInput");
const installPasswordInput = installForm.find("#installPasswordInput");
const installConfirmPasswordInput = installForm.find("#installConfirmPasswordInput");
const installShareTelemetryCheck = installForm.find("#installShareTelemetryCheck");
const installButton = installForm.find("#installButton");

/** API Functions **/

function InstallToAPI(installation) {
	return sendDashboardRequest("POST", "/install", installation);
}

/** Functions **/

function showInstallMessage(message) {
	installMessage.prop("hidden", message === null).html(message === null ? "" : noticeHtml("danger", "warning", escapeHtml(message)));
}

function validateInstallForm() {
	const password = installPasswordInput.val();
	const hasValidLength = password.length >= MinPasswordLength && password.length <= MaxPasswordLength;
	const checks = [
		setFieldError(installFirstNameInput, installFirstNameInput.val().trim() === "" ? "Enter your first name." : null),
		setFieldError(installLastNameInput, installLastNameInput.val().trim() === "" ? "Enter your last name." : null),
		setFieldError(installEmailInput, isEmailAddress(installEmailInput.val().trim()) ? null : "Enter an email address."),
		setFieldError(installPasswordInput, hasValidLength ? null : `Use ${MinPasswordLength} to ${MaxPasswordLength} characters.`),
		setFieldError(installConfirmPasswordInput, installConfirmPasswordInput.val() === password ? null : "The passwords are not the same."),
	];
	return checks.every((isValid) => isValid);
}

async function install() {
	if (IsInstalling) return;
	showInstallMessage(null);
	if (!validateInstallForm()) {
		installForm.find(".is-invalid").first().trigger("focus");
		return;
	}

	IsInstalling = true;
	setButtonBusy(installButton, true);
	try {
		await InstallToAPI({
			firstName: installFirstNameInput.val().trim(),
			lastName: installLastNameInput.val().trim(),
			email: installEmailInput.val().trim(),
			password: installPasswordInput.val(),
			shareTelemetry: installShareTelemetryCheck.prop("checked"),
		});
		window.location.href = "/login";
	} catch (error) {
		showInstallMessage(error.message);
		IsInstalling = false;
		setButtonBusy(installButton, false);
	}
}

function bindInstallForm() {
	installForm.on("submit", (event) => {
		event.preventDefault();
		install();
	});
	installForm.on("input", "input:not([type='checkbox'])", (event) => setFieldError($(event.target), null));
}

/** Init **/

$(document).ready(() => {
	bindInstallForm();
	bindPasswordToggles();
});
