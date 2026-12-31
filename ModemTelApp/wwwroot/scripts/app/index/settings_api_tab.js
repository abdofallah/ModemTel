/** Global Variables & State **/

let ApiKeysList = null;
let apiKeysError = null;
let IsSavingApiKey = false;
let CurrentEditApiKeyId = null;

/** Element Selectors **/

const apiKeysSearchInput = $("#apiKeysSearchInput");
const apiKeysList = $("#apiKeysList");
const createApiKeyButton = $("#createApiKeyButton");

// Create Modal
const createApiKeyModal = $("#createApiKeyModal");
const createApiKeyForm = createApiKeyModal.find("#createApiKeyForm");
const createApiKeyTitle = createApiKeyModal.find("#createApiKeyTitle");
const createApiKeyMessage = createApiKeyModal.find("#createApiKeyMessage");
const apiKeyNameInput = createApiKeyModal.find("#apiKeyNameInput");
const apiKeyCanMakeCallsCheck = createApiKeyModal.find("#apiKeyCanMakeCallsCheck");
const apiKeyCanSendSmsCheck = createApiKeyModal.find("#apiKeyCanSendSmsCheck");
const apiKeyCanManageNumbersCheck = createApiKeyModal.find("#apiKeyCanManageNumbersCheck");
const apiKeyCanManageRecordingsCheck = createApiKeyModal.find("#apiKeyCanManageRecordingsCheck");
const apiKeyNumberAccessRadios = createApiKeyModal.find('[name="apiKeyNumberAccess"]');
const apiKeyNumbersList = createApiKeyModal.find("#apiKeyNumbersList");
const apiKeyNumbersError = createApiKeyModal.find("#apiKeyNumbersError");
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

function UpdateApiKeyToAPI(id, apiKey) {
	return sendDashboardRequest("PUT", `/app/api-keys/${encodeURIComponent(id)}`, apiKey);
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
	return [apiKey.canMakeCalls && "Make calls", apiKey.canSendSms && "Send messages", apiKey.canManagePhoneNumbers && "Start balance checks", apiKey.canManageRecordings && "Use recordings"].filter(Boolean).join(", ") || "Nothing";
}

function getApiKeyNumbersHtml(apiKey) {
	if (apiKey.numberAccess === "All") return "All numbers";
	if (PhoneNumbersList === null) return pluralize(apiKey.phoneNumberIds.length, "picked number");
	const phoneNumbers = apiKey.phoneNumberIds.map(findPhoneNumber).filter((phoneNumber) => phoneNumber !== null);
	if (phoneNumbers.length === 0) return badgeHtml("Reaches no number", "warning");
	return phoneNumbers.map((phoneNumber) => `<div class="mt-break">${escapeHtml(getPhoneNumberTitle(phoneNumber))}</div>`).join("");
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
			<td data-label="Numbers"><div>${getApiKeyNumbersHtml(apiKey)}</div></td>
			<td data-label="Last used"><div>
				<span class="mt-cell-main">${escapeHtml(formatDateTime(apiKey.lastUsed, "Never"))}</span>
				<span class="mt-cell-sub">Created ${escapeHtml(formatDateTime(apiKey.createdAt))}</span>
			</div></td>
			<td class="mt-cell-end"><div class="mt-chips">
				<button type="button" class="btn btn-secondary btn-sm" data-edit-key="${id}" data-key="edit-${id}" aria-label="Edit ${escapeHtml(apiKey.name)}">Edit</button>
				<button type="button" class="btn btn-danger btn-sm" data-delete-key="${id}" data-key="${id}" aria-label="Delete ${escapeHtml(apiKey.name)}">Delete</button>
			</div></td>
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
				<thead><tr><th scope="col">Key</th><th scope="col">Can</th><th scope="col">Numbers</th><th scope="col">Last used</th><th scope="col"><span class="visually-hidden">Actions</span></th></tr></thead>
				<tbody>${apiKeys.map(createApiKeyRowHtml).join("")}</tbody>
			</table>`,
	);
}

function getApiKeyNumberAccess() {
	return apiKeyNumberAccessRadios.filter(":checked").val() ?? null;
}

function getPickedApiKeyNumbers() {
	return apiKeyNumbersList
		.find("input:checked")
		.toArray()
		.map((input) => input.value);
}

function setApiKeyNumbersError(message) {
	apiKeyNumbersError.text(message ?? "").toggleClass("d-block", message !== null);
	return message === null;
}

function renderApiKeyNumbers(pickedIds) {
	const options = (PhoneNumbersList ?? []).map((phoneNumber, index) => {
		const title = getPhoneNumberTitle(phoneNumber);
		const number = formatPhoneNumber(phoneNumber);
		return `
			<div class="mt-switch">
				<input type="checkbox" class="form-check-input" id="apiKeyNumber${index}" value="${escapeHtml(phoneNumber.id)}" ${pickedIds.includes(phoneNumber.id) ? "checked" : ""}>
				<label for="apiKeyNumber${index}" class="mt-break">${escapeHtml(title)}${title === number ? "" : ` <span class="mt-soft mt-num">${escapeHtml(number)}</span>`}</label>
			</div>`;
	});
	const emptyText = PhoneNumbersList === null ? "Your phone numbers could not be loaded yet." : "There is no phone number yet.";
	setHtml(apiKeyNumbersList, options.length === 0 ? `<span class="mt-soft">${emptyText}</span>` : options.join(""));
}

function updateApiKeyNumbersList() {
	apiKeyNumbersList.prop("hidden", getApiKeyNumberAccess() !== "Selected");
}

function openApiKeyModal(apiKey = null) {
	CurrentEditApiKeyId = apiKey?.id ?? null;
	createApiKeyForm[0].reset();
	createApiKeyTitle.text(apiKey === null ? "Create API key" : "Edit API key");
	submitApiKeyButton.text(apiKey === null ? "Create key" : "Save changes");
	apiKeyNameInput.val(apiKey?.name ?? "");
	apiKeyCanMakeCallsCheck.prop("checked", apiKey?.canMakeCalls ?? true);
	apiKeyCanSendSmsCheck.prop("checked", apiKey?.canSendSms ?? true);
	apiKeyCanManageNumbersCheck.prop("checked", apiKey?.canManagePhoneNumbers ?? false);
	apiKeyCanManageRecordingsCheck.prop("checked", apiKey?.canManageRecordings ?? false);
	apiKeyNumberAccessRadios.each((index, radio) => {
		radio.checked = radio.value === apiKey?.numberAccess;
	});
	renderApiKeyNumbers(apiKey?.phoneNumberIds ?? []);
	updateApiKeyNumbersList();
	setFieldError(apiKeyNameInput, null);
	setApiKeyNumbersError(null);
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

function validateApiKeyForm() {
	const access = getApiKeyNumberAccess();
	const isNameValid = setFieldError(apiKeyNameInput, apiKeyNameInput.val().trim() === "" ? "Enter a name for this key." : null);
	const hasNumbers = access === "All" || getPickedApiKeyNumbers().length > 0;
	const areNumbersValid = setApiKeyNumbersError(access === null ? "Choose which numbers this key can use." : hasNumbers ? null : "Pick at least one number.");
	if (!isNameValid) apiKeyNameInput.trigger("focus");
	else if (!areNumbersValid) (access === null ? apiKeyNumberAccessRadios : apiKeyNumbersList.find("input")).first().trigger("focus");
	return isNameValid && areNumbersValid;
}

async function saveApiKey() {
	if (IsSavingApiKey || !validateApiKeyForm()) return;

	const id = CurrentEditApiKeyId;
	const access = getApiKeyNumberAccess();
	IsSavingApiKey = true;
	setButtonBusy(submitApiKeyButton, true);
	setHtml(createApiKeyMessage, "");
	try {
		const data = {
			name: apiKeyNameInput.val().trim(),
			canMakeCalls: apiKeyCanMakeCallsCheck.prop("checked"),
			canSendSms: apiKeyCanSendSmsCheck.prop("checked"),
			canManagePhoneNumbers: apiKeyCanManageNumbersCheck.prop("checked"),
			canManageRecordings: apiKeyCanManageRecordingsCheck.prop("checked"),
			numberAccess: access,
			phoneNumberIds: access === "Selected" ? getPickedApiKeyNumbers() : [],
		};
		const apiKey = await (id === null ? CreateApiKeyToAPI(data) : UpdateApiKeyToAPI(id, data));
		IsSavingApiKey = false;
		if (id === null) {
			showCreatedApiKey(apiKey.key);
		} else {
			bootstrap.Modal.getInstance(createApiKeyModal[0]).hide();
			showSuccess("API key saved.");
		}
		loadApiKeys();
	} catch (error) {
		setHtml(createApiKeyMessage, `<div class="mb-3">${noticeHtml("danger", "warning", escapeHtml(error.message))}</div>`);
	} finally {
		IsSavingApiKey = false;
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
	createApiKeyButton.on("click", () => openApiKeyModal());
	apiKeysList.on("click", "[data-edit-key]", (event) => openApiKeyModal(ApiKeysList.find((apiKey) => apiKey.id === event.currentTarget.dataset.editKey)));
	apiKeysList.on("click", "[data-delete-key]", (event) => deleteApiKey(event.currentTarget.dataset.deleteKey));
	apiKeysList.on("click", '[data-action="retry"]', () => {
		apiKeysError = null;
		loadApiKeys();
	});
	$(document).on("data:numbers", () => {
		if (ApiKeysList !== null) fillApiKeysList();
	});
}

function bindApiKeyModals() {
	createApiKeyModal.on("shown.bs.modal", () => apiKeyNameInput.trigger("focus"));
	createApiKeyModal.on("hide.bs.modal", (event) => {
		if (IsSavingApiKey) event.preventDefault();
	});
	apiKeyNameInput.on("input", () => setFieldError(apiKeyNameInput, null));
	apiKeyNumberAccessRadios.on("change", () => {
		updateApiKeyNumbersList();
		setApiKeyNumbersError(null);
	});
	apiKeyNumbersList.on("change", () => setApiKeyNumbersError(null));
	createApiKeyForm.on("submit", (event) => {
		event.preventDefault();
		saveApiKey();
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
