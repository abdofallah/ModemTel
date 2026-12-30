/** Global Variables & State **/

let ApiKeysList = null;
let apiKeysError = null;
let IsCreatingApiKey = false;

/** Element Selectors **/

const apiKeysSearchInput = $("#apiKeysSearchInput");
const apiKeysList = $("#apiKeysList");
const createApiKeyButton = $("#createApiKeyButton");

// Create Modal
const createApiKeyModal = $("#createApiKeyModal");
const createApiKeyForm = createApiKeyModal.find("#createApiKeyForm");
const createApiKeyMessage = createApiKeyModal.find("#createApiKeyMessage");
const apiKeyNameInput = createApiKeyModal.find("#apiKeyNameInput");
const apiKeyCanMakeCallsCheck = createApiKeyModal.find("#apiKeyCanMakeCallsCheck");
const apiKeyCanSendSmsCheck = createApiKeyModal.find("#apiKeyCanSendSmsCheck");
const apiKeyCanManageNumbersCheck = createApiKeyModal.find("#apiKeyCanManageNumbersCheck");
const submitApiKeyButton = createApiKeyModal.find("#submitApiKeyButton");

// Created Modal
const apiKeyCreatedModal = $("#apiKeyCreatedModal");
const createdApiKeyInput = apiKeyCreatedModal.find("#createdApiKeyInput");
const copyApiKeyButton = apiKeyCreatedModal.find("#copyApiKeyButton");
const copyApiKeyNote = apiKeyCreatedModal.find("#copyApiKeyNote");

/** API Functions **/

function FetchApiKeysFromAPI() {
	return sendDashboardRequest("GET", "/app/api-keys");
}

function CreateApiKeyToAPI(apiKey) {
	return sendDashboardRequest("POST", "/app/api-keys", apiKey);
}

function DeleteApiKeyToAPI(id) {
	return sendDashboardRequest("DELETE", `/app/api-keys/${encodeURIComponent(id)}`);
}

/** Functions **/

async function loadApiKeys() {
	fillApiKeysList();
	try {
		ApiKeysList = await FetchApiKeysFromAPI();
		apiKeysError = null;
	} catch (error) {
		apiKeysError = error;
	}
	fillApiKeysList();
}

function getApiKeyPermissions(apiKey) {
	return [apiKey.canMakeCalls && "Make calls", apiKey.canSendSms && "Send messages", apiKey.canManagePhoneNumbers && "Manage phone numbers"].filter(Boolean).join(", ") || "Nothing";
}

function createApiKeyRowHtml(apiKey) {
	const id = escapeHtml(apiKey.id);
	return `
		<tr>
			<td data-lead><div>
				<span class="mt-cell-main">${escapeHtml(apiKey.name)}</span>
				<code class="mt-soft">${escapeHtml(apiKey.key)}</code>
			</div></td>
			<td data-label="Can"><div>${getApiKeyPermissions(apiKey)}</div></td>
			<td data-label="Created" class="mt-cell-nowrap">${escapeHtml(formatDateTime(apiKey.createdAt))}</td>
			<td data-label="Last used" class="mt-cell-nowrap">${escapeHtml(formatDateTime(apiKey.lastUsed, "Never"))}</td>
			<td class="mt-cell-end"><button type="button" class="btn btn-danger btn-sm" data-delete-key="${id}" data-key="${id}" aria-label="Delete ${escapeHtml(apiKey.name)}">Delete</button></td>
		</tr>`;
}

function fillApiKeysList() {
	if (ApiKeysList === null) {
		setHtml(apiKeysList, apiKeysError === null ? skeletonHtml(4) : errorStateHtml("API keys could not be loaded", apiKeysError));
		return;
	}
	if (ApiKeysList.length === 0) {
		setHtml(apiKeysList, stateHtml({ icon: "key", title: "No API keys yet", text: "Your app needs a key to make calls and send messages through ModemTel." }));
		return;
	}
	const search = apiKeysSearchInput.val().trim().toLowerCase();
	const apiKeys = ApiKeysList.filter((apiKey) => apiKey.name.toLowerCase().includes(search));
	setHtml(
		apiKeysList,
		apiKeys.length === 0
			? stateHtml({ icon: "search", title: "No API key matches your search" })
			: `<table class="mt-table">
				<thead><tr><th scope="col">Key</th><th scope="col">Can</th><th scope="col">Created</th><th scope="col">Last used</th><th scope="col"><span class="visually-hidden">Actions</span></th></tr></thead>
				<tbody>${apiKeys.map(createApiKeyRowHtml).join("")}</tbody>
			</table>`,
	);
}

function openCreateApiKeyModal() {
	createApiKeyForm[0].reset();
	apiKeyCanMakeCallsCheck.prop("checked", true);
	apiKeyCanSendSmsCheck.prop("checked", true);
	setFieldError(apiKeyNameInput, null);
	setHtml(createApiKeyMessage, "");
	bootstrap.Modal.getOrCreateInstance(createApiKeyModal[0]).show();
}

function showCreatedApiKey(key) {
	createApiKeyModal.one("hidden.bs.modal", () => {
		createdApiKeyInput.val(key);
		bootstrap.Modal.getOrCreateInstance(apiKeyCreatedModal[0]).show();
	});
	bootstrap.Modal.getInstance(createApiKeyModal[0]).hide();
}

async function createApiKey() {
	if (IsCreatingApiKey) return;
	const name = apiKeyNameInput.val().trim();
	if (!setFieldError(apiKeyNameInput, name === "" ? "Enter a name for this key." : null)) {
		apiKeyNameInput.trigger("focus");
		return;
	}

	IsCreatingApiKey = true;
	setButtonBusy(submitApiKeyButton, true);
	setHtml(createApiKeyMessage, "");
	try {
		const apiKey = await CreateApiKeyToAPI({
			name: name,
			canMakeCalls: apiKeyCanMakeCallsCheck.prop("checked"),
			canSendSms: apiKeyCanSendSmsCheck.prop("checked"),
			canManagePhoneNumbers: apiKeyCanManageNumbersCheck.prop("checked"),
		});
		IsCreatingApiKey = false;
		showCreatedApiKey(apiKey.key);
		loadApiKeys();
	} catch (error) {
		setHtml(createApiKeyMessage, `<div class="mb-3">${noticeHtml("danger", "warning", escapeHtml(error.message))}</div>`);
	} finally {
		IsCreatingApiKey = false;
		setButtonBusy(submitApiKeyButton, false);
	}
}

async function copyCreatedApiKey() {
	const isCopied = await copyText(createdApiKeyInput.val(), apiKeyCreatedModal.find(".modal-body"));
	copyApiKeyNote.text(isCopied ? "Copied." : "Copying did not work. Select the key and copy it yourself.");
	if (!isCopied) createdApiKeyInput.trigger("select");
}

async function deleteApiKey(id) {
	const apiKey = ApiKeysList.find((current) => current.id === id);
	if (!apiKey) return;
	const isConfirmed = await new BootstrapConfirmDialog({
		title: `Delete ${apiKey.name}?`,
		message: "Apps that use this key stop working at once.",
		confirmText: "Delete",
		confirmButtonClass: "btn-danger",
	}).show();
	if (!isConfirmed) return;

	try {
		await DeleteApiKeyToAPI(id);
		ApiKeysList = ApiKeysList.filter((current) => current.id !== id);
		fillApiKeysList();
		showSuccess("API key deleted.");
	} catch (error) {
		showError("The API key could not be deleted.", error);
	}
}

function bindApiKeysList() {
	apiKeysSearchInput.on("input", fillApiKeysList);
	createApiKeyButton.on("click", openCreateApiKeyModal);
	apiKeysList.on("click", "[data-delete-key]", (event) => deleteApiKey(event.currentTarget.dataset.deleteKey));
	apiKeysList.on("click", '[data-action="retry"]', () => {
		apiKeysError = null;
		loadApiKeys();
	});
}

function bindApiKeyModals() {
	createApiKeyModal.on("shown.bs.modal", () => apiKeyNameInput.trigger("focus"));
	createApiKeyModal.on("hide.bs.modal", (event) => {
		if (IsCreatingApiKey) event.preventDefault();
	});
	apiKeyNameInput.on("input", () => setFieldError(apiKeyNameInput, null));
	createApiKeyForm.on("submit", (event) => {
		event.preventDefault();
		createApiKey();
	});
	copyApiKeyButton.on("click", copyCreatedApiKey);
	apiKeyCreatedModal.on("shown.bs.modal", () => copyApiKeyButton.trigger("focus"));
	apiKeyCreatedModal.on("hidden.bs.modal", () => {
		createdApiKeyInput.val("");
		copyApiKeyNote.text("");
	});
}

/** Init **/

function initApiKeysTab() {
	bindApiKeysList();
	bindApiKeyModals();
}
