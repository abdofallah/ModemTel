/** Global Variables & State **/

let CurrentProxyIMEI = null;
let CurrentProxyData = null;
let CurrentProxyFormData = null;
let IsSavingProxy = false;
let proxyRequestId = 0;

/** Constants **/

const ProxyStateLabels = {
	Off: { label: "Off", tone: "" },
	Unavailable: { label: "Not available", tone: "" },
	WaitingForData: { label: "Waiting for mobile data", tone: "warning" },
	Running: { label: "Running", tone: "success" },
	StoppedByPlan: { label: "Stopped by the plan", tone: "danger" },
	Error: { label: "Error", tone: "danger" },
};
const MinProxyPasswordLength = 8;
const MaxProxyClients = 50;

const refreshProxySoon = debounce(refreshModemProxy, 500);

/** Change Helpers **/

const ProxyChanges = ChangesHelper.define({
	isEnabled: "boolean",
	type: "enum",
	listenAddress: "text",
	port: "number",
	username: "text",
	password: "text",
	maxConnections: "number",
	idleTimeoutSeconds: "number",
	allowedClients: "set",
	allowPrivateAddresses: "boolean",
	nameServer: "text",
});

/** Element Selectors **/

const proxyMessage = $("#proxyMessage");
const proxyBody = $("#proxyBody");
const proxyState = proxyBody.find("#proxyState");
const proxyNotice = proxyBody.find("#proxyNotice");
const proxyFacts = proxyBody.find("#proxyFacts");
const proxyForm = proxyBody.find("#proxyForm");
const proxyFields = proxyBody.find("#proxyFields");
const proxyIsEnabledCheck = proxyBody.find("#proxyIsEnabledCheck");
const proxyTypeSelect = proxyBody.find("#proxyTypeSelect");
const proxyPortInput = proxyBody.find("#proxyPortInput");
const proxyAddressInput = proxyBody.find("#proxyAddressInput");
const proxyNetworkWarning = proxyBody.find("#proxyNetworkWarning");
const proxyUsernameInput = proxyBody.find("#proxyUsernameInput");
const proxyPasswordInput = proxyBody.find("#proxyPasswordInput");
const proxyPasswordInputHelp = proxyBody.find("#proxyPasswordInputHelp");
const proxyAdvanced = proxyBody.find("#proxyAdvanced");
const proxyMaxConnectionsInput = proxyBody.find("#proxyMaxConnectionsInput");
const proxyIdleTimeoutInput = proxyBody.find("#proxyIdleTimeoutInput");
const proxyClientsInput = proxyBody.find("#proxyClientsInput");
const proxyNameServerSelect = proxyBody.find("#proxyNameServerSelect");
const proxyNameServerField = proxyBody.find("#proxyNameServerField");
const proxyNameServerInput = proxyBody.find("#proxyNameServerInput");
const proxyPrivateAddressesCheck = proxyBody.find("#proxyPrivateAddressesCheck");
const proxySaveNote = proxyBody.find("#proxySaveNote");
const saveProxyButton = proxyBody.find("#saveProxyButton");

/** API Functions **/

function getProxyUrl(imei) {
	return `/app/modems/${encodeURIComponent(imei)}/proxy?${buildQueryString({ from: getTodayRange().from })}`;
}

function FetchModemProxyFromAPI(imei) {
	return sendDashboardRequest("GET", getProxyUrl(imei));
}

function SaveModemProxyToAPI(imei, settings) {
	return sendDashboardRequest("PUT", getProxyUrl(imei), settings);
}

/** Functions **/

// Status
function isLoopbackAddress(address) {
	return /^127\.\d+\.\d+\.\d+$/.test(address) || address === "::1";
}

function getProxyAddress({ listenAddress, port }) {
	return listenAddress.includes(":") ? `[${listenAddress}]:${port}` : `${listenAddress}:${port}`;
}

function formatProxyData(data) {
	return data === null ? "Not known" : `${formatPlanBytes(data.received)} received, ${formatPlanBytes(data.sent)} sent`;
}

function getProxyNoticeHtml({ settings, status }) {
	if (!status.message) return "";
	const tone = status.state === "Error" || status.state === "StoppedByPlan" ? "danger" : "warning";
	const advice = status.state === "Unavailable" && !settings.isEnabled ? " You can already save the other settings." : "";
	return noticeHtml(tone, "warning", `${escapeHtml(toSentence(status.message))}${advice}`);
}

function renderProxyStatus() {
	const { settings, status, dataToday, dataThisCycle, cycleStart } = CurrentProxyData;
	const notice = getProxyNoticeHtml(CurrentProxyData);
	const facts = [factHtml("Address", `<span class="mt-num">${escapeHtml(getProxyAddress(settings))}</span>`)];
	if (status.startedAt !== null) {
		facts.push(factHtml("Connections now", formatCount(status.activeConnections)));
		facts.push(factHtml("Since it started", escapeHtml(formatProxyData({ received: status.bytesReceived, sent: status.bytesSent }))));
	}
	facts.push(factHtml("Data today", escapeHtml(formatProxyData(dataToday))));
	if (cycleStart !== null) facts.push(factHtml("Data in this plan cycle", escapeHtml(formatProxyData(dataThisCycle))));

	setHtml(proxyState, statusBadgeHtml(ProxyStateLabels, status.state));
	setHtml(proxyNotice, notice);
	proxyNotice.prop("hidden", notice === "");
	setHtml(proxyFacts, facts.join(""));
	proxySaveNote.text(status.activeConnections > 0 ? "Saving closes the open connections." : "");
}

// Form
function getProxyFormData(settings) {
	return {
		isEnabled: settings.isEnabled,
		type: settings.type,
		listenAddress: settings.listenAddress,
		port: settings.port,
		username: settings.username ?? "",
		password: "",
		maxConnections: settings.maxConnections,
		idleTimeoutSeconds: settings.idleTimeoutSeconds,
		allowedClients: settings.allowedClients,
		allowPrivateAddresses: settings.allowPrivateAddresses,
		nameServer: settings.nameServer ?? "",
	};
}

function isOwnNameServer() {
	return proxyNameServerSelect.val() === "own";
}

function isIPv4Address(value) {
	return /^\d{1,3}(\.\d{1,3}){3}$/.test(value) && value.split(".").every((part) => Number(part) <= 255);
}

function updateProxyFormHints() {
	proxyNameServerField.prop("hidden", !isOwnNameServer());
	const address = proxyAddressInput.val().trim();
	const isShared = address !== "" && !isLoopbackAddress(address);
	const hasPassword = CurrentProxyData.settings.hasPassword;
	setHtml(
		proxyNetworkWarning,
		isShared ? noticeHtml("warning", "warning", "Other devices can reach this address, so a login is needed. The login and plain HTTP traffic are not encrypted on the way to the proxy.") : "",
	);
	proxyNetworkWarning.prop("hidden", !isShared);
	proxyPasswordInput.attr("placeholder", hasPassword ? "Saved" : "");
	proxyPasswordInputHelp.text(hasPassword ? "Leave it empty to keep the saved password." : `At least ${MinProxyPasswordLength} characters.`);
	proxyIsEnabledCheck.prop("disabled", CurrentProxyData.status.state === "Unavailable" && !CurrentProxyData.settings.isEnabled);
}

function fillProxyForm() {
	const data = getProxyFormData(CurrentProxyData.settings);
	CurrentProxyFormData = data;
	proxyIsEnabledCheck.prop("checked", data.isEnabled);
	proxyTypeSelect.val(data.type);
	proxyPortInput.val(data.port);
	proxyAddressInput.val(data.listenAddress);
	proxyUsernameInput.val(data.username);
	proxyPasswordInput.val("");
	proxyMaxConnectionsInput.val(data.maxConnections);
	proxyIdleTimeoutInput.val(data.idleTimeoutSeconds);
	proxyClientsInput.val(data.allowedClients.join(", "));
	proxyPrivateAddressesCheck.prop("checked", data.allowPrivateAddresses);
	proxyNameServerSelect.val(data.nameServer === "" ? "operator" : "own");
	proxyNameServerInput.val(data.nameServer);
	for (const input of [proxyNameServerInput, proxyPortInput, proxyAddressInput, proxyUsernameInput, proxyPasswordInput, proxyMaxConnectionsInput, proxyIdleTimeoutInput, proxyClientsInput]) setFieldError(input, null);
	checkProxyHasChanges();
}

function readNumberInput(input) {
	return input.val() === "" ? null : Number(input.val());
}

function checkProxyHasChanges() {
	if (CurrentProxyFormData === null) return { hasChanges: false };
	const result = ProxyChanges.compare(
		CurrentProxyFormData,
		{
			isEnabled: () => proxyIsEnabledCheck.prop("checked"),
			type: () => proxyTypeSelect.val(),
			listenAddress: () => proxyAddressInput.val().trim(),
			port: () => readNumberInput(proxyPortInput),
			username: () => proxyUsernameInput.val().trim(),
			password: () => proxyPasswordInput.val(),
			maxConnections: () => readNumberInput(proxyMaxConnectionsInput),
			idleTimeoutSeconds: () => readNumberInput(proxyIdleTimeoutInput),
			allowedClients: () => splitListInput(proxyClientsInput),
			allowPrivateAddresses: () => proxyPrivateAddressesCheck.prop("checked"),
			nameServer: () => (isOwnNameServer() ? proxyNameServerInput.val().trim() : ""),
		},
		{ build: true },
	);
	const hasChanges = result.hasChanges || (isOwnNameServer() && result.changes.nameServer === "");
	if (!IsSavingProxy) saveProxyButton.prop("disabled", !hasChanges);
	return { ...result, hasChanges };
}

function getProxyLoginProblems({ listenAddress, username, password }) {
	const needsPassword = username !== "" && password === "" && !CurrentProxyData.settings.hasPassword;
	const isShort = password !== "" && password.length < MinProxyPasswordLength;
	const needsUsername = username === "" && (password !== "" || !isLoopbackAddress(listenAddress));
	return {
		username: needsUsername ? "Enter a username." : username.includes(":") ? "A username cannot have a colon." : null,
		password: needsPassword ? "Enter a password for this username." : isShort ? `Use at least ${MinProxyPasswordLength} characters.` : null,
	};
}

function validateProxyForm(changes) {
	const login = getProxyLoginProblems(changes);
	const areAdvancedValid = [
		setFieldError(proxyMaxConnectionsInput, isWholeNumber(changes.maxConnections, 1, 1000) ? null : "Enter a whole number from 1 to 1,000."),
		setFieldError(proxyIdleTimeoutInput, isWholeNumber(changes.idleTimeoutSeconds, 10, 3600) ? null : "Enter a whole number from 10 to 3,600."),
		setFieldError(proxyNameServerInput, !isOwnNameServer() || isIPv4Address(changes.nameServer) ? null : "Enter an IPv4 address, for example 1.1.1.1."),
		setFieldError(proxyClientsInput, changes.allowedClients.length > MaxProxyClients ? `Use at most ${MaxProxyClients}.` : null),
	].every((isValid) => isValid);
	const checks = [
		setFieldError(proxyPortInput, isWholeNumber(changes.port, 1, 65535) ? null : "Enter a port from 1 to 65,535."),
		setFieldError(proxyAddressInput, changes.listenAddress === "" ? "Enter an address, for example 127.0.0.1." : null),
		setFieldError(proxyUsernameInput, login.username),
		setFieldError(proxyPasswordInput, login.password),
		areAdvancedValid,
	];
	if (!areAdvancedValid) proxyAdvanced.prop("open", true);
	return checks.every((isValid) => isValid);
}

async function saveModemProxy() {
	const { hasChanges, changes } = checkProxyHasChanges();
	if (!hasChanges || IsSavingProxy) return;
	if (!validateProxyForm(changes)) {
		proxyForm.find(".is-invalid").first().trigger("focus");
		return;
	}

	const imei = CurrentProxyIMEI;
	IsSavingProxy = true;
	proxyFields.prop("disabled", true);
	setButtonBusy(saveProxyButton, true);
	try {
		const proxy = await SaveModemProxyToAPI(imei, { ...changes, username: changes.username || null, password: changes.password || null, nameServer: changes.nameServer || null });
		showSuccess("Proxy settings saved.");
		if (imei === CurrentProxyIMEI) {
			CurrentProxyFormData = null;
			setCurrentProxy(proxy);
		}
	} catch (error) {
		showError("The proxy settings could not be saved.", error);
	} finally {
		IsSavingProxy = false;
		proxyFields.prop("disabled", false);
		setButtonBusy(saveProxyButton, false);
		checkProxyHasChanges();
	}
}

// Load
function setCurrentProxy(proxy) {
	const hasEdits = checkProxyHasChanges().hasChanges;
	CurrentProxyData = proxy;
	proxyMessage.prop("hidden", true);
	proxyBody.prop("hidden", false);
	renderProxyStatus();
	if (!hasEdits && !IsSavingProxy) fillProxyForm();
	if (CurrentProxyFormData === null) fillProxyForm();
	updateProxyFormHints();
}

async function loadModemProxy() {
	const requestId = ++proxyRequestId;
	const isFirstLoad = CurrentProxyData === null;
	if (isFirstLoad) {
		proxyBody.prop("hidden", true);
		proxyMessage.prop("hidden", false);
		setHtml(proxyMessage, `<div class="mt-card">${skeletonHtml(6)}</div>`);
	}
	try {
		const proxy = await FetchModemProxyFromAPI(CurrentProxyIMEI);
		if (requestId === proxyRequestId && !IsSavingProxy) setCurrentProxy(proxy);
	} catch (error) {
		if (requestId === proxyRequestId && isFirstLoad) setHtml(proxyMessage, `<div class="mt-card">${errorStateHtml("The proxy could not be loaded", error)}</div>`);
	}
}

function refreshModemProxy() {
	if (CurrentProxyIMEI !== null) loadModemProxy();
}

function openModemProxy(imei) {
	if (CurrentProxyIMEI !== imei) closeModemProxy();
	CurrentProxyIMEI = imei;
	loadModemProxy();
}

function closeModemProxy() {
	proxyRequestId++;
	CurrentProxyIMEI = null;
	CurrentProxyData = null;
	CurrentProxyFormData = null;
}

function updateLiveProxy({ imei, settings, status }) {
	if (imei !== CurrentProxyIMEI || CurrentProxyData === null || IsSavingProxy) return;
	setCurrentProxy({ ...CurrentProxyData, settings: settings, status: status });
}

function bindModemProxy() {
	proxyForm.on("input change", (event) => {
		updateProxyFormHints();
		checkProxyHasChanges();
		const input = $(event.target);
		if (input.hasClass("is-invalid")) setFieldError(input, null);
	});
	proxyForm.on("submit", (event) => {
		event.preventDefault();
		saveModemProxy();
	});
	proxyMessage.on("click", '[data-action="retry"]', loadModemProxy);
	$(document).on("live:hello", refreshProxySoon);
	$(document).on("live:proxy.updated", (event, data) => updateLiveProxy(data));
}

/** Init **/

function initModemProxyTab() {
	bindModemProxy();
}
