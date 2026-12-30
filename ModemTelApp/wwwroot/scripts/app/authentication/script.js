/** Global Variables & State **/

let IsSigningIn = false;

/** Constants **/

const SessionDurationHours = 24;

/** Element Selectors **/

const loginForm = $("#loginForm");
const loginMessage = loginForm.find("#loginMessage");
const loginEmailInput = loginForm.find("#loginEmailInput");
const loginPasswordInput = loginForm.find("#loginPasswordInput");
const loginButton = loginForm.find("#loginButton");

/** API Functions **/

function SignInToAPI(email, password) {
	return sendDashboardRequest("POST", "/auth/login", { email: email, password: password });
}

/** Functions **/

function setSessionCookie(name, value) {
	const expires = new Date(Date.now() + SessionDurationHours * 3600000).toUTCString();
	const secure = window.location.protocol === "https:" ? "; Secure" : "";
	document.cookie = `${name}=${encodeURIComponent(value)}; expires=${expires}; path=/; SameSite=Lax${secure}`;
}

function showLoginMessage(message) {
	loginMessage.prop("hidden", message === null).html(message === null ? "" : noticeHtml("danger", "warning", escapeHtml(message)));
}

function validateLoginForm() {
	const checks = [
		setFieldError(loginEmailInput, isEmailAddress(loginEmailInput.val().trim()) ? null : "Enter your email address."),
		setFieldError(loginPasswordInput, loginPasswordInput.val() === "" ? "Enter your password." : null),
	];
	return checks.every((isValid) => isValid);
}

async function signIn() {
	if (IsSigningIn) return;
	showLoginMessage(null);
	if (!validateLoginForm()) {
		loginForm.find(".is-invalid").first().trigger("focus");
		return;
	}

	const email = loginEmailInput.val().trim();
	IsSigningIn = true;
	setButtonBusy(loginButton, true);
	try {
		const session = await SignInToAPI(email, loginPasswordInput.val());
		setSessionCookie("sessionId", session.id);
		setSessionCookie("authKey", session.token);
		setSessionCookie("userEmail", email);
		window.location.href = "/app";
	} catch (error) {
		showLoginMessage(error.message);
		IsSigningIn = false;
		setButtonBusy(loginButton, false);
	}
}

function bindLoginForm() {
	loginForm.on("submit", (event) => {
		event.preventDefault();
		signIn();
	});
	loginForm.on("input", (event) => setFieldError($(event.target), null));
}

/** Init **/

$(document).ready(() => {
	bindLoginForm();
	bindPasswordToggles();
});
